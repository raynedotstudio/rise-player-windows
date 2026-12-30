//! Lyrics: reading them from files and from what the online services answer, when each line and
//! word is sung, and who made the song. Asking the services is in `streaming::client`.

pub mod clock;
pub mod credits;
pub mod file;
mod lrc;
mod lyricsfile;
pub mod musicbrainz;
pub mod services;
pub mod settings;
mod timeline;
mod ttml;

use serde::{Deserialize, Serialize};

pub use lrc::{format, parse_lrc, sung_lines};
pub use lyricsfile::parse_lyricsfile;
pub use timeline::{rows, Row, RowKind, TimedWord};
pub use ttml::{needs_spacing, parse_ttml, runs_together};

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct LyricWord {
    pub time_ms: i64,
    pub text: String,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct LyricLine {
    pub time_ms: i64,
    pub text: String,
    pub has_timestamp: bool,
    pub words: Vec<LyricWord>,
}

/// Where a song's lyrics came from, for the credit under them. Everything is empty for a file's own.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Credit {
    pub source: &'static str,
    pub source_name: String,
    pub source_url: String,
    pub submitter: String,
    pub submitter_key_id: String,
    pub video_id: String,
}

/// A song's lyrics as they are shown.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Sheet {
    pub rows: Vec<Row>,
    /// The words alone, a line each.
    pub text: String,
    pub is_timed: bool,
    pub credit: Credit,
    /// What to write into the song's file; empty when there is nothing to.
    pub synced_text: String,
}

impl Sheet {
    pub fn of(lines: &[LyricLine]) -> Self {
        let words: Vec<&str> = lines.iter().map(|line| line.text.as_str()).collect();
        Self {
            rows: rows(lines),
            text: words.join("\n"),
            is_timed: lines.iter().any(|line| line.has_timestamp),
            ..Self::default()
        }
    }
}

#[cfg(test)]
pub(crate) fn line(time_ms: i64, text: &str, words: &[(i64, &str)]) -> LyricLine {
    LyricLine {
        time_ms,
        text: text.to_owned(),
        has_timestamp: true,
        words: words
            .iter()
            .map(|&(time_ms, text)| LyricWord {
                time_ms,
                text: text.to_owned(),
            })
            .collect(),
    }
}
