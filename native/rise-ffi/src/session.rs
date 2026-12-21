//! Session rules around the queue: resume positions and the recently played list.
//!
//! The shell keeps the stored data in its platform's settings; these calls decide how it changes.
//! The recently played list crosses in its stored form (one tab-separated line per entry), so the
//! shell only reads and writes an opaque string.

use std::ffi::c_char;

use rise_core::playback::{session, RecentItem, RecentList, ResumeStart, ResumeUpdate};

use crate::abi::{guard, json_arg, json_buffer, str_arg, write_out, RiseBuffer, RiseStatus};

/// What to do with a file's stored resume position after a playback tick.
#[repr(i32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RiseResumeUpdate {
    /// The stored value is close enough; write nothing.
    Keep = 0,
    /// Store the new position.
    Store = 1,
    /// Forget the file: playback is near the start or has reached the end.
    Clear = 2,
}

/// How a freshly opened file returns to where it was left.
#[repr(i32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RiseResumeStart {
    /// Start from the beginning.
    FromStart = 0,
    /// Seek to the position once the file reports itself seekable.
    Seek = 1,
    /// Offer the position to the user.
    Offer = 2,
}

/// Decides how a playback tick changes a file's stored resume position. Pass `has_previous`
/// false when nothing is stored for the file.
///
/// # Safety
/// `out` must be writable.
#[no_mangle]
pub unsafe extern "C" fn rise_resume_update(
    position_ms: i64,
    duration_ms: i64,
    has_previous: bool,
    previous_ms: i64,
    out: *mut RiseResumeUpdate,
) -> RiseStatus {
    guard(|| {
        let update = session::resume_update(
            position_ms,
            duration_ms,
            has_previous.then_some(previous_ms),
        );
        let update = match update {
            ResumeUpdate::Keep => RiseResumeUpdate::Keep,
            ResumeUpdate::Store => RiseResumeUpdate::Store,
            ResumeUpdate::Clear => RiseResumeUpdate::Clear,
        };
        // SAFETY: caller contract.
        unsafe { write_out(out, update, "out") }
    })
}

/// Decides how a file starts given its stored position (`has_stored` false when there is none).
/// `resumable` is false for streams and discs, which never resume. `out_ms` receives the
/// position to seek to or offer, or 0.
///
/// # Safety
/// Both out pointers must be writable.
#[no_mangle]
pub unsafe extern "C" fn rise_resume_start(
    has_stored: bool,
    stored_ms: i64,
    auto_resume: bool,
    resumable: bool,
    out_kind: *mut RiseResumeStart,
    out_ms: *mut i64,
) -> RiseStatus {
    guard(|| {
        let (kind, ms) =
            match session::resume_start(has_stored.then_some(stored_ms), auto_resume, resumable) {
                ResumeStart::FromStart => (RiseResumeStart::FromStart, 0),
                ResumeStart::Seek(ms) => (RiseResumeStart::Seek, ms),
                ResumeStart::Offer(ms) => (RiseResumeStart::Offer, ms),
            };
        // SAFETY: caller contract.
        unsafe {
            write_out(out_kind, kind, "out_kind")?;
            write_out(out_ms, ms, "out_ms")
        }
    })
}

/// Reads a stored recently played list into a JSON array of
/// `{path, title, artist, album, isVideo}`, newest first. Unreadable lines are dropped.
///
/// # Safety
/// `stored` must be a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_recent_parse(
    stored: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let list = RecentList::parse(unsafe { str_arg(stored, "stored") }?);
        // SAFETY: caller contract.
        unsafe { write_out(out, json_buffer(list.items())?, "out") }
    })
}

/// Puts `item_json` (`{path, title, artist?, album?, isVideo?}`) at the front of a stored list,
/// replacing any older entry for the same path, and writes the new stored form. A blank title
/// falls back to the file name.
///
/// # Safety
/// `stored` and `item_json` must be valid string arguments; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_recent_record(
    stored: *const c_char,
    item_json: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (stored, item) = unsafe {
            (
                str_arg(stored, "stored")?,
                json_arg::<RecentItem>(item_json, "item_json")?,
            )
        };
        let mut list = RecentList::parse(stored);
        list.record(item);
        // SAFETY: caller contract.
        unsafe { write_out(out, RiseBuffer::from_string(list.format()), "out") }
    })
}

/// Removes `path` (compared without regard to case) from a stored list and writes the new stored
/// form, which is empty when nothing remains.
///
/// # Safety
/// `stored` and `path` must be valid string arguments; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_recent_remove(
    stored: *const c_char,
    path: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (stored, path) = unsafe { (str_arg(stored, "stored")?, str_arg(path, "path")?) };
        let mut list = RecentList::parse(stored);
        list.remove(path);
        // SAFETY: caller contract.
        unsafe { write_out(out, RiseBuffer::from_string(list.format()), "out") }
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ffi::CString;

    unsafe fn take(buffer: RiseBuffer) -> String {
        // An empty buffer carries a null pointer.
        if buffer.data.is_null() {
            return String::new();
        }
        // SAFETY: the buffer came from this crate.
        let text =
            unsafe { String::from_utf8_lossy(std::slice::from_raw_parts(buffer.data, buffer.len)) }
                .into_owned();
        // SAFETY: freed once.
        unsafe { crate::abi::rise_buffer_free(buffer) };
        text
    }

    #[test]
    fn recent_lists_round_trip_through_the_abi() {
        let empty = CString::new("").expect("cstr");
        let item = CString::new(r#"{"path":"C:\\a.mp3","title":""}"#).expect("cstr");
        let mut buffer = RiseBuffer::empty();
        // SAFETY: valid arguments and out pointers.
        unsafe {
            assert_eq!(
                rise_recent_record(empty.as_ptr(), item.as_ptr(), &mut buffer),
                RiseStatus::Ok
            );
            let stored = CString::new(take(buffer)).expect("cstr");
            let mut json = RiseBuffer::empty();
            assert_eq!(
                rise_recent_parse(stored.as_ptr(), &mut json),
                RiseStatus::Ok
            );
            let items: serde_json::Value = serde_json::from_str(&take(json)).expect("json");
            assert_eq!(items[0]["title"], "a");
            assert_eq!(items[0]["isVideo"], false);

            let path = CString::new("c:\\A.MP3").expect("cstr");
            let mut removed = RiseBuffer::empty();
            assert_eq!(
                rise_recent_remove(stored.as_ptr(), path.as_ptr(), &mut removed),
                RiseStatus::Ok
            );
            assert_eq!(take(removed), "");
        }
    }

    #[test]
    fn resume_decisions_cross_the_abi() {
        let mut kind = RiseResumeStart::FromStart;
        let mut ms = -1;
        let mut update = RiseResumeUpdate::Keep;
        // SAFETY: valid out pointers.
        unsafe {
            assert_eq!(
                rise_resume_start(true, 60_000, false, true, &mut kind, &mut ms),
                RiseStatus::Ok
            );
            assert_eq!((kind, ms), (RiseResumeStart::Offer, 60_000));
            assert_eq!(
                rise_resume_update(5_000, 600_000, true, 60_000, &mut update),
                RiseStatus::Ok
            );
            assert_eq!(update, RiseResumeUpdate::Clear);
        }
    }
}
