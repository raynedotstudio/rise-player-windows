//! LRC and enhanced (word-synced) LRC lyrics parsing.

use super::{LyricLine, LyricWord};

/// Stands for a time without words.
const NOTHING_SUNG: &str = "♪";

fn parse_tag_time(inner: &str) -> Option<i64> {
    let colon = inner.find(':')?;
    let mins_str = &inner[..colon];
    if mins_str.is_empty() || mins_str.len() > 3 || !mins_str.bytes().all(|b| b.is_ascii_digit()) {
        return None;
    }
    let rest = &inner[colon + 1..];
    let (secs_str, frac_str) = if let Some(sep) = rest.find(['.', ':']) {
        (&rest[..sep], Some(&rest[sep + 1..]))
    } else {
        (rest, None)
    };
    if secs_str.len() != 2 || !secs_str.bytes().all(|b| b.is_ascii_digit()) {
        return None;
    }
    let mins: i64 = mins_str.parse().ok()?;
    let secs: i64 = secs_str.parse().ok()?;
    let millis = match frac_str {
        None => 0,
        Some(f) if (1..=3).contains(&f.len()) && f.bytes().all(|b| b.is_ascii_digit()) => {
            let v: i64 = f.parse().ok()?;
            match f.len() {
                1 => v * 100,
                2 => v * 10,
                _ => v,
            }
        }
        _ => return None,
    };
    Some(mins * 60_000 + secs * 1_000 + millis)
}

fn strip_angle_tags(input: &str) -> String {
    let mut out = String::with_capacity(input.len());
    let mut rest = input;
    while let Some(open) = rest.find('<') {
        out.push_str(&rest[..open]);
        if let Some(close_rel) = rest[open + 1..].find('>') {
            let inner = &rest[open + 1..open + 1 + close_rel];
            if parse_tag_time(inner).is_some() {
                rest = &rest[open + 1 + close_rel + 1..];
                continue;
            }
        }
        out.push('<');
        rest = &rest[open + 1..];
    }
    out.push_str(rest);
    out.trim().to_string()
}

fn parse_words(body: &str, offset_ms: i64) -> Vec<LyricWord> {
    let mut words = Vec::new();
    let mut spans = Vec::new();
    let mut idx = 0;
    while idx < body.len() {
        if body.as_bytes()[idx] == b'<' {
            if let Some(close_rel) = body[idx + 1..].find('>') {
                let inner = &body[idx + 1..idx + 1 + close_rel];
                if let Some(raw_ms) = parse_tag_time(inner) {
                    spans.push((idx, idx + 1 + close_rel + 1, (raw_ms + offset_ms).max(0)));
                    idx = idx + 1 + close_rel + 1;
                    continue;
                }
            }
        }
        idx += 1;
    }

    if spans.is_empty() {
        return words;
    }

    if spans[0].0 > 0 {
        let prefix = &body[..spans[0].0];
        if !prefix.is_empty() {
            words.push(LyricWord {
                time_ms: 0,
                text: prefix.to_string(),
            });
        }
    }

    for i in 0..spans.len() {
        let (_, end, time_ms) = spans[i];
        let next_start = spans.get(i + 1).map(|s| s.0).unwrap_or(body.len());
        let text = &body[end..next_start];
        if !text.is_empty() {
            words.push(LyricWord {
                time_ms,
                text: text.to_string(),
            });
        }
    }

    words
}

fn is_metadata_tag_line(line: &str) -> bool {
    if !line.starts_with('[') || !line.ends_with(']') {
        return false;
    }
    let inner = &line[1..line.len() - 1];
    let Some(colon) = inner.find(':') else {
        return false;
    };
    let key = &inner[..colon];
    !key.is_empty() && key.bytes().all(|b| b.is_ascii_alphabetic())
}

/// Reads LRC text. Text with no timestamps at all comes back as untimed lines.
pub fn parse_lrc(content: &str) -> Vec<LyricLine> {
    if content.trim().is_empty() {
        return Vec::new();
    }

    let mut offset_ms: i64 = 0;
    let mut timed = Vec::new();
    let mut untimed = Vec::new();

    for raw in content.split(['\n', '\r']) {
        let line = raw.trim();
        if line.is_empty() {
            continue;
        }

        // `get` rather than indexing: byte 8 can fall inside a multi-byte character.
        let offset_value = line
            .get(..8)
            .filter(|prefix| prefix.eq_ignore_ascii_case("[offset:"))
            .and_then(|_| line.strip_suffix(']'))
            .and_then(|rest| rest.get(8..));
        if let Some(Ok(parsed)) = offset_value.map(|v| v.trim().parse::<i64>()) {
            offset_ms = parsed;
            continue;
        }

        let mut timestamps = Vec::new();
        let mut cursor = 0;
        let mut body_buf = String::with_capacity(line.len());

        while cursor < line.len() {
            if line.as_bytes()[cursor] == b'[' {
                if let Some(close_rel) = line[cursor + 1..].find(']') {
                    let inner = &line[cursor + 1..cursor + 1 + close_rel];
                    if let Some(raw_ms) = parse_tag_time(inner) {
                        timestamps.push(raw_ms.saturating_add(offset_ms).max(0));
                        cursor = cursor + 1 + close_rel + 1;
                        continue;
                    }
                }
            }
            // `cursor` only ever advances by whole characters or past ASCII brackets.
            let Some(ch) = line[cursor..].chars().next() else {
                break;
            };
            body_buf.push(ch);
            cursor += ch.len_utf8();
        }

        if !timestamps.is_empty() {
            let body = body_buf.trim();
            let words = parse_words(body, offset_ms);
            let mut clean_text = strip_angle_tags(body);
            if clean_text.is_empty() {
                clean_text = NOTHING_SUNG.to_string();
            }

            let first_ts = timestamps[0];
            for ts in timestamps {
                let line_words = if words.is_empty() || ts == first_ts {
                    words.clone()
                } else {
                    words
                        .iter()
                        .map(|w| LyricWord {
                            time_ms: (w.time_ms + (ts - first_ts)).max(0),
                            text: w.text.clone(),
                        })
                        .collect()
                };
                timed.push(LyricLine {
                    time_ms: ts,
                    text: clean_text.clone(),
                    has_timestamp: true,
                    words: line_words,
                });
            }
        } else if !is_metadata_tag_line(line) {
            let clean = strip_angle_tags(line);
            if !clean.is_empty() {
                untimed.push(LyricLine {
                    time_ms: 0,
                    text: clean,
                    has_timestamp: false,
                    words: Vec::new(),
                });
            }
        }
    }

    if !timed.is_empty() {
        timed.sort_by_key(|l| l.time_ms);
        timed
    } else {
        untimed
    }
}

/// The words of LRC text that have a time. None for text that is not timed.
pub fn sung_lines(content: &str) -> Vec<LyricLine> {
    let mut lines = parse_lrc(content);
    lines.retain(|line| line.has_timestamp && line.text != NOTHING_SUNG);
    lines
}

/// Writes the timed lines as LRC, for players that know nothing finer.
pub fn format(lines: &[LyricLine]) -> String {
    let timed = lines.iter().filter(|line| line.has_timestamp);
    let written: Vec<String> = timed
        .map(|line| {
            let ms = line.time_ms.max(0);
            let (minutes, seconds, hundredths) = (ms / 60_000, ms / 1_000 % 60, ms / 10 % 100);
            format!("[{minutes:02}:{seconds:02}.{hundredths:02}]{}", line.text)
        })
        .collect();
    written.join("\n")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_timed_offset_and_word_synced_lrc() {
        let lrc = "[ar:Daft Punk]\n[offset:500]\n[00:10.00]<00:10.00>One <00:10.50>More Time\n[00:05.00]Intro\n";
        let lines = parse_lrc(lrc);
        assert_eq!(lines.len(), 2);
        assert_eq!(lines[0].time_ms, 5500);
        assert_eq!(lines[0].text, "Intro");
        assert_eq!(lines[1].time_ms, 10500);
        assert_eq!(lines[1].text, "One More Time");
        assert_eq!(lines[1].words.len(), 2);
        assert_eq!(lines[1].words[0].time_ms, 10500);
        assert_eq!(lines[1].words[1].time_ms, 11000);
    }

    #[test]
    fn multibyte_tag_lines_do_not_panic() {
        let lines = parse_lrc("[作曲者:某人]\n[offset:é]\n[00:01.00]歌詞\n");
        assert_eq!(lines.len(), 1);
        assert_eq!(lines[0].text, "歌詞");
    }

    #[test]
    fn untimed_lyrics_are_kept_when_there_are_no_timestamps() {
        let lines = parse_lrc("[ti:Song]\nFirst line\nSecond line");
        assert_eq!(
            lines.iter().map(|l| l.text.as_str()).collect::<Vec<_>>(),
            ["First line", "Second line"]
        );
        assert!(lines.iter().all(|l| !l.has_timestamp));
    }

    #[test]
    fn only_words_with_a_time_are_sung() {
        let lines = sung_lines("[00:05.00]Two\n[00:03.00]\n[00:01.00]One");
        let words: Vec<_> = lines.iter().map(|line| line.text.as_str()).collect();
        assert_eq!(words, ["One", "Two"]);
        assert!(sung_lines("One\nTwo").is_empty());
    }

    #[test]
    fn lines_are_written_with_hundredths() {
        let lines = parse_lrc("[01:02.345]One\r[100:00.00]Two");
        assert_eq!(format(&lines), "[01:02.34]One\n[100:00.00]Two");
        assert_eq!(format(&parse_lrc("untimed")), "");
    }
}
