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

/// A start closer than this to where playback is counts as the one it is at.
const NEAR_MS: f64 = 1000.0;

/// Where a jump to the next or the previous of these starts goes. `None` past the last or first.
pub fn jump(starts_ms: &[f64], position_ms: f64, is_forward: bool) -> Option<f64> {
    let starts = starts_ms.iter().copied();
    if is_forward {
        starts
            .filter(|start| *start > position_ms + NEAR_MS)
            .reduce(f64::min)
    } else {
        starts
            .filter(|start| *start < position_ms - NEAR_MS)
            .reduce(f64::max)
    }
}

/// The parts of a chapter that following it takes.
#[derive(Debug, Clone, Copy, PartialEq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Span {
    pub time_ms: f64,
    pub end_ms: f64,
    pub is_intro: bool,
}

/// Where playback is among the chapters, by their number in the list.
#[derive(Debug, Clone, Copy, Default, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Among {
    /// The last one that has started. `None` before the first.
    pub current: Option<usize>,
    /// The opening that playback is in.
    pub intro: Option<usize>,
    /// Where in it the button to skip it came up.
    pub shown_from_ms: f64,
    pub offers_skip: bool,
}

/// How long the button to skip an opening shows. It goes away for someone who wants to watch it.
const SKIP_SHOWS_MS: f64 = 8000.0;

/// Follows playback to a new position. `before` is what this gave last for the same chapters.
pub fn follow(chapters: &[Span], position_ms: f64, speed: f64, before: Among) -> Among {
    let started = chapters
        .iter()
        .take_while(|chapter| chapter.time_ms <= position_ms)
        .count();
    let current = started.checked_sub(1);
    let intro =
        current.filter(|&index| chapters[index].is_intro && position_ms < chapters[index].end_ms);
    let shown_from_ms = if intro == before.intro {
        // Someone who went back in it is offered it again.
        before.shown_from_ms.min(position_ms)
    } else {
        position_ms
    };
    Among {
        current,
        intro,
        shown_from_ms,
        offers_skip: intro.is_some()
            && position_ms - shown_from_ms < SKIP_SHOWS_MS * speed.max(1.0),
    }
}

/// Where chapters start as parts of the whole, for the marks on the seek bar. None at its ends.
pub fn marks(starts_ms: &[f64], duration_ms: f64) -> Vec<f64> {
    let parts = starts_ms.iter().map(|start| start / duration_ms);
    parts.filter(|part| *part > 0.0 && *part < 1.0).collect()
}

fn is_intro_title(title: &str) -> bool {
    let title = title.to_lowercase();
    title.contains("intro") || title.contains("opening")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_jump_goes_to_the_nearest_start() {
        let starts = [10_000.0, 20_000.0, 30_000.0];
        assert_eq!(jump(&starts, 15_000.0, true), Some(20_000.0));
        assert_eq!(jump(&starts, 19_500.0, true), Some(30_000.0));
        assert_eq!(jump(&starts, 20_500.0, false), Some(10_000.0));
        assert_eq!(jump(&starts, 30_000.0, true), None);
        assert_eq!(jump(&starts, 5_000.0, false), None);
    }

    #[test]
    fn an_opening_can_be_skipped_for_a_while() {
        let span = |time_ms, end_ms, is_intro| Span {
            time_ms,
            end_ms,
            is_intro,
        };
        let chapters = [
            span(1_000.0, 90_000.0, true),
            span(90_000.0, 120_000.0, false),
        ];
        let seen = |among: Among| (among.current, among.intro, among.offers_skip);
        let go = |to, speed, before| follow(&chapters, to, speed, before);

        let before = go(500.0, 1.0, Among::default());
        assert_eq!(seen(before), (None, None, false));
        let shown = go(1_000.0, 1.0, before);
        assert_eq!(seen(shown), (Some(0), Some(0), true));
        assert!(go(8_900.0, 1.0, shown).offers_skip);
        let over = go(9_000.0, 1.0, shown);
        assert_eq!(seen(over), (Some(0), Some(0), false));
        // The same time on the clock at double speed.
        assert!(go(15_000.0, 2.0, shown).offers_skip);
        let late = go(20_000.0, 1.0, before);
        assert!(go(10_000.0, 1.0, late).offers_skip, "went back in it");
        assert_eq!(seen(go(90_000.0, 1.0, over)), (Some(1), None, false));
        assert_eq!(seen(follow(&[], 5.0, 1.0, over)), (None, None, false));
    }

    #[test]
    fn marks_are_drawn_inside_the_seek_bar() {
        assert_eq!(marks(&[0.0, 25.0, 100.0], 100.0), [0.25]);
    }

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
