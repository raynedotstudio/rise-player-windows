//! The browsable library: sections, scoped views, playlist rows, search and suggestions.
//!
//! A `RiseHubCatalog` is opened from a library handle after each library change, with the paths
//! the user has hidden. Search answers with positions into a section's entries in index order
//! (as `rise_hub_catalog_entries` returns them without a sort), so shells can keep one view
//! object per entry across keystrokes.

use std::ffi::c_char;
use std::sync::{Arc, Mutex};

use rise_core::library::hub::{self, read_sidecar_lyrics};
use rise_core::library::{start, HubCatalog, HubKind, HubScope, SearchRequest, SortField};
use serde::Deserialize;

use crate::abi::{
    guard, handle_arg, json_arg, json_buffer, lock, str_arg, write_out, FfiError, FfiResult,
    RiseBuffer, RiseStatus,
};
use crate::call::Args;
use crate::client::RiseClient;
use crate::library::RiseLibrary;

/// A snapshot of the library's sections. Opaque to callers.
#[derive(Debug)]
pub struct RiseHubCatalog(pub(crate) Arc<Mutex<HubCatalog>>);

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

/// Builds a catalog from everything in the library, leaving out `hidden_json` (a JSON array of
/// paths, compared without regard to case). With a `client`, the songs of its fused library join
/// every section and search. Release the catalog with `rise_hub_catalog_close`.
///
/// # Safety
/// `library` must be a live handle; `hidden_json` a valid string argument; `client` null or a live
/// handle; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_hub_catalog_open(
    library: *const RiseLibrary,
    hidden_json: *const c_char,
    client: *const RiseClient,
    out: *mut *mut RiseHubCatalog,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (library, hidden, client) = unsafe {
            (
                handle_arg(library, "library")?,
                json_arg::<Vec<String>>(hidden_json, "hidden_json")?,
                client.as_ref(),
            )
        };
        let items = library.0.all_items()?;
        let fused = client.map(|client| client.client.fused_songs());
        let fused = fused.unwrap_or_default();
        let streamed: Vec<_> = fused
            .iter()
            .map(|fused| (fused.provider, fused.songs.as_slice()))
            .collect();
        let catalog = HubCatalog::fused(items, &streamed, &hidden);
        let catalog = Box::new(RiseHubCatalog(Arc::new(Mutex::new(catalog))));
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
/// elsewhere?, isVideo, artworkUrl?, source, inLibrary}`, where `elsewhere` has the song's copies in other
/// places and `source` is in the bits of `rise_core::media::source::from`.
/// `request_json` is `{kind, sort?, descending?, scope?: {artist?, paths?,
/// source?, filter?}}`, where a source is `local|streaming|appleMusic|spotify` and a filter `{among?, genre?, decade?,
/// addedSinceMs?, minRating?, minLengthMs?, maxLengthMs?}`, with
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

/// Answers a question about the catalog by name, with its arguments as a JSON object and its answer as
/// JSON (`null` where there is none). The names and arguments are in the table in `ask`.
///
/// # Safety
/// `catalog` must be a live handle; `method` and `args` valid string arguments; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_hub_catalog_call(
    catalog: *const RiseHubCatalog,
    method: *const c_char,
    args: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (method, args) = unsafe { (str_arg(method, "method")?, Args(json_arg(args, "args")?)) };
        // SAFETY: caller contract.
        let answer = unsafe { with_catalog(catalog, |c| ask(c, method, &args)) }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, answer, "out") }
    })
}

fn ask(catalog: &HubCatalog, method: &str, a: &Args) -> FfiResult<RiseBuffer> {
    match method {
        // `songs` are paths. The entries are as `rise_hub_catalog_entries` writes them.
        "findAlbum" => json_buffer(&catalog.find_album(
            &a.get::<Vec<_>>("songs")?,
            a.text("title")?,
            a.text("artist")?,
        )),
        // The songs of an album in its order, and the album its page is of once they were edited.
        "albumSongs" => json_buffer(&catalog.album_songs(&a.get::<Vec<_>>("songs")?)),
        "albumAfterEdit" => {
            json_buffer(&catalog.album_after_edit(&a.get::<Vec<_>>("songs")?, a.text("title")?))
        }
        "person" => json_buffer(&catalog.person(a.text("name")?)),
        "leadArtist" => {
            json_buffer(&catalog.lead_artist(&a.get::<Vec<_>>("songs")?, a.text("credit")?))
        }
        // Of one song, with the guests in its title.
        "artistsOf" => json_buffer(&catalog.artists_of(a.text("title")?, a.text("credit")?)),
        // `titles` and `credits` have an entry for each song of the album.
        "featuredOn" => json_buffer(&catalog.featured_on(
            a.text("albumArtist")?,
            &a.get::<Vec<_>>("titles")?,
            &a.get::<Vec<_>>("credits")?,
        )),
        // Each has a `name`, and the `paths` of their songs in the library. `genre` can be null.
        "relatedArtists" => json_buffer(&catalog.related(
            a.text("artist")?,
            a.get::<Option<String>>("genre")?.as_deref(),
            &a.get::<Vec<_>>("similar")?,
        )),
        // What there is to filter a section by: `genres`, `decades` and `hasRatings`.
        "filterChoices" => json_buffer(&catalog.filter_choices(a.get("kind")?)),
        // What the search page offers before anything is searched for: `genres`, `added`, `artists` and
        // `albums`. `recent` are the paths of what was played lately, and `day` counts the days.
        "searchStart" => json_buffer(&start::start(catalog, &a.get("request")?)),
        _ => Err(FfiError::invalid(format!("there is no method `{method}`"))),
    }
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
