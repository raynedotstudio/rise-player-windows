//! Hears what the app plays, for the visualiser. This is the sound as it leaves the app and the
//! players it runs, whichever of them plays, and nothing of what other apps play. It is not kept.

use std::sync::{Arc, Mutex, PoisonError};

#[cfg(target_os = "linux")]
#[path = "linux.rs"]
mod sys;
#[cfg(windows)]
#[path = "windows.rs"]
mod sys;

pub const SAMPLE_RATE: u32 = 44_100;
/// How many samples of each channel are remembered: enough to find low notes in.
pub const REMEMBERED: usize = 2048;

/// The last samples of both channels, the oldest at `next`.
#[derive(Debug)]
struct Heard {
    samples: [[f32; REMEMBERED]; 2],
    next: usize,
    /// How many have ever come.
    count: u64,
}

impl Heard {
    #[cfg_attr(target_os = "macos", allow(dead_code))]
    /// `samples` are one of the left and one of the right in turn.
    fn add(&mut self, mut samples: impl Iterator<Item = i16>) {
        while let (Some(left), Some(right)) = (samples.next(), samples.next()) {
            for (kept, new) in self.samples.iter_mut().zip([left, right]) {
                kept[self.next] = f32::from(new) / 32_768.0;
            }
            self.next = (self.next + 1) % REMEMBERED;
            self.count += 1;
        }
    }
}

type Memory = Arc<Mutex<Heard>>;

/// Listens for as long as it lives.
#[derive(Debug)]
pub struct Hearing {
    heard: Memory,
    #[cfg(not(target_os = "macos"))]
    _listening: sys::Listening,
}

impl Hearing {
    /// Listens to this process and those it started. None where the system cannot do that.
    pub fn of_this_app() -> Option<Self> {
        Self::of_process(std::process::id())
    }

    pub fn of_process(process: u32) -> Option<Self> {
        let heard = Arc::new(Mutex::new(Heard {
            samples: [[0.0; REMEMBERED]; 2],
            next: 0,
            count: 0,
        }));
        #[cfg(not(target_os = "macos"))]
        return Some(Self {
            _listening: sys::Listening::start(process, Arc::clone(&heard))?,
            heard,
        });
        #[cfg(target_os = "macos")]
        {
            let _ = (process, heard);
            None
        }
    }

    /// Copies the newest samples, the oldest first. Gives how many have ever come, which stays the
    /// same while nothing plays.
    pub fn newest(&self, into: &mut [[f32; REMEMBERED]; 2]) -> u64 {
        let heard = self.heard.lock().unwrap_or_else(PoisonError::into_inner);
        for (into, samples) in into.iter_mut().zip(&heard.samples) {
            let (newer, older) = samples.split_at(heard.next);
            into[..older.len()].copy_from_slice(older);
            into[older.len()..].copy_from_slice(newer);
        }
        heard.count
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_newest_samples_come_last() {
        let mut heard = Heard {
            samples: [[0.0; REMEMBERED]; 2],
            next: 0,
            count: 0,
        };
        heard.add((0..REMEMBERED as i16 + 3).flat_map(|n| [n, 0]));
        let oldest = heard.samples[0][heard.next] * 32_768.0;
        assert_eq!((oldest, heard.count), (3.0, REMEMBERED as u64 + 3));
    }
}
