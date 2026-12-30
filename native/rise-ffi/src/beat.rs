//! The beat of what the speakers play, and whether the computer is online: what a page asks many
//! times a second.

use std::sync::{Arc, Mutex};

use rise_core::playback::pulse::Pulse;
use rise_system::meter::Meter;
use rise_system::network;

use crate::abi::{guard, handle_arg, lock, write_out, RiseStatus};

/// Follows the beat for one that draws with it. Opaque to callers.
#[derive(Debug, Default)]
pub struct RiseBeat(Mutex<Beat>);

#[derive(Debug, Default)]
struct Beat {
    pulse: Pulse,
    /// None while it does not listen.
    meter: Option<Arc<Meter>>,
}

/// Makes one, to be released with `rise_beat_close`. It does not listen yet.
///
/// # Safety
/// `out` must be writable.
#[no_mangle]
pub unsafe extern "C" fn rise_beat_open(out: *mut *mut RiseBeat) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        unsafe { write_out(out, Box::into_raw(Box::default()), "out") }
    })
}

/// Releases one. Null is ignored.
///
/// # Safety
/// `beat` must be null or a handle from `rise_beat_open` that no other call is using and that is not
/// used again.
#[no_mangle]
pub unsafe extern "C" fn rise_beat_close(beat: *mut RiseBeat) {
    if !beat.is_null() {
        // SAFETY: the caller hands back ownership of a pointer from Box::into_raw.
        drop(unsafe { Box::from_raw(beat) });
    }
}

/// Starts or stops listening to the speakers, which takes a little of the processor. Without that the
/// beat falls away.
///
/// # Safety
/// `beat` must be a live handle.
#[no_mangle]
pub unsafe extern "C" fn rise_beat_listen(beat: *const RiseBeat, is_on: bool) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let beat = unsafe { handle_arg(beat, "beat")? };
        let mut beat = lock(&beat.0);
        if is_on != beat.meter.is_some() {
            beat.meter = is_on.then(Meter::shared);
        }
        Ok(())
    })
}

/// How strong the beat is `elapsed_ms` after it was last asked, from 0 to 1. Never waits for the system.
///
/// # Safety
/// `beat` must be null or a live handle.
#[no_mangle]
pub unsafe extern "C" fn rise_beat_next(beat: *const RiseBeat, elapsed_ms: f64) -> f64 {
    // SAFETY: caller contract.
    unsafe { beat.as_ref() }.map_or(0.0, |beat| {
        let mut beat = lock(&beat.0);
        let peak = beat.meter.as_ref().map_or(0.0, |meter| meter.peak());
        beat.pulse.next(f64::from(peak), elapsed_ms)
    })
}

/// Whether the computer has internet access. Never waits: until the system has said so, it is taken to.
#[no_mangle]
pub extern "C" fn rise_is_online() -> bool {
    network::is_online()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_beat_that_does_not_listen_is_still() {
        let mut beat = std::ptr::null_mut();
        // SAFETY: the handle is used as documented.
        unsafe {
            assert_eq!(rise_beat_open(&mut beat), RiseStatus::Ok);
            assert_eq!(rise_beat_next(beat, 33.0), 0.0);
            assert_eq!(rise_beat_listen(beat, true), RiseStatus::Ok);
            assert!((0.0..=1.0).contains(&rise_beat_next(beat, 33.0)));
            assert_eq!(rise_beat_listen(beat, false), RiseStatus::Ok);
            rise_beat_close(beat);
            assert_eq!(rise_beat_next(std::ptr::null(), 33.0), 0.0);
        }
    }
}
