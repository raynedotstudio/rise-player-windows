//! Library search: text normalisation and relevance scoring.

use std::ffi::c_char;

use rise_core::library::search;

use crate::abi::{guard, opt_str_arg, str_arg, write_out, RiseBuffer, RiseStatus};

/// Writes the search form of `text` (case-folded, accents and punctuation removed, whitespace
/// collapsed). Normalise a query once and pass the result to the calls below.
///
/// # Safety
/// `text` must be a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_search_normalize(
    text: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let text = unsafe { str_arg(text, "text") }?;
        // SAFETY: caller contract.
        unsafe {
            write_out(
                out,
                RiseBuffer::from_string(search::normalize_for_search(text)),
                "out",
            )
        }
    })
}

/// Relevance of one entry for a normalised query (0 = no match; higher is better). Any text field
/// may be null when unknown. `normalized_lyrics` must already be normalised.
///
/// # Safety
/// Each string must be null or valid; `normalized_term` must be valid; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_search_score_entry(
    title: *const c_char,
    artist: *const c_char,
    album: *const c_char,
    file_name: *const c_char,
    normalized_lyrics: *const c_char,
    normalized_term: *const c_char,
    out: *mut i32,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let score = unsafe {
            search::score_search_entry(
                opt_str_arg(title, "title")?.unwrap_or_default(),
                opt_str_arg(artist, "artist")?.unwrap_or_default(),
                opt_str_arg(album, "album")?.unwrap_or_default(),
                opt_str_arg(file_name, "file_name")?.unwrap_or_default(),
                opt_str_arg(normalized_lyrics, "normalized_lyrics")?.unwrap_or_default(),
                str_arg(normalized_term, "normalized_term")?,
            )
        };
        // SAFETY: caller contract.
        unsafe { write_out(out, score, "out") }
    })
}

/// Whether `text`, once normalised, contains the normalised query (false for an empty query).
///
/// # Safety
/// Both strings must be valid; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_search_contains(
    text: *const c_char,
    normalized_query: *const c_char,
    out: *mut bool,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (text, query) = unsafe {
            (
                str_arg(text, "text")?,
                str_arg(normalized_query, "normalized_query")?,
            )
        };
        // SAFETY: caller contract.
        unsafe { write_out(out, search::contains_normalized(text, query), "out") }
    })
}
