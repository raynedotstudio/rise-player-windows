//! Which line of the lyrics is sung now: what a lyrics panel asks for every frame it draws.

use std::sync::Mutex;
use std::time::Instant;

use rise_core::lyrics::clock::Clock;

use crate::abi::{guard, handle_arg, lock, write_out, FfiError, RiseStatus};

/// Follows a song. Opaque to callers, and may be used from any thread.
#[derive(Debug)]
pub struct RiseLyricsClock {
    clock: Mutex<Clock>,
    started: Instant,
}

impl RiseLyricsClock {
    fn now(&self) -> f64 {
        self.started.elapsed().as_secs_f64() * 1_000.0
    }
}

/// Where the lyrics are.
#[repr(C)]
#[derive(Debug, Clone, Copy, Default)]
pub struct RiseLyricsNow {
    pub position_ms: f64,
    /// The line that is sung, or -1 before the first.
    pub line: i32,
    pub is_playing: bool,
}

/// Makes one, to be released with `rise_lyrics_clock_close`.
///
/// # Safety
/// `out` must be writable.
#[no_mangle]
pub unsafe extern "C" fn rise_lyrics_clock_open(out: *mut *mut RiseLyricsClock) -> RiseStatus {
    guard(|| {
        let clock = RiseLyricsClock {
            clock: Mutex::default(),
            started: Instant::now(),
        };
        // SAFETY: caller contract.
        unsafe { write_out(out, Box::into_raw(Box::new(clock)), "out") }
    })
}

/// Releases one. Null is ignored.
///
/// # Safety
/// `clock` must be null or a handle from `rise_lyrics_clock_open` that no other call is using and that
/// is not used again.
#[no_mangle]
pub unsafe extern "C" fn rise_lyrics_clock_close(clock: *mut RiseLyricsClock) {
    if !clock.is_null() {
        // SAFETY: the caller hands back ownership of a pointer from Box::into_raw.
        drop(unsafe { Box::from_raw(clock) });
    }
}

/// Takes a position the player reports, which it need only do now and then.
///
/// # Safety
/// `clock` must be a live handle.
#[no_mangle]
pub unsafe extern "C" fn rise_lyrics_clock_sample(
    clock: *const RiseLyricsClock,
    position_ms: f64,
    is_playing: bool,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let clock = unsafe { handle_arg(clock, "clock") }?;
        lock(&clock.clock).sample(position_ms, is_playing, clock.now());
        Ok(())
    })
}

/// Goes to a position the player is asked to seek to, before it reports being there. A negative one is
/// the start of the next song.
///
/// # Safety
/// `clock` must be a live handle.
#[no_mangle]
pub unsafe extern "C" fn rise_lyrics_clock_jump(
    clock: *const RiseLyricsClock,
    position_ms: f64,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let clock = unsafe { handle_arg(clock, "clock") }?;
        let now = clock.now();
        let mut song = lock(&clock.clock);
        if position_ms < 0.0 {
            song.reset(now);
        } else {
            song.jump(position_ms, now);
        }
        Ok(())
    })
}

/// Sets when each line starts, in milliseconds and in order; none for lyrics without times.
///
/// # Safety
/// `clock` must be a live handle, and `starts` readable for `count` numbers (null is allowed when that
/// is 0).
#[no_mangle]
pub unsafe extern "C" fn rise_lyrics_clock_lines(
    clock: *const RiseLyricsClock,
    starts: *const i64,
    count: usize,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let clock = unsafe { handle_arg(clock, "clock") }?;
        let starts = if count == 0 {
            Vec::new()
        } else if starts.is_null() {
            return Err(FfiError::invalid("`starts` is null"));
        } else {
            // SAFETY: caller contract, and it is not null.
            unsafe { std::slice::from_raw_parts(starts, count) }.to_vec()
        };
        lock(&clock.clock).set_lines(starts);
        Ok(())
    })
}

/// Where the lyrics are now, `offset_ms` later than the song.
///
/// # Safety
/// `clock` must be null or a live handle.
#[no_mangle]
pub unsafe extern "C" fn rise_lyrics_clock_now(
    clock: *const RiseLyricsClock,
    offset_ms: f64,
) -> RiseLyricsNow {
    // SAFETY: caller contract.
    let Some(clock) = (unsafe { clock.as_ref() }) else {
        return RiseLyricsNow {
            line: -1,
            ..RiseLyricsNow::default()
        };
    };
    let song = lock(&clock.clock);
    let position_ms = (song.position_at(clock.now()) + offset_ms).max(0.0);
    let line = song.line_at(position_ms);
    RiseLyricsNow {
        position_ms,
        line: line.and_then(|line| line.try_into().ok()).unwrap_or(-1),
        is_playing: song.is_playing(),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_panel_follows_a_song() {
        let mut clock = std::ptr::null_mut();
        // SAFETY: valid arguments, and one owner.
        unsafe {
            assert_eq!(rise_lyrics_clock_open(&mut clock), RiseStatus::Ok);
            let starts = [1_000, 2_000];
            assert_eq!(
                rise_lyrics_clock_lines(clock, starts.as_ptr(), starts.len()),
                RiseStatus::Ok
            );
            assert_eq!(rise_lyrics_clock_now(clock, 0.0).line, -1);
            rise_lyrics_clock_sample(clock, 1_500.0, false);
            let now = rise_lyrics_clock_now(clock, 600.0);
            assert_eq!((now.line, now.is_playing), (1, false));
            assert!((now.position_ms - 2_100.0).abs() < 0.001);
            rise_lyrics_clock_jump(clock, -1.0);
            assert_eq!(rise_lyrics_clock_now(clock, -50.0).position_ms.to_bits(), 0);
            assert_eq!(
                rise_lyrics_clock_lines(clock, std::ptr::null(), 1),
                RiseStatus::InvalidArgument
            );
            rise_lyrics_clock_close(clock);
            assert_eq!(rise_lyrics_clock_now(std::ptr::null(), 0.0).line, -1);
        }
    }
}
