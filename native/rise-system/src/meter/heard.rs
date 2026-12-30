//! Without a meter of the system's own, it is worked out from the sound itself.

use crate::hearing::{Hearing, REMEMBERED, SAMPLE_RATE};

/// What was heard since the last look, at the pace the meter is read.
const NEWEST: usize = (SAMPLE_RATE / 40) as usize;

pub struct Session;

impl Session {
    pub fn start() -> Self {
        Self
    }
}

pub struct Output {
    hearing: Hearing,
    samples: Box<[[f32; REMEMBERED]; 2]>,
    count: u64,
}

impl Output {
    pub fn default_one() -> Option<Self> {
        Some(Self {
            hearing: Hearing::of_this_app()?,
            samples: Box::new([[0.0; REMEMBERED]; 2]),
            count: 0,
        })
    }

    pub fn peak(&mut self) -> Option<f32> {
        let count = self.hearing.newest(&mut self.samples);
        // The same samples as before mean that nothing plays.
        let is_new = std::mem::replace(&mut self.count, count) != count;
        is_new.then(|| {
            let newest = self
                .samples
                .iter()
                .flat_map(|side| &side[REMEMBERED - NEWEST..]);
            newest.fold(0.0_f32, |peak, sample| peak.max(sample.abs()))
        })
    }
}
