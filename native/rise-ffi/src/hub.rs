//! The browsable library: sections, scoped views, playlist rows, search and suggestions.
//!
//! A `RiseHubCatalog` is opened from a library handle after each library change, with the paths
//! the user has hidden. Search answers with positions into a section's entries in index order
//! (as `rise_hub_catalog_entries` returns them without a sort), so shells can keep one view
//! object per entry across keystrokes.

use std::ffi::c_char;
use std::sync::Mutex;

use rise_core::library::hub::{self, read_sidecar_lyrics};
use rise_core::library::{HubCatalog, HubKind, HubScope, IndexedItem, SearchRequest, SortField};
use serde::Deserialize;

use crate::abi::{
    guard, handle_arg, json_arg, json_buffer, lock, str_arg, write_out, FfiResult, RiseBuffer,
    RiseStatus,
};
use crate::library::RiseLibrary;

/// A snapshot of the library's sections. Opaque to callers.
#[derive(Debug)]
pub struct RiseHubCatalog(Mutex<HubCatalog>);

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct EntriesRequest {
    kind: HubKind,
    #[serde(default)]
    sort: Option<SortField>,
    #[serde(default)]
    descending: bool,
    #[serde(default)]
    scope: Option<HubScope>,
}

/// A song with no file, such as one saved in a streaming service's library. It joins the
/// catalog's sections and search as if it were indexed.
#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct ExtraItem {
    path: String,
    title: String,
    #[serde(default)]
    album: Option<String>,
    #[serde(default)]
    artist: Option<String>,
    #[serde(default)]
    genre: Option<String>,
    #[serde(default)]
    year: u32,
    #[serde(default)]
    track_number: u32,
    #[serde(default)]
    duration_ms: i64,
    #[serde(default)]
    added_ms: i64,
}

impl From<ExtraItem> for IndexedItem {
    fn from(extra: ExtraItem) -> Self {
        Self {
            path: extra.path,
            name: extra.title.clone(),
            extension: String::new(),
            size_bytes: 0,
            modified_ms: extra.added_ms,
            created_ms: extra.added_ms,
            title: Some(extra.title),
            album: extra.album,
            artist: extra.artist,
            genre: extra.genre,
            year: extra.year,
            duration_ms: extra.duration_ms,
            rating: None,
            track_number: extra.track_number,
            is_video: false,
        }
    }
}

/// # Safety
/// `catalog` must be null or a live handle.
unsafe fn with_catalog<T>(
    catalog: *const RiseHubCatalog,
    f: impl FnOnce(&mut HubCatalog) -> FfiResult<T>,
) -> FfiResult<T> {
    // SAFETY: forwarded caller contract.
    let catalog = unsafe { handle_arg(catalog, "catalog") }?;
    f(&mut lock(&catalog.0))
}

/// Builds a catalog from everything in the library plus `extra_json`, leaving out `hidden_json`
/// (a JSON array of paths, compared without regard to case). `extra_json` is a JSON array of
/// songs that have no file, `{path, title, album?, artist?, genre?, year?, trackNumber?,
/// durationMs?, addedMs?}`, such as a streaming service's library. Release the catalog with
/// `rise_hub_catalog_close`.
///
/// # Safety
/// `library` must be a live handle; `hidden_json` and `extra_json` valid string arguments; `out`
/// writable.
#[no_mangle]
pub unsafe extern "C" fn rise_hub_catalog_open(
    library: *const RiseLibrary,
    hidden_json: *const c_char,
    extra_json: *const c_char,
    out: *mut *mut RiseHubCatalog,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (library, hidden, extra) = unsafe {
            (
                handle_arg(library, "library")?,
                json_arg::<Vec<String>>(hidden_json, "hidden_json")?,
                json_arg::<Vec<ExtraItem>>(extra_json, "extra_json")?,
            )
        };
        let mut items = library.all_items()?;
        items.extend(extra.into_iter().map(IndexedItem::from));
        let catalog = Box::new(RiseHubCatalog(Mutex::new(HubCatalog::new(items, &hidden))));
        // SAFETY: caller contract.
        unsafe { write_out(out, Box::into_raw(catalog), "out") }
    })
}

/// Releases a catalog. Null is ignored.
///
/// # Safety
/// `catalog` must be null or a live handle, not used again afterwards.
#[no_mangle]
pub unsafe extern "C" fn rise_hub_catalog_close(catalog: *mut RiseHubCatalog) {
    if !catalog.is_null() {
        // SAFETY: caller contract: the handle came from `rise_hub_catalog_open`.
        drop(unsafe { Box::from_raw(catalog) });
    }
}

/// Writes a section's entries as a JSON array of `{title, album, artist, genre, year,
/// trackNumber, trackCount, createdMs, modifiedMs, durationMs, rating?, fileName, paths,
/// isVideo}`. `request_json` is `{kind, sort?, descending?, scope?: {artist?, paths?}}`, with
/// kind `songs|albums|artists|videos` and sort `title|album|artist|genre|trackCount|year|created|
/// modified|length`. Without a sort entries keep index order.
///
/// # Safety
/// `catalog` must be a live handle; `request_json` a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_hub_catalog_entries(
    catalog: *const RiseHubCatalog,
    request_json: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let request = unsafe { json_arg::<EntriesRequest>(request_json, "request_json") }?;
        // SAFETY: caller contract.
        let mut entries = unsafe {
            with_catalog(catalog, |c| {
                Ok(match &request.scope {
                    Some(scope) => c.scoped(request.kind, scope),
                    None => c.entries(request.kind).to_vec(),
                })
            })
        }?;
        if let Some(field) = request.sort {
            hub::sort_entries(&mut entries, field, request.descending);
        }
        // SAFETY: caller contract.
        unsafe { write_out(out, json_buffer(&entries)?, "out") }
    })
}

/// Writes one entry per path of `paths_json` (a JSON array), in that order, for a playlist.
/// Paths the index does not know get an entry named after the file.
///
/// # Safety
/// `catalog` must be a live handle; `paths_json` a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_hub_catalog_rows_for_paths(
    catalog: *const RiseHubCatalog,
    paths_json: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let paths = unsafe { json_arg::<Vec<String>>(paths_json, "paths_json") }?;
        // SAFETY: caller contract.
        let rows = unsafe { with_catalog(catalog, |c| Ok(c.rows_for_paths(&paths))) }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, json_buffer(&rows)?, "out") }
    })
}

/// Writes the artists that `credits_json` (a JSON array with each song's credit) names, as a JSON
/// array of names with the most credited first. The songs need not be in the catalog.
///
/// # Safety
/// `catalog` must be a live handle; `credits_json` a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_hub_catalog_artists_in(
    catalog: *const RiseHubCatalog,
    credits_json: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let credits = unsafe { json_arg::<Vec<String>>(credits_json, "credits_json") }?;
        // SAFETY: caller contract.
        let artists = unsafe { with_catalog(catalog, |c| Ok(c.artists_in(&credits))) }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, json_buffer(&artists)?, "out") }
    })
}

/// Searches the catalog. `request_json` is `{query, filter?, sort?, descending?}` with filter
/// `all|songs|albums|artists|videos`. Writes `[{kind, entries: [position...]}]`: on the All filter
/// sections and entries are ranked by relevance, otherwise entries follow the sort.
///
/// # Safety
/// `catalog` must be a live handle; `request_json` a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_hub_catalog_search(
    catalog: *const RiseHubCatalog,
    request_json: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let request = unsafe { json_arg::<SearchRequest>(request_json, "request_json") }?;
        // SAFETY: caller contract.
        let sections = unsafe { with_catalog(catalog, |c| Ok(c.search(&request))) }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, json_buffer(&sections)?, "out") }
    })
}

/// Writes the filters with any match for `query` as a JSON array of
/// `all|songs|albums|artists|videos` (every filter when nothing is typed).
///
/// # Safety
/// `catalog` must be a live handle; `query` a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_hub_catalog_available_filters(
    catalog: *const RiseHubCatalog,
    query: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let query = unsafe { str_arg(query, "query") }?;
        // SAFETY: caller contract.
        let filters = unsafe { with_catalog(catalog, |c| Ok(c.available_filters(query))) }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, json_buffer(&filters)?, "out") }
    })
}

/// Writes up to eight suggestions for `query` as a JSON array of `{text, kind}`: matching titles,
/// then albums, then artists.
///
/// # Safety
/// `catalog` must be a live handle; `query` a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_hub_catalog_suggest(
    catalog: *const RiseHubCatalog,
    query: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let query = unsafe { str_arg(query, "query") }?;
        // SAFETY: caller contract.
        let suggestions = unsafe { with_catalog(catalog, |c| Ok(c.suggest(query))) }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, json_buffer(&suggestions)?, "out") }
    })
}

/// Records lyrics for a song so search can match them; LRC timestamps are ignored and blank
/// text forgets them.
///
/// # Safety
/// `catalog` must be a live handle; `path` and `text` valid string arguments.
#[no_mangle]
pub unsafe extern "C" fn rise_hub_catalog_set_lyrics(
    catalog: *const RiseHubCatalog,
    path: *const c_char,
    text: *const c_char,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (path, text) = unsafe { (str_arg(path, "path")?, str_arg(text, "text")?) };
        // SAFETY: caller contract.
        unsafe {
            with_catalog(catalog, |c| {
                c.set_lyrics(path, text);
                Ok(())
            })
        }
    })
}

/// Reads `.elrc`, `.lrc` or `.txt` lyrics stored next to each song not yet known, then writes the
/// paths still without lyrics as a JSON array, for a shell that can find lyrics another way.
/// Files are read without holding the catalog, so searches can run meanwhile.
///
/// # Safety
/// `catalog` must be a live handle; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_hub_catalog_index_sidecar_lyrics(
    catalog: *const RiseHubCatalog,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let pending = unsafe { with_catalog(catalog, |c| Ok(c.songs_without_lyrics())) }?;
        let found: Vec<(String, String)> = pending
            .into_iter()
            .filter_map(|path| read_sidecar_lyrics(&path).map(|text| (path, text)))
            .collect();
        // SAFETY: caller contract.
        let missing = unsafe {
            with_catalog(catalog, |c| {
                for (path, text) in &found {
                    c.set_lyrics(path, text);
                }
                Ok(c.songs_without_lyrics())
            })
        }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, json_buffer(&missing)?, "out") }
    })
}
