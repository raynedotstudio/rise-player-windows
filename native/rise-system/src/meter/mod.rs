//! How loud the speakers are at this moment, so it follows whatever is playing the song.

use std::sync::atomic::{AtomicU32, Ordering};
use std::sync::mpsc::{channel, RecvTimeoutError, Sender};
use std::sync::{Arc, Mutex, PoisonError, Weak};
use std::time::Duration;

#[cfg(windows)]
#[path = "windows.rs"]
mod sys;
#[cfg(not(windows))]
#[path = "heard.rs"]
mod sys;

const EVERY: Duration = Duration::from_millis(25);
/// The listener can switch from speakers to headphones, so the output is looked up again now and then.
const LOOKS_PER_OUTPUT: u32 = 120;

/// Looks for as long as it lives. The system can take a while to answer, so it is asked on a thread
/// of its own, and [`Meter::peak`] only gives the last answer.
#[derive(Debug)]
pub struct Meter {
    /// The bits of an `f32`.
    peak: Arc<AtomicU32>,
    /// The thread ends once this is gone. Nobody waits for that: whoever lets go is drawing.
    _until: Sender<()>,
}

impl Meter {
    /// The one there is, for all who want to know at the same time.
    pub fn shared() -> Arc<Self> {
        static SHARED: Mutex<Weak<Meter>> = Mutex::new(Weak::new());
        let mut shared = SHARED.lock().unwrap_or_else(PoisonError::into_inner);
        shared.upgrade().unwrap_or_else(|| {
            let meter = Arc::new(Self::start());
            *shared = Arc::downgrade(&meter);
            meter
        })
    }

    fn start() -> Self {
        let peak = Arc::new(AtomicU32::new(0));
        let (until, is_over) = channel::<()>();
        let newest = Arc::clone(&peak);
        let look = move || {
            let _session = sys::Session::start();
            let mut output = None;
            for look in 0_u32.. {
                // What hears the app itself follows it from one output to the next.
                let is_enough = cfg!(not(windows)) && output.is_some();
                if look % LOOKS_PER_OUTPUT == 0 && !is_enough {
                    // The old one goes first: only one can listen at a time on some systems.
                    drop(output.take());
                    output = sys::Output::default_one();
                }
                let peak = output.as_mut().and_then(sys::Output::peak);
                newest.store(peak.unwrap_or(0.0).to_bits(), Ordering::Relaxed);
                if is_over.recv_timeout(EVERY) != Err(RecvTimeoutError::Timeout) {
                    break;
                }
            }
        };
        // Without the thread it stays silent, which is no reason to fail.
        let _ = std::thread::Builder::new()
            .name("Rise meter".into())
            .stack_size(128 * 1024)
            .spawn(look);
        Self {
            peak,
            _until: until,
        }
    }

    /// 0 to 1. Without a working output it stays 0.
    pub fn peak(&self) -> f32 {
        f32::from_bits(self.peak.load(Ordering::Relaxed))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn those_who_ask_at_the_same_time_share_one() {
        let first = Meter::shared();
        let second = Meter::shared();
        assert!(Arc::ptr_eq(&first, &second));
        std::thread::sleep(EVERY * 2);
        assert!((0.0..=1.0).contains(&second.peak()));
    }
}
