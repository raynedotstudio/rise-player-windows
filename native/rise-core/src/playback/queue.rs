//! The ordered list of sources to play, the current position, and the shuffle order.
//! Holds no UI or engine state: the platform asks it what to play and tells it what happened.

use serde::Serialize;

use crate::error::{CoreError, CoreResult};

/// A play queue with a lazily built shuffle order.
///
/// When shuffling, `shuffle_order` is a permutation of track indices whose first element is the
/// track that was current when shuffle was (re)built, and `shuffle_position` walks through it.
#[derive(Debug, Clone)]
pub struct PlaybackQueue {
    files: Vec<String>,
    index: usize,
    shuffle_order: Vec<usize>,
    shuffle_position: usize,
    revision: u64,
    rng: XorShift64Star,
}

/// The observable state of a queue, as handed to a platform view model.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct QueueSnapshot {
    /// Bumped whenever `files` changes, so callers can skip re-reading an unchanged list.
    pub revision: u64,
    /// The track list; `None` when the caller already holds this revision.
    pub files: Option<Vec<String>>,
    pub index: usize,
    pub shuffle_order: Vec<usize>,
    pub shuffle_position: usize,
}

impl Default for PlaybackQueue {
    fn default() -> Self {
        Self::new(0)
    }
}

impl PlaybackQueue {
    /// Creates an empty queue. The seed makes shuffles reproducible (0 picks a fixed default).
    pub fn new(seed: u64) -> Self {
        Self {
            files: Vec::new(),
            index: 0,
            shuffle_order: Vec::new(),
            shuffle_position: 0,
            revision: 0,
            rng: XorShift64Star::new(seed),
        }
    }

    pub fn snapshot(&self, known_revision: Option<u64>) -> QueueSnapshot {
        QueueSnapshot {
            revision: self.revision,
            files: (known_revision != Some(self.revision)).then(|| self.files.clone()),
            index: self.index,
            shuffle_order: self.shuffle_order.clone(),
            shuffle_position: self.shuffle_position,
        }
    }

    pub fn files(&self) -> &[String] {
        &self.files
    }

    pub fn len(&self) -> usize {
        self.files.len()
    }

    pub fn is_empty(&self) -> bool {
        self.files.is_empty()
    }

    pub fn index(&self) -> usize {
        self.index
    }

    pub fn current(&self) -> Option<&str> {
        self.files.get(self.index).map(String::as_str)
    }

    pub fn has_multiple(&self) -> bool {
        self.files.len() > 1
    }

    pub fn shuffle_order(&self) -> &[usize] {
        &self.shuffle_order
    }

    pub fn shuffle_position(&self) -> usize {
        self.shuffle_position
    }

    /// The order tracks play in: the shuffle order while shuffling (if it still covers the
    /// whole list), otherwise list order.
    pub fn playback_order(&self, shuffling: bool) -> Vec<usize> {
        if shuffling && self.shuffle_order.len() == self.files.len() {
            self.shuffle_order.clone()
        } else {
            (0..self.files.len()).collect()
        }
    }

    pub fn set_index(&mut self, index: usize) -> CoreResult<()> {
        self.check_index(index)?;
        self.index = index;
        Ok(())
    }

    pub fn set_shuffle_position(&mut self, position: usize) -> CoreResult<()> {
        if position >= self.shuffle_order.len() {
            return Err(out_of_range(
                "shuffle position",
                position,
                self.shuffle_order.len(),
            ));
        }
        self.shuffle_position = position;
        Ok(())
    }

    /// Replaces the whole list and selects `index` (clamped). Returns `false`, changing nothing,
    /// when `paths` is empty.
    pub fn replace(&mut self, paths: Vec<String>, index: usize) -> bool {
        if paths.is_empty() {
            return false;
        }
        self.index = index.min(paths.len() - 1);
        self.files = paths;
        self.touch();
        true
    }

    /// Inserts `paths` before position `at` (`at == len` appends), keeping the current track.
    pub fn insert(&mut self, at: usize, paths: Vec<String>) -> CoreResult<()> {
        if at > self.files.len() {
            return Err(out_of_range("insert position", at, self.files.len() + 1));
        }
        if !self.files.is_empty() && at <= self.index {
            self.index += paths.len();
        }
        self.files.splice(at..at, paths);
        self.touch();
        Ok(())
    }

    pub fn append(&mut self, paths: Vec<String>) {
        self.files.extend(paths);
        self.touch();
    }

    /// Removes a track, keeping `index` on the same track or on the one that takes its place.
    /// Returns `true` when the removed track was current, so the caller must open the new current.
    pub fn remove_at(&mut self, position: usize) -> CoreResult<bool> {
        self.check_index(position)?;
        self.files.remove(position);
        self.touch();
        if position < self.index {
            self.index -= 1;
            return Ok(false);
        }
        if position == self.index {
            self.index = self.index.min(self.files.len().saturating_sub(1));
            return Ok(true);
        }
        Ok(false)
    }

    /// Swaps two tracks; `index` follows whichever of them was current.
    pub fn swap(&mut self, a: usize, b: usize) -> CoreResult<()> {
        self.check_index(a)?;
        self.check_index(b)?;
        self.files.swap(a, b);
        if self.index == a {
            self.index = b;
        } else if self.index == b {
            self.index = a;
        }
        self.touch();
        Ok(())
    }

    /// Moves a track to a new position; `index` stays on the same track.
    pub fn move_item(&mut self, from: usize, to: usize) -> CoreResult<()> {
        self.check_index(from)?;
        self.check_index(to)?;
        if from == to {
            return Ok(());
        }
        let item = self.files.remove(from);
        self.files.insert(to, item);
        if self.index == from {
            self.index = to;
        } else if from < self.index && to >= self.index {
            self.index -= 1;
        } else if from > self.index && to <= self.index {
            self.index += 1;
        }
        self.touch();
        Ok(())
    }

    /// Makes `order` (positions in the list, first to play first) the order tracks play in, and
    /// removes every track it leaves out. The current track must be in it and stays current. While
    /// shuffling only the shuffle order changes, so turning shuffle off still restores the list.
    pub fn arrange(&mut self, order: &[usize], shuffling: bool) -> CoreResult<()> {
        let mut kept = order.to_vec();
        kept.sort_unstable();
        if kept.windows(2).any(|pair| pair[0] == pair[1]) {
            return Err(CoreError::InvalidArgument(
                "a queue order names each track once".into(),
            ));
        }
        if let Some(&last) = kept.last() {
            self.check_index(last)?;
        }
        let position = order.iter().position(|&i| i == self.index).ok_or_else(|| {
            CoreError::InvalidArgument("a queue order keeps the current track".into())
        })?;

        let list = if shuffling { &kept } else { order };
        // Whole paths move across; nothing is copied.
        let mut old: Vec<Option<String>> = std::mem::take(&mut self.files)
            .into_iter()
            .map(Some)
            .collect();
        self.files = list.iter().filter_map(|&i| old[i].take()).collect();
        self.reset_shuffle();
        if shuffling {
            // Kept positions are sorted, so where one is found is its new position.
            self.shuffle_order = order
                .iter()
                .filter_map(|i| kept.binary_search(i).ok())
                .collect();
            self.shuffle_position = position;
            self.index = self.shuffle_order[position];
        } else {
            self.index = position;
        }
        self.touch();
        Ok(())
    }

    pub fn clear(&mut self) {
        self.files.clear();
        self.index = 0;
        self.reset_shuffle();
        self.touch();
    }

    pub fn reset_shuffle(&mut self) {
        self.shuffle_order.clear();
        self.shuffle_position = 0;
    }

    pub fn can_step_previous(&self, repeat_all: bool, shuffling: bool) -> bool {
        self.has_multiple()
            && (repeat_all
                || if shuffling {
                    self.shuffle_position > 0
                } else {
                    self.index > 0
                })
    }

    pub fn can_step_next(&self, repeat_all: bool, shuffling: bool) -> bool {
        self.has_multiple()
            && (repeat_all
                || if shuffling {
                    self.shuffle_position + 1 < self.shuffle_order.len()
                } else {
                    self.index + 1 < self.files.len()
                })
    }

    /// Moves to the previous track, wrapping to the end. Returns `false` when there is none.
    pub fn step_previous(&mut self, repeat_all: bool, shuffling: bool) -> bool {
        if !self.can_step_previous(repeat_all, shuffling) {
            return false;
        }
        if shuffling && !self.shuffle_order.is_empty() {
            self.shuffle_position = self
                .shuffle_position
                .checked_sub(1)
                .unwrap_or(self.shuffle_order.len() - 1);
            self.index = self.shuffle_order[self.shuffle_position];
        } else {
            self.index = self.index.checked_sub(1).unwrap_or(self.files.len() - 1);
        }
        true
    }

    /// Moves to the next track. At the end of a shuffle with repeat-all, reshuffles from a random
    /// track. Returns `false` when playback should stop.
    pub fn step_next(&mut self, repeat_all: bool, shuffling: bool) -> bool {
        if !self.can_step_next(repeat_all, shuffling) {
            return false;
        }
        if shuffling {
            if self.shuffle_position + 1 < self.shuffle_order.len() {
                self.shuffle_position += 1;
                self.index = self.shuffle_order[self.shuffle_position];
            } else {
                let start = self.rng.below(self.files.len());
                self.rebuild_shuffle(start);
                self.index = self.shuffle_order[0];
            }
        } else {
            self.index = (self.index + 1) % self.files.len();
        }
        true
    }

    /// The index [`Self::step_next`] would move to without changing anything, or `None` when
    /// playback would stop (or reshuffle, whose outcome is not known in advance).
    pub fn next_index(&self, repeat_all: bool, shuffling: bool) -> Option<usize> {
        if shuffling && self.has_multiple() {
            return self.shuffle_order.get(self.shuffle_position + 1).copied();
        }
        if self.index + 1 < self.files.len() {
            Some(self.index + 1)
        } else if repeat_all && !self.files.is_empty() {
            Some(0)
        } else {
            None
        }
    }

    /// Rebuilds the shuffle around the current track after the list changes. Returns whether
    /// shuffling can continue: `false` when a single track leaves nothing to shuffle.
    pub fn refresh_shuffle_after_change(&mut self, shuffling: bool) -> bool {
        if !self.has_multiple() {
            self.reset_shuffle();
            return false;
        }
        if shuffling {
            self.rebuild_shuffle(self.index);
        }
        shuffling
    }

    /// Shuffles every track with `first` (clamped) placed first, so it plays first.
    pub fn rebuild_shuffle(&mut self, first: usize) {
        self.reset_shuffle();
        if self.files.is_empty() {
            return;
        }
        let first = first.min(self.files.len() - 1);
        let mut rest: Vec<usize> = (0..self.files.len()).filter(|&i| i != first).collect();
        // Fisher-Yates.
        for i in (1..rest.len()).rev() {
            rest.swap(i, self.rng.below(i + 1));
        }
        self.shuffle_order.push(first);
        self.shuffle_order.extend(rest);
    }

    fn touch(&mut self) {
        self.revision = self.revision.wrapping_add(1);
    }

    fn check_index(&self, index: usize) -> CoreResult<()> {
        if index < self.files.len() {
            Ok(())
        } else {
            Err(out_of_range("queue position", index, self.files.len()))
        }
    }
}

fn out_of_range(what: &str, value: usize, len: usize) -> CoreError {
    CoreError::InvalidArgument(format!("{what} {value} is out of range (0..{len})"))
}

/// Small, fast, seedable PRNG (xorshift64*). Shuffle quality does not need a CSPRNG.
#[derive(Debug, Clone)]
struct XorShift64Star(u64);

impl XorShift64Star {
    const DEFAULT_SEED: u64 = 0x9E37_79B9_7F4A_7C15;

    fn new(seed: u64) -> Self {
        Self(if seed == 0 { Self::DEFAULT_SEED } else { seed })
    }

    /// A value in `0..upper` (`0` when `upper <= 1`).
    fn below(&mut self, upper: usize) -> usize {
        if upper <= 1 {
            return 0;
        }
        let mut x = self.0;
        x ^= x >> 12;
        x ^= x << 25;
        x ^= x >> 27;
        self.0 = x;
        // Widening multiply maps the full 64-bit range onto 0..upper without modulo bias.
        ((u128::from(x.wrapping_mul(0x2545_F491_4F6C_DD1D)) * upper as u128) >> 64) as usize
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn queue_of(n: usize, index: usize) -> PlaybackQueue {
        let mut queue = PlaybackQueue::new(42);
        assert!(queue.replace((0..n).map(|i| format!("{i}.mp3")).collect(), index));
        queue
    }

    #[test]
    fn replace_rejects_empty_and_clamps_index() {
        let mut queue = PlaybackQueue::new(1);
        assert!(!queue.replace(Vec::new(), 0));
        assert!(queue.replace(vec!["a".into(), "b".into()], 9));
        assert_eq!(queue.index(), 1);
    }

    #[test]
    fn linear_stepping_respects_repeat_all() {
        let mut queue = queue_of(3, 1);
        assert!(queue.step_next(false, false));
        assert_eq!(queue.index(), 2);
        assert!(!queue.step_next(false, false));
        assert_eq!(queue.next_index(false, false), None);
        assert_eq!(queue.next_index(true, false), Some(0));
        assert!(queue.step_next(true, false));
        assert_eq!(queue.index(), 0);
        assert!(!queue.step_previous(false, false));
        assert!(queue.step_previous(true, false));
        assert_eq!(queue.index(), 2);
    }

    #[test]
    fn edits_keep_the_current_track() {
        let mut queue = queue_of(5, 2);
        queue.insert(0, vec!["new".into()]).expect("insert");
        assert_eq!(queue.current(), Some("2.mp3"));
        queue.move_item(3, 0).expect("move current to front");
        assert_eq!(queue.current(), Some("2.mp3"));
        assert_eq!(queue.index(), 0);
        queue.swap(0, 4).expect("swap");
        assert_eq!(queue.current(), Some("2.mp3"));
        assert!(!queue.remove_at(0).expect("remove before"));
        assert_eq!(queue.current(), Some("2.mp3"));
        assert!(queue.remove_at(queue.index()).expect("remove current"));
        assert!(queue.remove_at(99).is_err());
        assert!(queue.insert(99, Vec::new()).is_err());
    }

    #[test]
    fn arranging_a_list_reorders_and_drops_tracks() {
        let mut queue = queue_of(5, 2);
        queue.arrange(&[4, 2, 0], false).expect("arrange");
        assert_eq!(queue.files(), ["4.mp3", "2.mp3", "0.mp3"]);
        assert_eq!(queue.index(), 1);
        assert_eq!(queue.next_index(false, false), Some(2));

        assert!(queue.arrange(&[0, 2], false).is_err(), "drops the current");
        assert!(queue.arrange(&[1, 1], false).is_err(), "names one twice");
        assert!(queue.arrange(&[1, 9], false).is_err(), "out of range");
        assert_eq!(queue.len(), 3, "a refused order changes nothing");
    }

    #[test]
    fn arranging_a_shuffle_leaves_the_list_in_its_order() {
        let mut queue = queue_of(5, 2);
        queue.arrange(&[4, 2, 0, 3], true).expect("arrange");
        assert_eq!(queue.files(), ["0.mp3", "2.mp3", "3.mp3", "4.mp3"]);
        assert_eq!(queue.current(), Some("2.mp3"));
        assert_eq!(queue.playback_order(true), [3, 1, 0, 2]);
        assert!(queue.step_next(false, true));
        assert_eq!(queue.current(), Some("0.mp3"));
        assert!(queue.step_next(false, true));
        assert_eq!(queue.current(), Some("3.mp3"));
        assert!(!queue.step_next(false, true));
    }

    #[test]
    fn removing_the_last_current_track_moves_to_the_new_end() {
        let mut queue = queue_of(3, 2);
        assert!(queue.remove_at(2).expect("remove"));
        assert_eq!(queue.index(), 1);
    }

    #[test]
    fn shuffle_starts_with_current_and_is_a_permutation() {
        let mut queue = queue_of(50, 7);
        queue.rebuild_shuffle(7);
        let order = queue.shuffle_order().to_vec();
        assert_eq!(order[0], 7);
        let mut sorted = order.clone();
        sorted.sort_unstable();
        assert_eq!(sorted, (0..50).collect::<Vec<_>>());
        assert_ne!(
            order,
            (0..50).collect::<Vec<_>>(),
            "50 tracks should not shuffle to identity"
        );
        assert_eq!(queue.playback_order(true), order);
        queue.append(vec!["extra".into()]);
        assert_eq!(
            queue.playback_order(true),
            (0..51).collect::<Vec<_>>(),
            "stale shuffle falls back"
        );
    }

    #[test]
    fn shuffle_walks_the_order_and_reshuffles_on_repeat_all() {
        let mut queue = queue_of(4, 0);
        assert!(queue.refresh_shuffle_after_change(true));
        let order = queue.shuffle_order().to_vec();
        for expected in &order[1..] {
            assert_eq!(queue.next_index(false, true), Some(*expected));
            assert!(queue.step_next(false, true));
            assert_eq!(queue.index(), *expected);
        }
        assert!(!queue.step_next(false, true));
        assert!(queue.step_next(true, true), "repeat-all reshuffles");
        assert_eq!(queue.shuffle_position(), 0);
        assert_eq!(queue.shuffle_order().len(), 4);
    }

    #[test]
    fn single_track_cannot_shuffle() {
        let mut queue = queue_of(1, 0);
        assert!(!queue.refresh_shuffle_after_change(true));
        assert!(queue.shuffle_order().is_empty());
    }

    #[test]
    fn snapshot_omits_files_the_caller_already_has() {
        let mut queue = queue_of(2, 0);
        let first = queue.snapshot(None);
        assert!(first.files.is_some());
        assert!(queue.snapshot(Some(first.revision)).files.is_none());
        queue.set_index(1).expect("index");
        assert!(
            queue.snapshot(Some(first.revision)).files.is_none(),
            "index changes keep the revision"
        );
        queue.append(vec!["c".into()]);
        assert_eq!(
            queue.snapshot(Some(first.revision)).files.map(|f| f.len()),
            Some(3)
        );
    }

    #[test]
    fn rng_stays_in_range() {
        let mut rng = XorShift64Star::new(0);
        assert!((0..10_000).all(|_| rng.below(7) < 7));
        assert_eq!(rng.below(1), 0);
    }
}
