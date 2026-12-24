//! The part of the Lyricsfile format (YAML) that says when things are sung: the `text` and
//! `start_ms` of each of `lines`, and of each of their `words`.

use super::{LyricLine, LyricWord};

/// A list entry that is being read.
#[derive(Default)]
struct Entry {
    is_word: bool,
    text: Option<String>,
    start_ms: Option<i64>,
}

#[derive(Default)]
struct Reader {
    lines: Vec<LyricLine>,
    current: Option<LyricLine>,
}

impl Reader {
    fn end_line(&mut self) {
        if let Some(mut line) = self.current.take() {
            line.text = line.text.trim().to_owned();
            if !line.text.is_empty() {
                self.lines.push(line);
            }
        }
    }

    fn end_entry(&mut self, entry: Option<Entry>) {
        let Some(entry) = entry else { return };
        let Some(text) = entry.text else { return };
        if !entry.is_word {
            self.end_line();
            self.current = Some(LyricLine {
                time_ms: entry.start_ms.unwrap_or(0),
                text,
                has_timestamp: true,
                words: Vec::new(),
            });
        } else if let (Some(line), Some(time_ms)) = (&mut self.current, entry.start_ms) {
            line.words.push(LyricWord { time_ms, text });
        }
    }
}

pub fn parse_lyricsfile(yaml: &str) -> Vec<LyricLine> {
    let mut reader = Reader::default();
    let mut entry: Option<Entry> = None;
    let mut line_dash = None;
    for raw in yaml.split(['\n', '\r']) {
        let raw = raw.trim_end();
        let mut content = raw.trim_start();
        if content.is_empty() || content.starts_with('#') {
            continue;
        }
        let indent = raw.len() - content.len();
        if content == "-" || content.starts_with("- ") {
            reader.end_entry(entry.take());
            let is_word = line_dash.is_some_and(|dash| indent > dash);
            if !is_word {
                line_dash = Some(indent);
            }
            entry = Some(Entry {
                is_word,
                ..Entry::default()
            });
            content = content[1..].trim_start();
        }
        let (Some(entry), Some((key, value))) = (&mut entry, content.split_once(':')) else {
            continue;
        };
        let value = value.trim();
        match key.trim() {
            _ if value.is_empty() => {}
            "text" => entry.text = Some(unquote(value)),
            "start_ms" => entry.start_ms = unquote(value).trim().parse().ok(),
            _ => {}
        }
    }
    reader.end_entry(entry);
    reader.end_line();
    reader.lines.sort_by_key(|line| line.time_ms);
    reader.lines
}

fn unquote(value: &str) -> String {
    let inside = |quote| value.strip_prefix(quote)?.strip_suffix(quote);
    if let Some(text) = inside('\'') {
        return text.replace("''", "'");
    }
    if let Some(text) = inside('"') {
        return text.replace("\\\"", "\"").replace("\\\\", "\\");
    }
    value.to_owned()
}

#[cfg(test)]
mod tests {
    use super::super::line;
    use super::*;

    #[test]
    fn lines_and_words_are_read_with_their_times() {
        let yaml = "version: '1.0'\nlines:\n  - text: 'It''s a'\n    start_ms: 2000\n    words:\n      - text: \"It's \"\n        start_ms: 2000\n      - text: a\n        start_ms: 2300\n  # early\n  - text: First\n    start_ms: 1000\n  - start_ms: 5\n    text: ' '\n";
        assert_eq!(
            parse_lyricsfile(yaml),
            [
                line(1_000, "First", &[]),
                line(2_000, "It's a", &[(2_000, "It's "), (2_300, "a")])
            ]
        );
        assert!(parse_lyricsfile("").is_empty());
        assert!(parse_lyricsfile("text: '").is_empty());
    }
}
