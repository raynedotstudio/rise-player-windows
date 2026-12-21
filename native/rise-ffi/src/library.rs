//! The persistent library index.
//!
//! A `RiseLibrary` holds two connections to the same WAL database so that queries from the UI
//! never wait behind a scan: reads go through `reader`, scans through `writer`. Each is behind its
//! own mutex because a SQLite connection must not be used from two threads at once.

use std::ffi::c_char;
use std::path::Path;
use std::sync::Mutex;

use rise_core::library::{IndexedItem, LibraryIndex};
use rise_core::media::formats;
use serde::Deserialize;

use crate::abi::{
    guard, handle_arg, json_arg, json_buffer, lock, opt_str_arg, str_arg, write_out, FfiError,
    FfiResult, RiseBuffer, RiseStatus,
};

/// An open library index. Opaque to callers.
#[derive(Debug)]
pub struct RiseLibrary {
    reader: Mutex<LibraryIndex>,
    writer: Mutex<LibraryIndex>,
}

impl RiseLibrary {
    /// Every indexed item, read on the reader connection so a running scan does not block it.
    pub(crate) fn all_items(&self) -> FfiResult<Vec<IndexedItem>> {
        Ok(lock(&self.reader).query(0, 0, None)?.items)
    }
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct ScanRequest {
    folders: Vec<String>,
    /// Extensions to index (lowercase, leading dot). Defaults to every playable format.
    #[serde(default)]
    extensions: Option<Vec<String>>,
}

/// Opens (creating if needed) the index at `db_path` and writes the handle to `out`. Release it
/// with `rise_library_close`. A pre-SQLite cache file at that path is replaced; an index from an
/// older schema is emptied and refilled by the next scan.
///
/// # Safety
/// `db_path` must be a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_library_open(
    db_path: *const c_char,
    out: *mut *mut RiseLibrary,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let path = Path::new(unsafe { str_arg(db_path, "db_path") }?);
        // The writer opens first: it is the one that may create or migrate the file.
        let writer = LibraryIndex::open(path)?;
        let reader = LibraryIndex::open(path)?;
        let library = Box::new(RiseLibrary {
            reader: Mutex::new(reader),
            writer: Mutex::new(writer),
        });
        // SAFETY: caller contract.
        unsafe { write_out(out, Box::into_raw(library), "out") }
    })
}

/// Closes a library. Null is ignored.
///
/// # Safety
/// `library` must be null or a handle from `rise_library_open` that no other call is using and
/// that is not used again.
#[no_mangle]
pub unsafe extern "C" fn rise_library_close(library: *mut RiseLibrary) {
    if !library.is_null() {
        // SAFETY: the caller hands back ownership of a pointer from Box::into_raw.
        drop(unsafe { Box::from_raw(library) });
    }
}

/// Brings the index in line with the files under `request_json`'s folders:
/// `{"folders": [...], "extensions": [...]?}`. Blocks until done; call it off the UI thread.
/// Queries keep working meanwhile and see the result once it commits. Writes a JSON
/// `ScanSummary` (`added`, `updated`, `removed`, `unreadable`) to `out`.
///
/// # Safety
/// `library` must be a live handle; `request_json` a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_library_scan(
    library: *const RiseLibrary,
    request_json: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (library, request) = unsafe {
            (
                handle_arg(library, "library")?,
                json_arg::<ScanRequest>(request_json, "request_json")?,
            )
        };
        let extensions = request.extensions.unwrap_or_else(|| {
            formats::MEDIA_EXTENSIONS
                .iter()
                .map(|e| (*e).to_owned())
                .collect()
        });
        let summary = lock(&library.writer).scan(&request.folders, &extensions)?;
        // SAFETY: caller contract.
        unsafe { write_out(out, json_buffer(&summary)?, "out") }
    })
}

/// Writes a JSON `ItemPage` (`items`, `total`) of items ordered by file name. `limit == 0`
/// means all. `search` is optional: when non-blank, only items whose name, title, album or
/// artist contains it (case-insensitive, literal) are returned.
///
/// # Safety
/// `library` must be a live handle; `search` null or a valid string; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_library_query(
    library: *const RiseLibrary,
    offset: usize,
    limit: usize,
    search: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (library, search) = unsafe {
            (
                handle_arg(library, "library")?,
                opt_str_arg(search, "search")?,
            )
        };
        let page = lock(&library.reader).query(offset, limit, search)?;
        // SAFETY: caller contract.
        unsafe { write_out(out, json_buffer(&page)?, "out") }
    })
}

/// Writes when the last scan that changed anything finished, in Unix milliseconds, to `out_ms`.
/// Fails with `NotFound` if the library has never been scanned.
///
/// # Safety
/// `library` must be a live handle; `out_ms` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_library_last_indexed(
    library: *const RiseLibrary,
    out_ms: *mut i64,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let library = unsafe { handle_arg(library, "library") }?;
        let ms = lock(&library.reader).last_indexed_ms()?.ok_or_else(|| {
            FfiError::new(RiseStatus::NotFound, "the library has not been scanned yet")
        })?;
        // SAFETY: caller contract.
        unsafe { write_out(out_ms, ms, "out_ms") }
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ffi::CString;

    fn take_text(buffer: RiseBuffer) -> String {
        // SAFETY: a buffer this crate produced, freed right after.
        let text = unsafe {
            String::from_utf8_lossy(std::slice::from_raw_parts(buffer.data, buffer.len))
                .into_owned()
        };
        // SAFETY: freed exactly once.
        unsafe { crate::abi::rise_buffer_free(buffer) };
        text
    }

    #[test]
    fn open_scan_query_close_round_trip() {
        let dir = std::env::temp_dir().join(format!("rise-ffi-library-{}", std::process::id()));
        let music = dir.join("music");
        std::fs::create_dir_all(&music).expect("dirs");
        std::fs::write(music.join("song.mp3"), b"not really audio").expect("file");

        let db = CString::new(dir.join("index.db").to_string_lossy().as_ref()).expect("path");
        let request = CString::new(
            serde_json::json!({ "folders": [music.to_string_lossy()], "extensions": [".mp3"] })
                .to_string(),
        )
        .expect("json");

        let mut library = std::ptr::null_mut();
        let mut buffer = RiseBuffer::empty();
        // SAFETY: valid pointers throughout; the handle is closed at the end.
        unsafe {
            assert_eq!(rise_library_open(db.as_ptr(), &mut library), RiseStatus::Ok);
            let mut never = 0;
            assert_eq!(
                rise_library_last_indexed(library, &mut never),
                RiseStatus::NotFound
            );

            assert_eq!(
                rise_library_scan(library, request.as_ptr(), &mut buffer),
                RiseStatus::Ok
            );
            let summary: serde_json::Value =
                serde_json::from_str(&take_text(buffer)).expect("summary");
            assert_eq!(
                summary["added"].as_u64().unwrap_or_default()
                    + summary["unreadable"].as_u64().unwrap_or_default(),
                1
            );

            let mut buffer = RiseBuffer::empty();
            assert_eq!(
                rise_library_query(library, 0, 0, std::ptr::null(), &mut buffer),
                RiseStatus::Ok
            );
            let page: serde_json::Value = serde_json::from_str(&take_text(buffer)).expect("page");
            assert!(page["total"].is_u64());

            // The hub catalog reads the same index.
            let total = page["total"].as_u64().unwrap_or_default();
            let hidden = CString::new("[]").expect("json");
            let mut catalog = std::ptr::null_mut();
            assert_eq!(
                crate::hub::rise_hub_catalog_open(
                    library,
                    hidden.as_ptr(),
                    hidden.as_ptr(),
                    &mut catalog
                ),
                RiseStatus::Ok
            );
            let songs = CString::new(r#"{"kind":"songs","sort":"title"}"#).expect("json");
            let mut buffer = RiseBuffer::empty();
            assert_eq!(
                crate::hub::rise_hub_catalog_entries(catalog, songs.as_ptr(), &mut buffer),
                RiseStatus::Ok
            );
            let entries: serde_json::Value =
                serde_json::from_str(&take_text(buffer)).expect("entries");
            assert_eq!(
                entries.as_array().map(Vec::len),
                usize::try_from(total).ok()
            );
            let search = CString::new(r#"{"query":"song","filter":"songs"}"#).expect("json");
            let mut buffer = RiseBuffer::empty();
            assert_eq!(
                crate::hub::rise_hub_catalog_search(catalog, search.as_ptr(), &mut buffer),
                RiseStatus::Ok
            );
            let sections: serde_json::Value =
                serde_json::from_str(&take_text(buffer)).expect("sections");
            assert_eq!(
                sections.as_array().map(Vec::len),
                Some(usize::from(total > 0))
            );
            // Songs without files, such as a streaming library, join the sections.
            let extra = CString::new(
                r#"[{"path":"applemusic://song/1","title":"Fused tune","album":"Cloud","artist":"Sky","year":2024}]"#,
            )
            .expect("json");
            let mut fused = std::ptr::null_mut();
            assert_eq!(
                crate::hub::rise_hub_catalog_open(
                    library,
                    hidden.as_ptr(),
                    extra.as_ptr(),
                    &mut fused
                ),
                RiseStatus::Ok
            );
            let mut buffer = RiseBuffer::empty();
            assert_eq!(
                crate::hub::rise_hub_catalog_entries(fused, songs.as_ptr(), &mut buffer),
                RiseStatus::Ok
            );
            let fused_songs: serde_json::Value =
                serde_json::from_str(&take_text(buffer)).expect("entries");
            assert_eq!(
                fused_songs.as_array().map(Vec::len),
                usize::try_from(total + 1).ok()
            );
            let albums = CString::new(r#"{"kind":"albums"}"#).expect("json");
            let mut buffer = RiseBuffer::empty();
            assert_eq!(
                crate::hub::rise_hub_catalog_entries(fused, albums.as_ptr(), &mut buffer),
                RiseStatus::Ok
            );
            assert!(take_text(buffer).contains(r#""title":"Cloud""#));
            crate::hub::rise_hub_catalog_close(fused);
            let bad = CString::new(r#"{"kind":"podcasts"}"#).expect("json");
            assert_eq!(
                crate::hub::rise_hub_catalog_entries(
                    catalog,
                    bad.as_ptr(),
                    &mut RiseBuffer::empty()
                ),
                RiseStatus::InvalidArgument
            );
            crate::hub::rise_hub_catalog_close(catalog);

            assert_eq!(
                rise_library_scan(std::ptr::null(), request.as_ptr(), &mut RiseBuffer::empty()),
                RiseStatus::InvalidArgument
            );
            rise_library_close(library);
        }
        let _ = std::fs::remove_dir_all(dir);
    }
}
