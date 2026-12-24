//! Chance for sparks and presets. It only has to look right.

use std::cell::Cell;
use std::hash::{BuildHasher, RandomState};

#[derive(Debug)]
pub(super) struct Random(Cell<u64>);

impl Default for Random {
    fn default() -> Self {
        // Never 0, which would stay 0.
        Self(Cell::new(RandomState::new().hash_one(0) | 1))
    }
}

impl Random {
    /// From 0 up to 1 (xorshift64*).
    pub fn unit(&self) -> f64 {
        let mut state = self.0.get();
        state ^= state >> 12;
        state ^= state << 25;
        state ^= state >> 27;
        self.0.set(state);
        let bits = state.wrapping_mul(0x2545_F491_4F6C_DD1D) >> 11;
        bits as f64 / (1_u64 << 53) as f64
    }
}
