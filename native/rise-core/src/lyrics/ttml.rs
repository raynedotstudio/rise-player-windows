//! Timed Text (TTML), as the community lyrics of Unison are written: a `p` for each line, with a
//! `span` for each word or syllable.

use std::collections::HashMap;

use quick_xml::events::{BytesStart, Event};
use quick_xml::Reader;

use super::{LyricLine, LyricWord};
use crate::text::match_key;

/// Real files go four deep. Reading is recursive, so there is a limit.
const DEEPEST: usize = 32;

#[derive(Default)]
struct Element {
    is_span: bool,
    begin: Option<String>,
    children: Vec<Node>,
}

enum Node {
    Text(String),
    Element(Element),
}

impl Element {
    fn read(start: &BytesStart<'_>) -> Self {
        let begin = start.try_get_attribute("begin").ok().flatten();
        Self {
            is_span: start.local_name().as_ref() == b"span",
            begin: begin.and_then(|value| Some(value.unescape_value().ok()?.into_owned())),
            children: Vec::new(),
        }
    }

    fn spans(&self) -> impl Iterator<Item = &Self> {
        self.children.iter().filter_map(|child| match child {
            Node::Element(element) if element.is_span => Some(element),
            _ => None,
        })
    }

    /// Whether this is a group of words inside a line, as backing vocals are.
    fn is_group(&self) -> bool {
        self.is_span && self.spans().next().is_some()
    }

    fn write_text(&self, out: &mut String) {
        for child in &self.children {
            match child {
                Node::Text(text) => out.push_str(text),
                Node::Element(element) => element.write_text(out),
            }
        }
    }

    fn text(&self) -> String {
        let mut text = String::new();
        self.write_text(&mut text);
        text
    }

    /// The text of a line, with backing vocals kept apart from the words around them.
    fn line_text(&self) -> String {
        let mut text = String::new();
        for child in &self.children {
            match child {
                Node::Text(gap) => text.push_str(gap),
                Node::Element(element) => {
                    let gap = if element.is_group() { " " } else { "" };
                    text.push_str(gap);
                    element.write_text(&mut text);
                    text.push_str(gap);
                }
            }
        }
        text.split_whitespace().collect::<Vec<_>>().join(" ")
    }

    /// The spaces between words are usually between the spans rather than in them, and a panel
    /// draws the words, so each word takes the space that follows it. Syllables of one word have
    /// none between them.
    fn read_words(&self, words: &mut Vec<LyricWord>) {
        for child in &self.children {
            match child {
                Node::Text(gap) if gap.contains(char::is_whitespace) => end_word(words),
                Node::Element(group) if group.is_group() => {
                    end_word(words);
                    group.read_words(words);
                    end_word(words);
                }
                Node::Element(span) if span.is_span => {
                    let text = span.text();
                    let begin = span.begin.as_deref().and_then(parse_time);
                    let Some(begin) = begin.filter(|_| !text.is_empty()) else {
                        continue;
                    };
                    // Backing vocals can start before the line's own words are over, but one word
                    // is lit at a time.
                    let time_ms = words.last().map_or(begin, |last| begin.max(last.time_ms));
                    words.push(LyricWord { time_ms, text });
                }
                Node::Text(_) | Node::Element(_) => {}
            }
        }
    }
}

fn end_word(words: &mut [LyricWord]) {
    if let Some(word) = words.last_mut() {
        if !word.text.ends_with(char::is_whitespace) {
            word.text.push(' ');
        }
    }
}

/// Every `p`; `None` when the text is not well-formed.
fn read_paragraphs(ttml: &str) -> Option<Vec<Element>> {
    let mut reader = Reader::from_str(ttml.trim_start_matches('\u{FEFF}'));
    let mut paragraphs = Vec::new();
    // The elements that are open, from the paragraph down.
    let mut open: Vec<Element> = Vec::new();
    let mut depth = 0usize;
    loop {
        let event = reader.read_event().ok()?;
        match event {
            Event::Start(start) => {
                depth += 1;
                if !open.is_empty() || start.local_name().as_ref() == b"p" {
                    open.push(Element::read(&start));
                }
                if open.len() > DEEPEST {
                    return None;
                }
            }
            Event::End(_) => {
                depth = depth.checked_sub(1)?;
                if let Some(done) = open.pop() {
                    match open.last_mut() {
                        Some(parent) => parent.children.push(Node::Element(done)),
                        None => paragraphs.push(done),
                    }
                }
            }
            Event::Text(text) => {
                if let Some(parent) = open.last_mut() {
                    let text = text.unescape().ok()?.into_owned();
                    parent.children.push(Node::Text(text));
                }
            }
            Event::CData(text) => {
                if let Some(parent) = open.last_mut() {
                    let text = String::from_utf8_lossy(&text).into_owned();
                    parent.children.push(Node::Text(text));
                }
            }
            Event::Eof => return (depth == 0).then_some(paragraphs),
            _ => {}
        }
    }
}

/// Whether a line has timed words and no space between any, so that spaced lyrics of the same song
/// are needed to tell where its words end.
pub fn needs_spacing(ttml: &str) -> bool {
    let lines = read_paragraphs(ttml).unwrap_or_default();
    lines.iter().any(|line| {
        let text = line.text();
        let text = text.trim();
        line.spans().next().is_some() && !text.is_empty() && !text.contains(char::is_whitespace)
    })
}

/// Reads the lines and their words. Lines without a time or any text are left out. `spaced` are
/// lines of the same song with spaces between the words, for files that have none.
pub fn parse_ttml(ttml: &str, spaced: &[&str]) -> Vec<LyricLine> {
    // Punctuation and case differ between sources, so only letters and digits are compared.
    let mut reference: HashMap<String, &str> = HashMap::new();
    for line in spaced {
        reference.entry(match_key(line)).or_insert(line.trim());
    }
    let mut lines = Vec::new();
    for paragraph in read_paragraphs(ttml).unwrap_or_default() {
        let Some(time_ms) = paragraph.begin.as_deref().and_then(parse_time) else {
            continue;
        };
        let mut text = paragraph.line_text();
        if text.is_empty() {
            continue;
        }
        let mut words = Vec::new();
        paragraph.read_words(&mut words);
        if !words.is_empty() && !text.contains(char::is_whitespace) {
            let key = match_key(&text);
            if let Some(spaced) = reference.get(&key).filter(|_| !key.is_empty()) {
                text = (*spaced).to_owned();
                space_syllables(spaced, &mut words);
            }
        }
        lines.push(LyricLine {
            time_ms,
            text,
            has_timestamp: true,
            words,
        });
    }
    lines.sort_by_key(|line| line.time_ms);
    lines
}

/// Appends a space to each syllable that ends a word of `line`. Letters are matched in order.
fn space_syllables(line: &str, syllables: &mut [LyricWord]) {
    let mut rest = line.chars().peekable();
    for syllable in syllables {
        for _ in syllable.text.chars().filter(|c| c.is_alphanumeric()) {
            while rest.next_if(|c| !c.is_alphanumeric()).is_some() {}
            rest.next();
        }
        // A comma or the like after the word comes before its space.
        let after = rest
            .clone()
            .find(|c| c.is_alphanumeric() || c.is_whitespace());
        if after.is_some_and(char::is_whitespace) && !syllable.text.ends_with(char::is_whitespace) {
            syllable.text.push(' ');
        }
    }
}

/// Whether more than a few of the lines have several timed words but no space between any, which
/// nobody can read. Scripts written without spaces, such as Japanese, are left out.
pub fn runs_together(lines: &[LyricLine]) -> bool {
    const FIRST_UNSPACED_SCRIPT: char = '\u{0E00}';
    let worded = lines.iter().filter(|line| {
        line.words.len() >= 3 && line.text.chars().all(|c| c < FIRST_UNSPACED_SCRIPT)
    });
    let (mut all, mut joined) = (0, 0);
    for line in worded {
        all += 1;
        joined += usize::from(!line.text.contains(char::is_whitespace));
    }
    joined > all / 5
}

/// The milliseconds of `h:mm:ss.fff`, `m:ss.fff` or plain seconds.
fn parse_time(text: &str) -> Option<i64> {
    let mut parts = text.trim().rsplit(':');
    let mut seconds: f64 = parts.next()?.trim().parse().ok()?;
    for unit in [60.0, 3_600.0] {
        if let Some(part) = parts.next() {
            seconds += part.trim().parse::<u32>().map(f64::from).ok()? * unit;
        }
    }
    let is_time = parts.next().is_none() && (0.0..1e9).contains(&seconds);
    is_time.then(|| (seconds * 1_000.0).round() as i64)
}

#[cfg(test)]
mod tests {
    use super::super::line as sung;
    use super::*;

    fn read(line: &str, spaced: &[&str]) -> (String, Vec<String>) {
        let ttml = format!("<tt xmlns=\"http://www.w3.org/ns/ttml\"><body><div><p begin=\"1.0\" end=\"4.0\">{line}</p></div></body></tt>");
        let line = parse_ttml(&ttml, spaced).remove(0);
        let words = line.words.into_iter().map(|word| word.text).collect();
        (line.text, words)
    }

    #[test]
    fn the_spaces_between_timed_words_are_kept() {
        let (text, words) = read("<span begin=\"1.0\">No</span><span begin=\"1.2\">body</span> <span begin=\"1.5\">pray,</span> <span begin=\"2.0\">now</span>", &[]);
        assert_eq!(text, "Nobody pray, now");
        assert_eq!(words, ["No", "body ", "pray, ", "now"]);
    }

    #[test]
    fn backing_vocals_are_kept_apart() {
        let (text, words) = read("<span begin=\"1.0\">poor</span> <span begin=\"1.2\">boy</span><span role=\"x-bg\"><span begin=\"1.5\">Poor</span> <span begin=\"1.8\">boy</span></span>", &[]);
        assert_eq!(text, "poor boy Poor boy");
        assert_eq!(words, ["poor ", "boy ", "Poor ", "boy "]);
    }

    #[test]
    fn missing_spaces_are_taken_from_the_reference() {
        let line = "<span begin=\"1.0\">pray,</span><span begin=\"2.0\">now</span>";
        assert_eq!(read(line, &["Pray, now"]).1, ["pray, ", "now"]);
        assert_eq!(read(line, &["Another"]).1, ["pray,", "now"]);
        assert!(needs_spacing(&format!("<p>{line}</p>")));
        assert!(!needs_spacing("<p><span>a</span> <span>b</span></p>"));
    }

    #[test]
    fn timed_words_without_spaces_run_together() {
        assert!(runs_together(&[
            sung(0, "I'mjusta", &[(0, "I'm"), (0, "just"), (0, "a")]),
            sung(0, "poor boy now", &[(0, "poor "), (0, "boy "), (0, "now")]),
        ]));
        assert!(!runs_together(&[
            sung(0, "I'm just a", &[(0, "I'm "), (0, "just "), (0, "a")]),
            sung(0, "Hallelujah", &[(0, "Hal"), (0, "lelujah")]),
            sung(0, "Untimed", &[]),
        ]));
        assert!(!runs_together(&[sung(
            0,
            "夜に駆ける",
            &[(0, "夜"), (0, "に"), (0, "駆ける")]
        )]));
    }

    #[test]
    fn clock_times_are_read() {
        assert_eq!(parse_time("12.5"), Some(12_500));
        assert_eq!(parse_time("1:02.345"), Some(62_345));
        assert_eq!(parse_time("1:00:01"), Some(3_601_000));
        for bad in ["", "x", "1:2:3:4", "a:1", "inf", "-1"] {
            assert_eq!(parse_time(bad), None, "{bad}");
        }
    }

    #[test]
    fn broken_or_endless_nesting_gives_no_lines() {
        assert!(parse_ttml("<tt><p begin=\"1\">a", &[]).is_empty());
        assert!(parse_ttml("<tt><p begin=\"1\">a</tt>", &[]).is_empty());
        let deep = format!(
            "<p begin=\"1\">{}a{}</p>",
            "<span>".repeat(100_000),
            "</span>".repeat(100_000)
        );
        assert!(parse_ttml(&deep, &[]).is_empty());
    }
}
