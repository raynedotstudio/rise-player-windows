//! Synced lyrics.

use std::ffi::c_char;

use rise_core::lyrics;

use crate::abi::{guard, json_buffer, str_arg, write_out, RiseBuffer, RiseStatus};

/// Parses LRC or enhanced (word-timed) LRC into a JSON array of
/// `{timeMs, text, hasTimestamp, words[{timeMs, text}]}`, ordered by time. Text with no
/// timestamps at all comes back as untimed lines.
///
/// # Safety
/// `content` must be a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_lyrics_parse_lrc(
    content: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let content = unsafe { str_arg(content, "content") }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, json_buffer(&lyrics::parse_lrc(content))?, "out") }
    })
}
