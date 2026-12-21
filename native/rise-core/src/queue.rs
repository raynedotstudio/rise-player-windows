/// Cross-platform playback queue with deterministic Fisher-Yates shuffle state.
pub struct PlaybackQueue {
    files: Vec<String>,
    index: usize,
    shuffle_order: Vec<usize>,
    shuffle_position: usize,
    rng_state: u64,
}

impl Default for PlaybackQueue {
    fn default() -> Self {
        Self::new(0x9E37_79B9_7F4A_7C15)
    }
}

impl PlaybackQueue {
    pub fn new(seed: u64) -> Self {
        Self {
            files: Vec::new(),
            index: 0,
            shuffle_order: Vec::new(),
            shuffle_position: 0,
            rng_state: if seed == 0 { 0x9E37_79B9_7F4A_7C15 } else { seed },
        }
    }

    pub fn files(&self) -> &[String] {
        &self.files
    }

    pub fn count(&self) -> usize {
        self.files.len()
    }

    pub fn index(&self) -> usize {
        self.index
    }

    pub fn set_index(&mut self, index: usize) {
        if self.files.is_empty() {
            self.index = 0;
        } else {
            self.index = index.min(self.files.len() - 1);
        }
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

    pub fn replace(&mut self, paths: Vec<String>, index: usize) -> bool {
        if paths.is_empty() {
            return false;
        }
        let max_idx = paths.len() - 1;
        self.files = paths;
        self.index = index.min(max_idx);
        true
    }

    pub fn insert(&mut self, at: usize, paths: Vec<String>) {
        let pos = at.min(self.files.len());
        self.files.splice(pos..pos, paths);
    }

    pub fn append(&mut self, paths: Vec<String>) {
        self.files.extend(paths);
    }

    /// Removes a track and keeps `index` on the same track (or the replacement).
    /// Returns `true` when the removed track was the current one.
    pub fn remove_at(&mut self, position: usize) -> bool {
        if position >= self.files.len() {
            return false;
        }
        self.files.remove(position);
        if position < self.index {
            self.index -= 1;
            return false;
        }
        if position == self.index {
            if self.index >= self.files.len() {
                self.index = self.files.len().saturating_sub(1);
            }
            return true;
        }
        false
    }

    pub fn swap(&mut self, a: usize, b: usize) {
        if a >= self.files.len() || b >= self.files.len() || a == b {
            return;
        }
        self.files.swap(a, b);
        if self.index == a {
            self.index = b;
        } else if self.index == b {
            self.index = a;
        }
    }

    pub fn move_item(&mut self, from: usize, to: usize) {
        if from == to || from >= self.files.len() || to >= self.files.len() {
            return;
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
    }

    pub fn clear(&mut self) {
        self.files.clear();
        self.index = 0;
        self.reset_shuffle();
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

    pub fn step_previous(&mut self, repeat_all: bool, shuffling: bool) -> bool {
        if !self.can_step_previous(repeat_all, shuffling) {
            return false;
        }
        if shuffling && self.has_multiple() && !self.shuffle_order.is_empty() {
            self.shuffle_position = if self.shuffle_position > 0 {
                self.shuffle_position - 1
            } else {
                self.shuffle_order.len() - 1
            };
            self.index = self.shuffle_order[self.shuffle_position];
        } else {
            self.index = if self.index > 0 {
                self.index - 1
            } else {
                self.files.len() - 1
            };
        }
        true
    }

    pub fn step_next(&mut self, repeat_all: bool, shuffling: bool) -> bool {
        if !self.can_step_next(repeat_all, shuffling) {
            return false;
        }
        if shuffling && self.has_multiple() {
            if self.shuffle_position + 1 < self.shuffle_order.len() {
                self.shuffle_position += 1;
                self.index = self.shuffle_order[self.shuffle_position];
            } else {
                let next_start = self.next_random(self.files.len());
                self.rebuild_shuffle(next_start);
                self.index = self.shuffle_order[0];
            }
        } else {
            self.index = if self.index + 1 < self.files.len() {
                self.index + 1
            } else {
                0
            };
        }
        true
    }

    pub fn next_index(&self, repeat_all: bool, shuffling: bool) -> isize {
        if shuffling && self.has_multiple() {
            return if self.shuffle_position + 1 < self.shuffle_order.len() {
                self.shuffle_order[self.shuffle_position + 1] as isize
            } else {
                -1
            };
        }
        if self.index + 1 < self.files.len() {
            return (self.index + 1) as isize;
        }
        if repeat_all && !self.files.is_empty() {
            0
        } else {
            -1
        }
    }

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

    pub fn rebuild_shuffle(&mut self, current: usize) {
        self.shuffle_order.clear();
        if self.files.is_empty() {
            return;
        }
        let clamped = current.min(self.files.len() - 1);
        self.shuffle_order.push(clamped);
        let mut remaining: Vec<usize> = (0..self.files.len()).filter(|&i| i != clamped).collect();
        for i in (1..remaining.len()).rev() {
            let j = self.next_random(i + 1);
            remaining.swap(i, j);
        }
        self.shuffle_order.extend(remaining);
        self.shuffle_position = 0;
    }

    fn next_random(&mut self, upper_bound: usize) -> usize {
        if upper_bound <= 1 {
            return 0;
        }
        // xorshift64*
        let mut x = self.rng_state;
        x ^= x >> 12;
        x ^= x << 25;
        x ^= x >> 27;
        self.rng_state = x;
        ((x.wrapping_mul(0x2545_F491_4F6C_DD1D)) as usize) % upper_bound
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn replace_step_and_remove_maintain_index() {
        let mut q = PlaybackQueue::new(42);
        assert!(q.replace(
            vec!["a.mp3".into(), "b.mp3".into(), "c.mp3".into()],
            1
        ));
        assert_eq!(q.current(), Some("b.mp3"));
        assert!(q.step_next(false, false));
        assert_eq!(q.index(), 2);
        assert!(!q.step_next(false, false));
        assert!(q.step_next(true, false));
        assert_eq!(q.index(), 0);

        // Removing after current keeps index unchanged.
        assert!(!q.remove_at(2));
        assert_eq!(q.index(), 0);
        // Removing current returns true.
        assert!(q.remove_at(0));
        assert_eq!(q.current(), Some("b.mp3"));
    }

    #[test]
    fn shuffle_starts_at_current_and_visits_all_tracks() {
        let mut q = PlaybackQueue::new(12345);
        q.replace(
            vec!["0".into(), "1".into(), "2".into(), "3".into()],
            2,
        );
        q.rebuild_shuffle(2);
        assert_eq!(q.shuffle_order()[0], 2);
        assert_eq!(q.shuffle_order().len(), 4);
        let mut sorted = q.shuffle_order().to_vec();
        sorted.sort_unstable();
        assert_eq!(sorted, vec![0, 1, 2, 3]);
    }
}
