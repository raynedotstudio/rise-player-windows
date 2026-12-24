//! Streaming-service links.

use std::ffi::c_char;

use rise_core::streaming::links;
use serde::Serialize;

use crate::abi::{guard, json_buffer, str_arg, write_out, RiseBuffer, RiseStatus};

/// Interprets a pasted URL. Writes JSON `null` when it is not a recognised link, otherwise
/// `{"service": "appleMusic", "lookupId": "..."}` or
/// `{"service": "spotify", "kind": "track|album|artist|playlist", "id": "..."}`.
/// An Apple Music link without a usable id has `"lookupId": null`.
///
/// # Safety
/// `url` must be a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_streaming_parse_link(
    url: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    #[derive(Serialize)]
    #[serde(
        tag = "service",
        rename_all = "camelCase",
        rename_all_fields = "camelCase"
    )]
    enum Link<'a> {
        AppleMusic {
            lookup_id: Option<&'a str>,
        },
        Spotify {
            kind: links::SpotifyLinkKind,
            id: &'a str,
        },
    }

    guard(|| {
        // SAFETY: caller contract.
        let url = unsafe { str_arg(url, "url") }?;
        let link = if links::is_apple_music_url(url) {
            Some(Link::AppleMusic {
                lookup_id: links::try_get_apple_music_lookup_id(url),
            })
        } else {
            links::try_parse_spotify_url(url).map(|(kind, id)| Link::Spotify { kind, id })
        };
        // SAFETY: caller contract.
        unsafe { write_out(out, json_buffer(&link)?, "out") }
    })
}
