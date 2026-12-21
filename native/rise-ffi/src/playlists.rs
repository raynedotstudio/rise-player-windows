//! Playlist files (M3U, M3U8, PLS, XSPF). The format always follows the file extension.

use std::ffi::c_char;
use std::path::Path;

use rise_core::playlists;

use crate::abi::{
    guard, json_arg, json_buffer, opt_str_arg, str_arg, write_out, RiseBuffer, RiseStatus,
};

/// Reads a playlist and writes a JSON `Playlist` (`format`, `entries`, `description`,
/// `skipped`) whose entries are resolved to absolute paths, stream URLs or disc URIs. Fails with
/// `Unsupported` for a non-playlist extension and `NotFound` when no listed entry exists.
///
/// # Safety
/// `path` must be a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_playlist_read(
    path: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let path = unsafe { str_arg(path, "path") }?;
        let playlist = playlists::read(Path::new(path))?;
        // SAFETY: caller contract.
        unsafe { write_out(out, json_buffer(&playlist)?, "out") }
    })
}

/// Writes (atomically replacing) a playlist. `entries_json` is a JSON array of strings;
/// `description` is optional and only stored by formats that support it (XSPF).
///
/// # Safety
/// `path` and `entries_json` must be valid string arguments; `description` null or valid.
#[no_mangle]
pub unsafe extern "C" fn rise_playlist_write(
    path: *const c_char,
    entries_json: *const c_char,
    description: *const c_char,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (path, entries, description) = unsafe {
            (
                str_arg(path, "path")?,
                json_arg::<Vec<String>>(entries_json, "entries_json")?,
                opt_str_arg(description, "description")?,
            )
        };
        Ok(playlists::write(Path::new(path), &entries, description)?)
    })
}
