//! What follows the current track: what to get ready, and what the queue does when tracks end,
//! arrive or go away.

use std::collections::HashSet;

use serde::Serialize;

use super::conductor::Engine;
use super::queue::Removal;
use super::session::{preload_index, track_end_action};
use super::{PlaybackQueue, RepeatMode, TrackEndAction};
use crate::media::source::{disc_of, drive_name, is, kinds_of};
use crate::text::same_ignoring_case;

/// How the queue moves on.
#[derive(Debug, Clone, Copy)]
pub struct Course {
    pub repeat: RepeatMode,
    pub is_shuffling: bool,
    /// The user has asked to stop after this track.
    pub stops_after: bool,
}

/// What to get ready while a track plays, so that a skip starts at once.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Upcoming {
    /// What follows by itself, without a gap.
    pub next: Option<String>,
    pub previous: Option<String>,
    /// The stream after the next, whose address takes a while to look up.
    pub later: Option<String>,
    pub next_engine: Engine,
    /// The next is a link, of which it may not be known what it is called.
    pub is_next_stream: bool,
    /// The next can only follow without a gap once its address has been looked up.
    pub waits_for_address: bool,
}

impl PlaybackQueue {
    pub fn upcoming(&self, course: Course) -> Upcoming {
        let at = |index: usize| self.files().get(index).map(ToString::to_string);
        let next = if course.stops_after {
            None
        } else {
            preload_index(self, course.repeat, course.is_shuffling)
        };
        let later = next
            .filter(|_| !course.is_shuffling)
            .and_then(|i| at(i + 1));
        let next = next.and_then(at);
        let kinds = next.as_deref().map_or(0, kinds_of);
        Upcoming {
            next_engine: next.as_deref().map(Engine::of).unwrap_or_default(),
            is_next_stream: kinds & is::STREAM != 0,
            waits_for_address: kinds & is::YOUTUBE_MUSIC != 0,
            next,
            previous: self.previous_index(course.is_shuffling).and_then(at),
            later: later.filter(|path| kinds_of(path) & is::STREAM != 0),
        }
    }

    fn previous_index(&self, shuffling: bool) -> Option<usize> {
        if shuffling && self.has_multiple() {
            let position = self.shuffle_position().checked_sub(1)?;
            return self.shuffle_order().get(position).copied();
        }
        self.index().checked_sub(1)
    }

    /// What the player does now that the current track is over.
    pub fn at_end(&self, course: Course) -> TrackEndAction {
        if course.stops_after {
            TrackEndAction::Stop
        } else {
            track_end_action(self, course.repeat, course.is_shuffling)
        }
    }

    /// The player went on to this track by itself, which was got ready before. False when that is
    /// not what follows any more.
    pub fn went_on_to(&mut self, path: &str, repeat_all: bool, shuffling: bool) -> bool {
        let next = self.next_index(repeat_all, shuffling);
        let is_next = next.is_some_and(|next| *self.files()[next] == *path);
        is_next && self.step_next(repeat_all, shuffling)
    }

    /// Has the files of its folder play around a file that was opened alone. False when the queue
    /// holds something else by now, or there are no others.
    pub fn fill_from_folder(&mut self, path: &str, files: Vec<String>, shuffling: bool) -> bool {
        let is_it = |file: &str| same_ignoring_case(file, path);
        let [only] = self.files() else {
            return false;
        };
        if !is_it(only) || files.len() < 2 {
            return false;
        }
        let Some(index) = files.iter().position(|file| is_it(file)) else {
            return false;
        };
        self.replace(files, index);
        self.refresh_shuffle_after_change(shuffling);
        true
    }

    /// Takes out what is on a drive that is about to be ejected. `Everything` when the current
    /// track is on it: then the player has to let go of it, and the queue is as it was.
    pub fn drop_under(&mut self, root: &str) -> Removal {
        let drive = drive_name(root);
        let is_gone = |path: &str| {
            let is_disc = drive.is_some() && kinds_of(path) & is::DISC != 0;
            is_under(path, root) || (is_disc && disc_of(path).device == drive)
        };
        if self.is_empty() || !self.files().iter().any(|path| is_gone(path)) {
            return Removal::Nothing;
        }
        if self.current().is_some_and(is_gone) {
            return Removal::Everything;
        }
        let before = &self.files()[..self.index()];
        let index = before.iter().filter(|path| !is_gone(path)).count();
        let left = self.files().iter().filter(|path| !is_gone(path));
        let left = left.cloned().collect();
        self.set_files(left, index);
        Removal::Removed
    }
}

fn is_under(path: &str, root: &str) -> bool {
    let is_separator = |c: char| matches!(c, '/' | '\\');
    let root = root.trim_end_matches(is_separator);
    let split = path.get(..root.len()).zip(path.get(root.len()..));
    split.is_some_and(|(start, rest)| {
        rest.starts_with(is_separator) && same_ignoring_case(start, root)
    })
}

/// The order to try the songs of a list in until one of them plays: the one that was asked for,
/// then the others from the top.
pub fn tries(asked: usize, total: usize) -> Vec<usize> {
    let mut tried = HashSet::new();
    let first = asked.min(total.saturating_sub(1));
    let all = std::iter::once(first).chain(0..total);
    all.filter(|&at| at < total && tried.insert(at)).collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    const ON: Course = Course {
        repeat: RepeatMode::Off,
        is_shuffling: false,
        stops_after: false,
    };

    fn queue(paths: &[&str], index: usize) -> PlaybackQueue {
        let mut queue = PlaybackQueue::new(3);
        queue.replace(paths.iter().map(|&p| p.to_owned()).collect(), index);
        queue
    }

    #[test]
    fn the_neighbours_are_got_ready() {
        let stream = "https://a.com/c.mp3";
        let list = queue(&["a", "b", "c", stream], 1);
        let upcoming = list.upcoming(ON);
        let expected = (Some("c"), Some("a"), Some(stream));
        let of = |u: &Upcoming| (u.next.clone(), u.previous.clone(), u.later.clone());
        let (next, previous, later) = of(&upcoming);
        assert_eq!(
            (next.as_deref(), previous.as_deref(), later.as_deref()),
            expected
        );

        let repeats = Course {
            repeat: RepeatMode::One,
            ..ON
        };
        assert_eq!(list.upcoming(repeats).next, None);
        let stops = Course {
            stops_after: true,
            ..ON
        };
        assert_eq!(list.upcoming(stops).next, None);
        assert_eq!(list.at_end(stops), TrackEndAction::Stop);
        assert_eq!(list.at_end(ON), TrackEndAction::Advance);
        assert_eq!(upcoming.next_engine, Engine::Player);
        assert!(!upcoming.is_next_stream && !upcoming.waits_for_address);
        let song = "https://music.youtube.com/watch?v=a";
        let online = queue(&["a", song], 0).upcoming(ON);
        assert!(online.is_next_stream && online.waits_for_address);
        let service = queue(&["a", "applemusic://song/1"], 0).upcoming(ON);
        assert_eq!(service.next_engine, Engine::AppleMusic);
        assert!(!service.is_next_stream);
        // A file needs no looking up.
        assert_eq!(queue(&["a", "b", "c"], 0).upcoming(ON).later, None);
        assert_eq!(queue(&["a"], 0).upcoming(ON), Upcoming::default());
    }

    #[test]
    fn a_shuffle_has_neighbours_of_its_own() {
        let mut list = queue(&["a", "b", "c", "d"], 0);
        assert!(list.refresh_shuffle_after_change(true));
        let first = list.current().map(str::to_owned);
        let course = Course {
            is_shuffling: true,
            ..ON
        };
        let upcoming = list.upcoming(course);
        assert_eq!(upcoming.previous, None);
        let next = upcoming.next.expect("next");
        assert!(list.went_on_to(&next, false, true));
        assert_eq!(list.current(), Some(&*next));
        assert_eq!(list.upcoming(course).previous, first);
    }

    #[test]
    fn the_player_goes_on_only_to_what_follows() {
        let mut list = queue(&["a", "b", "c"], 0);
        assert!(!list.went_on_to("c", false, false));
        assert!(list.went_on_to("b", false, false));
        assert_eq!(list.index(), 1);
        assert!(!queue(&["a"], 0).went_on_to("b", false, false));
    }

    #[test]
    fn a_folder_joins_a_file_that_is_still_alone() {
        let folder = || vec!["A.mp3".to_owned(), "b.mp3".to_owned(), "c.mp3".to_owned()];
        let mut alone = queue(&["B.MP3"], 0);
        assert!(alone.fill_from_folder("b.mp3", folder(), false));
        assert_eq!((alone.len(), alone.index()), (3, 1));
        assert!(!alone.fill_from_folder("b.mp3", folder(), false));
        assert!(!queue(&["x.mp3"], 0).fill_from_folder("b.mp3", folder(), false));
        assert!(!queue(&["x.mp3"], 0).fill_from_folder("x.mp3", folder(), false));
        assert!(!queue(&["b.mp3"], 0).fill_from_folder("b.mp3", vec!["b.mp3".into()], false));
    }

    #[test]
    fn a_folder_that_joins_a_file_is_shuffled() {
        let folder = ["a", "b", "c", "d"].map(str::to_owned).to_vec();
        let mut alone = queue(&["c"], 0);
        assert_eq!(alone.next_index(false, true), None);
        assert!(alone.fill_from_folder("c", folder, true));
        assert_eq!((alone.index(), alone.shuffle_order().len()), (2, 4));
        assert_eq!(alone.shuffle_order()[0], 2);
    }

    #[test]
    fn an_ejected_disc_takes_its_tracks_along() {
        let paths = [
            "cdda://?device=E:&track=1",
            r"C:\b",
            "cdda://?device=F:&track=1",
        ];
        let mut list = queue(&paths, 1);
        assert_eq!(list.drop_under("E:"), Removal::Removed);
        assert_eq!((list.len(), list.index()), (2, 0));
        assert_eq!(list.drop_under("E:"), Removal::Nothing);
        let mut film = queue(&["dvd://?device=E:"], 0);
        assert_eq!(film.drop_under(r"e:\"), Removal::Everything);
    }

    #[test]
    fn an_ejected_drive_takes_its_songs_along() {
        let paths = [r"E:\a", r"C:\b", r"e:\c", r"C:\b", r"EF:\d"];
        let mut list = queue(&paths, 3);
        assert_eq!(list.drop_under(r"E:\"), Removal::Removed);
        let left: Vec<_> = list
            .files()
            .iter()
            .map(AsRef::as_ref)
            .collect::<Vec<&str>>();
        assert_eq!(left, [r"C:\b", r"C:\b", r"EF:\d"]);
        // The second of the two, not the first that is called the same.
        assert_eq!(list.index(), 1);
        assert_eq!(list.drop_under("E:"), Removal::Nothing);
        assert_eq!(list.drop_under("C:"), Removal::Everything);
        assert_eq!(list.len(), 3);
        assert_eq!(PlaybackQueue::new(1).drop_under("C:"), Removal::Nothing);
        assert!(is_under("/media/iPod/a", "/media/iPod/"));
        assert!(!is_under("/media/iPod2/a", "/media/iPod"));
        assert!(!is_under("é", "e:"));
    }

    #[test]
    fn songs_are_tried_until_one_plays() {
        assert_eq!(tries(2, 4), [2, 0, 1, 3]);
        assert_eq!(tries(0, 2), [0, 1]);
        assert_eq!(tries(9, 2), [1, 0]);
        assert!(tries(0, 0).is_empty());
    }
}
