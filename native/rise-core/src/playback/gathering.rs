//! Playing an album or playlist from a link. Its songs have to be looked up one at a time, so the
//! first starts at once and the others join the queue as they are found, each in its place.

use std::collections::{BTreeMap, VecDeque};
use std::sync::Arc;

use super::PlaybackQueue;
use crate::text::{case_key, same_ignoring_case};

/// How many songs are looked up at a time, so that the ones that play next are not kept waiting.
pub const AT_ONCE: usize = 3;

/// The list being filled.
#[derive(Debug, Clone, Default)]
pub(super) struct Gathering {
    /// The songs found so far, by their place in the list.
    found: BTreeMap<usize, Arc<str>>,
    /// The queue as the last of them left it.
    left: Vec<Arc<str>>,
    /// The places not looked up yet, in the order to do so.
    waiting: VecDeque<usize>,
}

/// What a song that was found did to the queue.
#[repr(i32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Gathered {
    /// The queue holds something else by now, so no more of the list belongs in it.
    Over = 0,
    /// The song could not be found, and is left out.
    Nothing = 1,
    /// It joined at the end.
    Appended = 2,
    /// It joined among the others. A shuffle has to be made again.
    Inserted = 3,
}

impl PlaybackQueue {
    /// Starts a queue with the first song of a list of `total`, which is at `place` in it. The
    /// others are looked up as [`PlaybackQueue::next_to_gather`] says.
    pub fn begin_gathering(&mut self, path: &str, place: usize, total: usize) {
        let path: Arc<str> = path.into();
        self.replaced.clear();
        self.set_files(vec![path.clone()], 0);
        self.gathering = Some(Gathering {
            found: BTreeMap::from([(place, path.clone())]),
            left: vec![path],
            waiting: (place + 1..total).chain(0..place.min(total)).collect(),
        });
    }

    /// The places of the songs to look up now, none when that is done. What follows the first song
    /// comes first, so that there soon is a next one.
    pub fn next_to_gather(&mut self) -> Vec<usize> {
        let Some(gathering) = &mut self.gathering else {
            return Vec::new();
        };
        let waiting = &mut gathering.waiting;
        waiting.drain(..waiting.len().min(AT_ONCE)).collect()
    }

    /// Adds the song at `place` in the list, or passes over it when it was not found. The current
    /// track stays current.
    pub fn gather(&mut self, place: usize, path: Option<&str>, shuffling: bool) -> Gathered {
        let Some(mut gathering) = self.gathering.take() else {
            return Gathered::Over;
        };
        let is_same = |(a, b): (&Arc<str>, &Arc<str>)| same_ignoring_case(a, b);
        if self.files().len() != gathering.left.len()
            || !self.files().iter().zip(&gathering.left).all(is_same)
        {
            return Gathered::Over;
        }
        let Some(path) = path else {
            self.gathering = Some(gathering);
            return Gathered::Nothing;
        };

        let path = match self.replaced.get(&case_key(path)) {
            Some(copy) => copy.clone(),
            None => path.into(),
        };
        let is_last = gathering
            .found
            .last_key_value()
            .map_or(true, |(&last, _)| place > last);
        // The queue is what was found so far, in order, so the current track has a place there.
        let current = gathering.found.keys().nth(self.index()).copied();
        gathering.found.insert(place, path);
        let files: Vec<Arc<str>> = gathering.found.values().cloned().collect();
        let index = current.map_or(0, |current| gathering.found.range(..current).count());
        gathering.left.clone_from(&files);
        self.set_files(files, index);
        self.gathering = Some(gathering);
        if is_last && !shuffling {
            Gathered::Appended
        } else {
            Gathered::Inserted
        }
    }

    /// Puts a copy of a song from another source wherever the song is, now and as more of its list
    /// is found.
    pub fn replace_song(&mut self, path: &str, copy: &str) {
        let copy: Arc<str> = copy.into();
        self.replaced.insert(case_key(path), copy.clone());
        let swap = |list: &mut dyn Iterator<Item = &mut Arc<str>>| {
            for song in list.filter(|song| same_ignoring_case(song, path)) {
                *song = copy.clone();
            }
        };
        let mut files = self.files().to_vec();
        swap(&mut files.iter_mut());
        if let Some(gathering) = &mut self.gathering {
            swap(&mut gathering.found.values_mut());
            swap(&mut gathering.left.iter_mut());
        }
        if !files.is_empty() {
            self.set_files(files, self.index());
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn files(queue: &PlaybackQueue) -> Vec<&str> {
        queue.files().iter().map(AsRef::as_ref).collect()
    }

    #[test]
    fn songs_join_in_their_places() {
        let mut queue = PlaybackQueue::new(1);
        queue.begin_gathering("c", 2, 5);
        assert_eq!(queue.next_to_gather(), [3, 4, 0]);
        assert_eq!(queue.next_to_gather(), [1]);
        assert!(queue.next_to_gather().is_empty());
        assert_eq!(queue.gather(3, Some("d"), false), Gathered::Appended);
        assert_eq!(queue.gather(4, None, false), Gathered::Nothing);
        assert!(queue.step_next(false, false));
        assert_eq!(queue.gather(0, Some("a"), false), Gathered::Inserted);
        assert_eq!(queue.current(), Some("d"));
        assert_eq!(queue.gather(1, Some("a"), false), Gathered::Inserted);
        assert_eq!(files(&queue), ["a", "a", "c", "d"]);
        assert_eq!(queue.current(), Some("d"));
    }

    #[test]
    fn a_queue_changed_meanwhile_is_left_alone() {
        let mut queue = PlaybackQueue::new(1);
        queue.begin_gathering("a", 0, 3);
        queue.append(vec!["mine".into()]);
        assert_eq!(queue.gather(1, Some("b"), false), Gathered::Over);
        assert_eq!(queue.gather(2, Some("c"), false), Gathered::Over);
        assert_eq!(files(&queue), ["a", "mine"]);
        assert!(queue.next_to_gather().is_empty());
    }

    #[test]
    fn a_shuffle_has_to_be_made_again() {
        let mut queue = PlaybackQueue::new(1);
        queue.begin_gathering("a", 0, 2);
        assert_eq!(queue.gather(1, Some("b"), true), Gathered::Inserted);
    }

    #[test]
    fn a_copy_from_elsewhere_takes_a_songs_place() {
        let mut queue = PlaybackQueue::new(1);
        queue.begin_gathering("a", 0, 3);
        queue.replace_song("A", "other");
        assert_eq!(queue.gather(1, Some("b"), false), Gathered::Appended);
        assert_eq!(queue.gather(2, Some("a"), false), Gathered::Appended);
        assert_eq!(files(&queue), ["other", "b", "other"]);
        queue.begin_gathering("a", 0, 1);
        assert_eq!(files(&queue), ["a"]);
    }
}
