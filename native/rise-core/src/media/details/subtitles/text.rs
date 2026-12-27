//! Files of subtitles: `SubRip`, `WebVTT` and `SubStation Alpha`.

/// A line of subtitles, with its times in milliseconds.
#[derive(Debug, Clone, PartialEq, Eq)]
pub(super) struct Line {
    pub start: u64,
    pub end: u64,
    /// May have `<i>`, `<b>` and `<u>`, and nothing else that is marked.
    pub text: String,
}

/// What `SubStation Alpha` has besides the text.
#[derive(Debug)]
pub(super) struct Styled {
    /// Everything before the lines.
    pub head: String,
    /// Whether it is of the version before the one that is common.
    pub is_old: bool,
    /// Each line as Matroska keeps it, without its times and its number.
    pub lines: Vec<(u64, u64, String)>,
}

#[derive(Debug)]
pub(super) struct Sheet {
    /// In the order they are shown.
    pub lines: Vec<Line>,
    pub styled: Option<Styled>,
}

/// The text of a file, whatever wrote it. What is not UTF-8 is most often from an older Windows.
pub(super) fn decode(bytes: &[u8]) -> String {
    const FROM_80: [char; 32] = [
        '€', '\u{81}', '‚', 'ƒ', '„', '…', '†', '‡', 'ˆ', '‰', 'Š', '‹', 'Œ', '\u{8D}', 'Ž',
        '\u{8F}', '\u{90}', '‘', '’', '“', '”', '•', '–', '—', '˜', '™', 'š', '›', 'œ', '\u{9D}',
        'ž', 'Ÿ',
    ];
    let wide = |bytes: &[u8], unit: fn([u8; 2]) -> u16| {
        let pairs = bytes.chunks_exact(2).map(|pair| unit([pair[0], pair[1]]));
        String::from_utf16_lossy(&pairs.collect::<Vec<_>>())
    };
    match bytes {
        [0xFF, 0xFE, rest @ ..] => wide(rest, u16::from_le_bytes),
        [0xFE, 0xFF, rest @ ..] => wide(rest, u16::from_be_bytes),
        _ => {
            let bytes = bytes.strip_prefix(b"\xEF\xBB\xBF").unwrap_or(bytes);
            std::str::from_utf8(bytes).map_or_else(
                |_| {
                    let letter = |byte: &u8| match byte {
                        0x80..=0x9F => FROM_80[usize::from(byte - 0x80)],
                        _ => char::from(*byte),
                    };
                    bytes.iter().map(letter).collect()
                },
                str::to_owned,
            )
        }
    }
}

/// `1:02:03,456`, `02:03.456` or `1:02:03.45`.
fn time(text: &str) -> Option<u64> {
    let (whole, part) = text.trim().split_once([',', '.'])?;
    let mut seconds = 0_u64;
    for number in whole.split(':') {
        let number: u64 = number.trim().parse().ok()?;
        seconds = seconds.checked_mul(60)?.checked_add(number)?;
    }
    let digits: String = part.chars().take_while(char::is_ascii_digit).collect();
    let part: u64 = format!("{digits:0<3}").get(..3)?.parse().ok()?;
    seconds.checked_mul(1000)?.checked_add(part)
}

/// Keeps the italics and such, and drops other marks.
fn plain(text: &str) -> String {
    let mut all = String::with_capacity(text.len());
    let mut rest = text;
    while let Some(at) = rest.find(['<', '{', '&']) {
        all.push_str(&rest[..at]);
        rest = &rest[at..];
        let mark = match rest.as_bytes()[0] {
            b'<' => rest.find('>').map(|end| &rest[..=end]),
            // `{\an8}` is not for reading, and `{sic}` is.
            b'{' if rest.starts_with("{\\") => rest.find('}').map(|end| &rest[..=end]),
            _ => None,
        };
        let known = [
            ("&amp;", "&"),
            ("&lt;", "<"),
            ("&gt;", ">"),
            ("&nbsp;", "\u{A0}"),
            ("&lrm;", "\u{200E}"),
            ("&rlm;", "\u{200F}"),
        ];
        if let Some(mark) = mark {
            let name = mark.to_ascii_lowercase();
            if ["<i>", "</i>", "<b>", "</b>", "<u>", "</u>"].contains(&name.as_str()) {
                all.push_str(&name);
            }
            rest = &rest[mark.len()..];
        } else if let Some((name, letter)) = known.iter().find(|(name, _)| rest.starts_with(name)) {
            all.push_str(letter);
            rest = &rest[name.len()..];
        } else {
            all.push_str(&rest[..1]);
            rest = &rest[1..];
        }
    }
    all.push_str(rest);
    all
}

/// The text of a styled line.
fn unstyled(text: &str) -> String {
    let text = text
        .replace("{\\i1}", "<i>")
        .replace("{\\i0}", "</i>")
        .replace("{\\b1}", "<b>")
        .replace("{\\b0}", "</b>");
    let text = text
        .replace("\\N", "\n")
        .replace("\\n", "\n")
        .replace("\\h", "\u{A0}");
    plain(&text)
}

fn timed(text: &str) -> Vec<Line> {
    let mut all: Vec<Line> = Vec::new();
    let mut is_in_line = false;
    let rows: Vec<&str> = text.lines().collect();
    for (at, row) in rows.iter().enumerate() {
        let times = row.split_once("-->").and_then(|(start, end)| {
            // The places of `WebVTT` come after the time.
            let end = end.split_whitespace().next()?;
            Some((time(start)?, time(end)?))
        });
        if let Some((start, end)) = times {
            is_in_line = true;
            all.push(Line {
                start,
                end,
                text: String::new(),
            });
            continue;
        }
        // Some files have empty rows inside a line, so it ends at the number of the next one.
        let is_time = |row: Option<&&str>| row.is_some_and(|row| row.contains("-->"));
        let is_end = row.trim().is_empty()
            && rows[at + 1..]
                .iter()
                .position(|row| !row.trim().is_empty())
                .map_or(true, |next| {
                    let next = at + 1 + next;
                    is_time(rows.get(next))
                        || is_time(rows.get(next + 1))
                        || rows[next].starts_with("NOTE")
                });
        if is_end {
            is_in_line = false;
        } else if let (true, Some(line)) = (is_in_line, all.last_mut()) {
            if !line.text.is_empty() {
                line.text.push('\n');
            }
            line.text.push_str(row.trim_end());
        }
    }
    all
}

fn styled(text: &str) -> Option<(Styled, Vec<Line>)> {
    let mut head = String::new();
    let mut names: Option<Vec<String>> = None;
    let mut is_in_lines = false;
    let mut lines = Vec::new();
    let mut read = Vec::new();
    for row in text.lines() {
        let row = row.trim_end();
        if row.starts_with('[') {
            is_in_lines = row.eq_ignore_ascii_case("[events]");
            // What comes after the lines cannot be kept.
            if !lines.is_empty() {
                continue;
            }
        }
        let field = |name: &str| {
            let (start, rest) = row.split_once(':')?;
            start.trim().eq_ignore_ascii_case(name).then_some(rest)
        };
        if let Some(rest) = field("Dialogue").filter(|_| is_in_lines) {
            let names = names.as_ref()?;
            let values: Vec<&str> = rest.trim_start().splitn(names.len(), ',').collect();
            let get = |name: &str| {
                let at = names.iter().position(|n| n.eq_ignore_ascii_case(name));
                at.and_then(|at| values.get(at)).copied()
            };
            let (Some(start), Some(end)) = (get("Start").and_then(time), get("End").and_then(time))
            else {
                continue;
            };
            let words = get("Text").unwrap_or_default();
            let first = get("Layer").or(get("Marked")).unwrap_or("0").trim();
            let kept = [
                first,
                get("Style").unwrap_or("Default"),
                get("Name").or(get("Actor")).unwrap_or_default(),
                get("MarginL").unwrap_or("0"),
                get("MarginR").unwrap_or("0"),
                get("MarginV").unwrap_or("0"),
                get("Effect").unwrap_or_default(),
                words,
            ];
            lines.push((start, end, kept.join(",")));
            // A drawing has no text.
            if !words.contains("\\p1") {
                read.push(Line {
                    start,
                    end,
                    text: unstyled(words),
                });
            }
        } else if field("Comment").is_some_and(|_| is_in_lines) || !lines.is_empty() {
            // Nothing that is shown.
        } else {
            if let Some(rest) = field("Format").filter(|_| is_in_lines) {
                names = Some(rest.split(',').map(|name| name.trim().to_owned()).collect());
            }
            head.push_str(row);
            head.push_str("\r\n");
        }
    }
    lines.retain(|(start, end, _)| end > start);
    lines.sort_by_key(|(start, ..)| *start);
    let is_old = !head.to_ascii_lowercase().contains("v4+");
    let styled = Styled {
        head,
        is_old,
        lines,
    };
    (!styled.lines.is_empty()).then_some((styled, read))
}

impl Sheet {
    /// None when there is nothing to show in it.
    pub fn parse(text: &str) -> Option<Self> {
        let is_styled = text
            .lines()
            .any(|row| row.trim().eq_ignore_ascii_case("[events]"));
        let (styled, mut lines) = if is_styled {
            let (styled, lines) = styled(text)?;
            (Some(styled), lines)
        } else {
            let mut lines = timed(text);
            for line in &mut lines {
                line.text = plain(&line.text);
            }
            (None, lines)
        };
        lines.retain(|line| line.end > line.start && !line.text.trim().is_empty());
        lines.sort_by_key(|line| line.start);
        (styled.is_some() || !lines.is_empty()).then_some(Self { lines, styled })
    }

    /// The lines after each other, for formats that show one at a time. Those at the same time are
    /// put together.
    pub fn one_at_a_time(&self) -> Vec<Line> {
        let mut times: Vec<u64> = self.lines.iter().flat_map(|l| [l.start, l.end]).collect();
        times.sort_unstable();
        times.dedup();
        let mut all: Vec<Line> = Vec::new();
        let mut shown: Vec<&Line> = Vec::new();
        let mut next = self.lines.iter().peekable();
        for pair in times.windows(2) {
            let (start, end) = (pair[0], pair[1]);
            shown.retain(|line| line.end > start);
            while let Some(line) = next.next_if(|line| line.start <= start) {
                shown.push(line);
            }
            if shown.is_empty() {
                continue;
            }
            let text: Vec<_> = shown.iter().map(|line| line.text.as_str()).collect();
            let text = text.join("\n");
            match all.last_mut() {
                Some(last) if last.end == start && last.text == text => last.end = end,
                _ => all.push(Line { start, end, text }),
            }
        }
        all
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn line(start: u64, end: u64, text: &str) -> Line {
        Line {
            start,
            end,
            text: text.into(),
        }
    }

    #[test]
    fn subrip_is_read_with_its_faults() {
        let text = "1\r\n00:00:01,000 --> 00:00:02,500\r\n<font color=red><I>Hello</I></font>\r\n\r\nthere & you\r\n\r\n\
                    2\r\n00:01:00,5 --> 00:01:02,000\r\n{\\an8}Up {sic}\r\n\r\n3\r\n00:00:05,000 --> 00:00:04,000\r\nbackwards\r\n";
        let sheet = Sheet::parse(text).expect("read");
        let hello = "<i>Hello</i>\n\nthere & you";
        assert_eq!(
            sheet.lines,
            [line(1000, 2500, hello), line(60_500, 62_000, "Up {sic}")]
        );
        assert!(Sheet::parse("only text").is_none());
        assert!(Sheet::parse("").is_none());
    }

    #[test]
    fn webvtt_loses_what_only_it_has() {
        let text = "WEBVTT\n\nSTYLE\n::cue { color: red }\n\nintro\n00:01.000 --> 00:02.000 line:0\n<v Ann>Hi &amp; <c.x>bye</c>\n\nNOTE not shown\n\n00:03.000 --> 00:04.000\nEnd\n";
        let sheet = Sheet::parse(text).expect("read");
        assert_eq!(
            sheet.lines,
            [line(1000, 2000, "Hi & bye"), line(3000, 4000, "End")]
        );
    }

    #[test]
    fn styled_lines_are_kept_and_read() {
        let text = "[Script Info]\nTitle: x\n\n[V4+ Styles]\nFormat: Name\nStyle: Default\n\n[Events]\n\
                    Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n\
                    Comment: 0,0:00:00.00,0:00:01.00,Default,,0,0,0,,no\n\
                    Dialogue: 2,0:00:05.10,0:00:06.00,Top,Ann,0,0,0,,{\\i1}One{\\i0}, two\\Nthree\n";
        let sheet = Sheet::parse(text).expect("read");
        let styled = sheet.styled.expect("styled");
        assert!(!styled.is_old && styled.head.ends_with("Text\r\n"));
        let kept = "2,Top,Ann,0,0,0,,{\\i1}One{\\i0}, two\\Nthree";
        assert_eq!(styled.lines, [(5100, 6000, kept.to_owned())]);
        assert_eq!(sheet.lines, [line(5100, 6000, "<i>One</i>, two\nthree")]);
    }

    #[test]
    fn lines_at_once_are_put_together() {
        let sheet = Sheet {
            lines: vec![line(0, 10, "a"), line(5, 20, "b"), line(30, 40, "c")],
            styled: None,
        };
        let all = [
            line(0, 5, "a"),
            line(5, 10, "a\nb"),
            line(10, 20, "b"),
            line(30, 40, "c"),
        ];
        assert_eq!(sheet.one_at_a_time(), all);
    }

    #[test]
    fn an_older_file_has_its_letters() {
        assert_eq!(decode(b"caf\xE9 \x85"), "café …");
        assert_eq!(decode(b"\xFF\xFEa\0"), "a");
        assert_eq!(decode("\u{FEFF}é".as_bytes()), "é");
    }
}
