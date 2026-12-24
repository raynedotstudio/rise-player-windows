//! The rows of a lyrics panel: how long each line and word lasts, which files leave out, and where
//! the singing stops for long enough to show it.

use serde::Serialize;

use super::{LyricLine, LyricWord};

/// A shorter pause passes before there is anything to see.
const MIN_INTERLUDE_MS: i64 = 4_000;
/// How long a word is sung for, at most, when the next one does not come sooner. Longer words take
/// longer.
const WORD_BASE_MS: i64 = 450;
const WORD_PER_LETTER_MS: i64 = 160;
/// How long a line without word times takes to sing, roughly.
const LINE_BASE_MS: i64 = 2_000;
const LINE_PER_LETTER_MS: i64 = 90;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum RowKind {
    Line,
    /// A stretch with nothing sung, such as the intro.
    Interlude,
}

/// A word, or a syllable of one, and when it is sung.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct TimedWord {
    pub text: String,
    pub start_ms: i64,
    pub end_ms: i64,
    /// False for a syllable with more of its word to come, which must stay on the same line.
    pub ends_word: bool,
}

/// One row of the panel.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Row {
    pub kind: RowKind,
    pub text: String,
    pub start_ms: i64,
    pub end_ms: i64,
    /// Either every row of a song is timed, in order, or none is.
    pub is_timed: bool,
    pub words: Vec<TimedWord>,
}

/// The rows for the lines of a song.
pub fn rows(lines: &[LyricLine]) -> Vec<Row> {
    let mut timed: Vec<&LyricLine> = lines.iter().filter(|line| line.has_timestamp).collect();
    if timed.is_empty() {
        let untimed = lines.iter().map(|line| Row {
            kind: RowKind::Line,
            text: line.text.clone(),
            start_ms: 0,
            end_ms: 0,
            is_timed: false,
            words: Vec::new(),
        });
        return untimed.collect();
    }
    timed.sort_by_key(|line| line.time_ms);

    let mut rows = Vec::with_capacity(timed.len() + 4);
    let mut sung_until = 0;
    for (i, line) in timed.iter().enumerate() {
        // Files mark an instrumental with a note or an empty line. The time until the next words
        // says it all.
        if is_silent(&line.text) {
            continue;
        }
        if line.time_ms.saturating_sub(sung_until) >= MIN_INTERLUDE_MS {
            rows.push(Row {
                kind: RowKind::Interlude,
                text: String::new(),
                start_ms: sung_until,
                end_ms: line.time_ms,
                is_timed: true,
                words: Vec::new(),
            });
        }
        let next = timed.get(i + 1).map_or(i64::MAX, |line| line.time_ms);
        let words = time_words(&line.words, next);
        let end = words.last().map_or_else(
            || {
                let singing = LINE_BASE_MS + letters(&line.text) * LINE_PER_LETTER_MS;
                line.time_ms.saturating_add(singing)
            },
            |word| word.end_ms,
        );
        sung_until = end.min(next);
        rows.push(Row {
            kind: RowKind::Line,
            text: line.text.clone(),
            start_ms: line.time_ms,
            end_ms: sung_until,
            is_timed: true,
            words,
        });
    }
    rows
}

fn time_words(words: &[LyricWord], next_line_ms: i64) -> Vec<TimedWord> {
    let mut timed = Vec::with_capacity(words.len());
    for (i, word) in words.iter().enumerate() {
        // A space on its own only marks where the word before it ends.
        let text = word.text.trim();
        if text.is_empty() {
            continue;
        }
        let after = &words[i + 1..];
        let next = after.iter().find(|word| !word.text.trim().is_empty());
        let latest = WORD_BASE_MS + letters(text) * WORD_PER_LETTER_MS;
        let end = next
            .map_or(next_line_ms, |next| next.time_ms)
            .min(word.time_ms.saturating_add(latest));
        timed.push(TimedWord {
            text: text.to_owned(),
            start_ms: word.time_ms,
            end_ms: end.max(word.time_ms),
            ends_word: next.is_none()
                || word.text.ends_with(char::is_whitespace)
                || after[0].text.starts_with(char::is_whitespace),
        });
    }
    timed
}

fn letters(text: &str) -> i64 {
    i64::try_from(text.chars().count()).unwrap_or(i64::from(i32::MAX))
}

fn is_silent(text: &str) -> bool {
    text.chars()
        .all(|c| c.is_whitespace() || matches!(c, '♪' | '♫' | '.' | '…'))
}

#[cfg(test)]
mod tests {
    use super::super::line;
    use super::*;

    #[test]
    fn the_intro_and_long_breaks_are_interludes() {
        let rows = rows(&[
            line(8_000, "One", &[]),
            line(12_000, "♪", &[]),
            line(30_000, "Two", &[]),
        ]);
        let kinds: Vec<RowKind> = rows.iter().map(|row| row.kind).collect();
        use RowKind::{Interlude, Line};
        assert_eq!(kinds, [Interlude, Line, Interlude, Line]);
        assert_eq!((rows[0].start_ms, rows[0].end_ms), (0, 8_000));
        assert_eq!(rows[2].end_ms, 30_000);
    }

    #[test]
    fn short_pauses_and_closing_notes_are_left_out() {
        let rows = rows(&[
            line(1_000, "One", &[]),
            line(3_000, "", &[]),
            line(4_500, "Two", &[]),
            line(9_000, "...", &[]),
        ]);
        let texts: Vec<&str> = rows.iter().map(|row| row.text.as_str()).collect();
        assert_eq!(texts, ["One", "Two"]);
    }

    #[test]
    fn untimed_lines_are_kept_as_they_are() {
        let mut lines = [line(0, "One", &[]), line(0, "Two", &[])];
        for line in &mut lines {
            line.has_timestamp = false;
        }
        let rows = rows(&lines);
        assert_eq!(rows.len(), 2);
        assert!(rows.iter().all(|row| !row.is_timed));
    }

    #[test]
    fn words_end_when_the_next_starts_or_they_fade_out() {
        let sung = [(1_000, "Hel"), (1_200, "lo "), (1_500, "there")];
        let rows = rows(&[line(1_000, "Hello there", &sung), line(60_000, "End", &[])]);
        let words = &rows[0].words;
        assert_eq!(words[0].end_ms, 1_200);
        assert!(!words[0].ends_word && words[1].ends_word);
        assert_eq!(words[1].text, "lo");
        assert!((1_501..4_000).contains(&words[2].end_ms));
        assert_eq!(rows[0].end_ms, words[2].end_ms);
    }

    #[test]
    fn a_space_may_be_a_word_of_its_own() {
        let rows = rows(&[line(0, "a b", &[(0, "a"), (100, " "), (200, "b")])]);
        let words = &rows[0].words;
        assert_eq!(words.len(), 2);
        assert!(words[0].ends_word);
        assert_eq!(words[0].end_ms, 200);
    }
}
