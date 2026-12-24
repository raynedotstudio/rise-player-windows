//! The chapters of a video or a long recording.

use serde::{Deserialize, Serialize};

/// Where a chapter starts, as a file says.
#[derive(Debug, Clone, PartialEq, Deserialize)]
pub struct ChapterStart {
    #[serde(default)]
    pub title: String,
    /// In seconds.
    pub time: f64,
}

/// Times are milliseconds.
#[derive(Debug, Clone, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Chapter {
    pub title: String,
    pub time_ms: f64,
    /// Where the next one starts; the last runs to the end.
    pub end_ms: f64,
    /// An opening the viewer may want to skip.
    pub is_intro: bool,
}

pub fn chapters(starts: Vec<ChapterStart>, duration_ms: f64) -> Vec<Chapter> {
    let times: Vec<f64> = starts.iter().map(|start| start.time * 1000.0).collect();
    let named = |index: usize, title: String| match title.trim() {
        "" => format!("Chapter {}", index + 1),
        _ => title,
    };
    starts
        .into_iter()
        .enumerate()
        .map(|(index, start)| {
            let end_ms = times.get(index + 1).copied().unwrap_or(duration_ms);
            Chapter {
                is_intro: end_ms > 0.0 && is_intro_title(&start.title),
                title: named(index, start.title),
                time_ms: times[index],
                end_ms,
            }
        })
        .collect()
}

fn is_intro_title(title: &str) -> bool {
    let title = title.to_lowercase();
    title.contains("intro") || title.contains("opening")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn each_chapter_runs_until_the_next() {
        let start = |title: &str, time| ChapterStart {
            title: title.into(),
            time,
        };
        let starts = vec![start("Opening", 0.0), start(" ", 90.0), start("End", 100.5)];
        let read: Vec<_> = chapters(starts, 120_000.0)
            .into_iter()
            .map(|c| (c.title, c.time_ms, c.end_ms, c.is_intro))
            .collect();
        let expected = [
            ("Opening".to_owned(), 0.0, 90_000.0, true),
            ("Chapter 2".to_owned(), 90_000.0, 100_500.0, false),
            ("End".to_owned(), 100_500.0, 120_000.0, false),
        ];
        assert_eq!(read, expected);
    }
}
