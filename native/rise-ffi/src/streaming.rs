//! Streaming-service links, catalogue parsing, YouTube matching, stream-URL rules and the
//! persistent match cache. Networking stays in the shell; these functions only interpret what
//! it fetched.

use std::ffi::c_char;
use std::path::Path;
use std::sync::Mutex;

use rise_core::streaming::cache::{ResolutionCache, TrackKey};
use rise_core::streaming::resolve::{self, ResponseKind, StreamPlan};
use rise_core::streaming::{catalog, links, matching};
use serde::Serialize;

use crate::abi::{
    guard, handle_arg, json_buffer, lock, opt_str_arg, str_arg, write_out, FfiResult, RiseBuffer,
    RiseStatus,
};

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

/// Parses an iTunes lookup response into a JSON array of `MusicTrack` (`title`, `artist`,
/// `album`, `artworkUrl`, `previewUrl`, `durationMs`, `trackId`). Malformed input gives `[]`.
///
/// # Safety
/// `json` must be a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_streaming_parse_apple_music_tracks(
    json: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let json = unsafe { str_arg(json, "json") }?;
        // SAFETY: caller contract.
        unsafe {
            write_out(
                out,
                json_buffer(&catalog::parse_apple_music_tracks(json))?,
                "out",
            )
        }
    })
}

/// Parses a Spotify embed page into a JSON array of `MusicTrack`. Malformed input gives `[]`.
///
/// # Safety
/// `html` must be a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_streaming_parse_spotify_embed(
    html: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let html = unsafe { str_arg(html, "html") }?;
        // SAFETY: caller contract.
        unsafe {
            write_out(
                out,
                json_buffer(&catalog::parse_spotify_embed_html(html))?,
                "out",
            )
        }
    })
}

/// As `rise_streaming_parse_spotify_embed`, for the `__NEXT_DATA__` JSON already extracted from
/// an embed page.
///
/// # Safety
/// `json` must be a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_streaming_parse_spotify_entity(
    json: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let json = unsafe { str_arg(json, "json") }?;
        let tracks = catalog::parse_spotify_entity_json(json);
        // SAFETY: caller contract.
        unsafe { write_out(out, json_buffer(&tracks)?, "out") }
    })
}

/// How well a YouTube result matches a catalogue track; higher is better and `INT32_MIN` means
/// "reject" (wrong title, an unwanted variant such as a live or cover version, or a duration more
/// than 3 s off). Durations of 0 or less are unknown.
///
/// # Safety
/// Both strings must be valid; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_streaming_score_youtube_candidate(
    track_title: *const c_char,
    track_duration_ms: i64,
    candidate_title: *const c_char,
    candidate_duration_ms: i64,
    out: *mut i32,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (track_title, candidate_title) = unsafe {
            (
                str_arg(track_title, "track_title")?,
                str_arg(candidate_title, "candidate_title")?,
            )
        };
        let score = matching::score_youtube_candidate(
            track_title,
            track_duration_ms,
            candidate_title,
            candidate_duration_ms,
        );
        // SAFETY: caller contract.
        unsafe { write_out(out, score, "out") }
    })
}

/// Whether two album titles name the same release, ignoring case, punctuation and a trailing
/// "(... Edition)"-style marker.
///
/// # Safety
/// Both strings must be valid; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_streaming_is_same_album(
    a: *const c_char,
    b: *const c_char,
    out: *mut bool,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (a, b) = unsafe { (str_arg(a, "a")?, str_arg(b, "b")?) };
        // SAFETY: caller contract.
        unsafe { write_out(out, matching::is_same_album(a, b), "out") }
    })
}

/// Writes the key used to compare titles across services: the lowercase letters and digits only,
/// so "Alone Again (Naturally)" and "alone again naturally" share a key.
///
/// # Safety
/// `text` must be valid; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_streaming_album_match_key(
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
                RiseBuffer::from_string(matching::album_match_key(text)),
                "out",
            )
        }
    })
}

/// Cleans a YouTube video title and channel name into a track title and artist ("Artist - Title
/// (Official Video)" by "Artist - Topic" becomes "Title" by "Artist"). Writes JSON
/// `{"title": "...", "artist": "..."}`.
///
/// # Safety
/// Both strings must be valid; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_streaming_normalize_youtube_track(
    title: *const c_char,
    author: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    #[derive(Serialize)]
    struct Track {
        title: String,
        artist: String,
    }

    guard(|| {
        // SAFETY: caller contract.
        let (title, author) = unsafe { (str_arg(title, "title")?, str_arg(author, "author")?) };
        let (title, artist) = matching::normalize_youtube_track(title, author);
        // SAFETY: caller contract.
        unsafe { write_out(out, json_buffer(&Track { title, artist })?, "out") }
    })
}

/// What to do with a stream URL before the engine opens it.
#[repr(i32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RiseStreamPlan {
    /// Open as is: not HTTP, or a YouTube link.
    Passthrough = 0,
    /// Fetch the Smooth Streaming manifest, check it for DRM and convert it to DASH.
    SmoothManifest = 1,
    /// An HLS or DASH manifest: check it for DRM, then open it.
    Manifest = 2,
    /// A media file: open it directly.
    DirectMedia = 3,
    /// Fetch it and classify the response with `rise_stream_response_kind`.
    Inspect = 4,
}

impl From<StreamPlan> for RiseStreamPlan {
    fn from(plan: StreamPlan) -> Self {
        match plan {
            StreamPlan::Passthrough => Self::Passthrough,
            StreamPlan::SmoothManifest => Self::SmoothManifest,
            StreamPlan::Manifest => Self::Manifest,
            StreamPlan::DirectMedia => Self::DirectMedia,
            StreamPlan::Inspect => Self::Inspect,
        }
    }
}

/// How a fetched stream response should be read.
#[repr(i32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RiseResponseKind {
    /// XML, possibly a Smooth Streaming manifest.
    Xml = 0,
    /// A web page: find its media with `rise_stream_extract_media_url`.
    Html = 1,
    /// Anything else: open the final URL.
    Media = 2,
}

impl From<ResponseKind> for RiseResponseKind {
    fn from(kind: ResponseKind) -> Self {
        match kind {
            ResponseKind::Xml => Self::Xml,
            ResponseKind::Html => Self::Html,
            ResponseKind::Media => Self::Media,
        }
    }
}

/// Decides how to open a stream URL.
///
/// # Safety
/// `url` must be a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_stream_plan(
    url: *const c_char,
    out: *mut RiseStreamPlan,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let url = unsafe { str_arg(url, "url") }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, resolve::plan(url).into(), "out") }
    })
}

/// Classifies a fetched response by its `Content-Type` media type.
///
/// # Safety
/// `media_type` must be a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_stream_response_kind(
    media_type: *const c_char,
    out: *mut RiseResponseKind,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let media_type = unsafe { str_arg(media_type, "media_type") }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, resolve::response_kind(media_type).into(), "out") }
    })
}

/// Whether a manifest uses Widevine, PlayReady, FairPlay or HLS sample encryption.
///
/// # Safety
/// `manifest` must be a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_stream_has_drm(
    manifest: *const c_char,
    out: *mut bool,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let manifest = unsafe { str_arg(manifest, "manifest") }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, resolve::has_proprietary_drm(manifest), "out") }
    })
}

/// Finds the best media URL in a web page, resolved against `base_url`. Writes an empty buffer
/// when the page has none.
///
/// # Safety
/// Both strings must be valid string arguments; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_stream_extract_media_url(
    html: *const c_char,
    base_url: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (html, base) = unsafe { (str_arg(html, "html")?, str_arg(base_url, "base_url")?) };
        let found = resolve::extract_media_url(html, base)
            .map_or_else(RiseBuffer::empty, RiseBuffer::from_string);
        // SAFETY: caller contract.
        unsafe { write_out(out, found, "out") }
    })
}

/// Until when (Unix seconds) a signed stream URL can be reused: its `expire` parameter less a
/// safety margin, or two hours from `now` when it has none, and never more than six hours.
///
/// # Safety
/// `url` must be a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_stream_url_usable_until(
    url: *const c_char,
    now: i64,
    out: *mut i64,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let url = unsafe { str_arg(url, "url") }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, resolve::url_usable_until(url, now), "out") }
    })
}

/// An open track-to-video match cache. Opaque to callers.
#[derive(Debug)]
pub struct RiseResolutionCache(Mutex<ResolutionCache>);

/// # Safety
/// Every pointer must be null or valid for its argument.
unsafe fn with_cache<T>(
    cache: *const RiseResolutionCache,
    title: *const c_char,
    artist: *const c_char,
    album: *const c_char,
    duration_secs: i64,
    f: impl FnOnce(&mut ResolutionCache, TrackKey<'_>) -> FfiResult<T>,
) -> FfiResult<T> {
    // SAFETY: forwarded caller contract.
    let cache = unsafe { handle_arg(cache, "cache") }?;
    // SAFETY: forwarded caller contract.
    let (title, artist, album) = unsafe {
        (
            str_arg(title, "title")?,
            opt_str_arg(artist, "artist")?.unwrap_or_default(),
            opt_str_arg(album, "album")?.unwrap_or_default(),
        )
    };
    let key = TrackKey {
        title,
        artist,
        album,
        duration_secs,
    };
    f(&mut lock(&cache.0), key)
}

/// Opens (creating its folder if needed) the match cache at `path`. A missing or damaged file
/// gives an empty cache. Release it with `rise_resolution_cache_close`.
///
/// # Safety
/// `path` must be a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_resolution_cache_open(
    path: *const c_char,
    out: *mut *mut RiseResolutionCache,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let path = Path::new(unsafe { str_arg(path, "path") }?);
        let cache = ResolutionCache::open(path)?;
        // SAFETY: caller contract.
        unsafe {
            write_out(
                out,
                Box::into_raw(Box::new(RiseResolutionCache(Mutex::new(cache)))),
                "out",
            )
        }
    })
}

/// Releases a match cache. Null is ignored.
///
/// # Safety
/// `cache` must be null or a live handle, not used again afterwards.
#[no_mangle]
pub unsafe extern "C" fn rise_resolution_cache_close(cache: *mut RiseResolutionCache) {
    if !cache.is_null() {
        // SAFETY: caller contract: the handle came from `rise_resolution_cache_open`.
        drop(unsafe { Box::from_raw(cache) });
    }
}

/// Writes the YouTube video id remembered for a track, or an empty buffer. Matching ignores
/// case and surrounding spaces; `artist` and `album` may be null.
///
/// # Safety
/// `cache` must be a live handle; the strings valid (or null where allowed); `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_resolution_cache_get(
    cache: *const RiseResolutionCache,
    title: *const c_char,
    artist: *const c_char,
    album: *const c_char,
    duration_secs: i64,
    now: i64,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let found = unsafe {
            with_cache(cache, title, artist, album, duration_secs, |c, key| {
                Ok(c.get(key, now).map(str::to_owned))
            })
        }?;
        // SAFETY: caller contract.
        unsafe {
            write_out(
                out,
                found.map_or_else(RiseBuffer::empty, RiseBuffer::from_string),
                "out",
            )
        }
    })
}

/// Remembers the YouTube video id for a track and saves. Fails with `InvalidArgument` for a
/// malformed id.
///
/// # Safety
/// `cache` must be a live handle; the strings valid (or null where allowed).
#[no_mangle]
pub unsafe extern "C" fn rise_resolution_cache_put(
    cache: *const RiseResolutionCache,
    title: *const c_char,
    artist: *const c_char,
    album: *const c_char,
    duration_secs: i64,
    video_id: *const c_char,
    now: i64,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let video_id = unsafe { str_arg(video_id, "video_id") }?;
        // SAFETY: caller contract.
        unsafe {
            with_cache(cache, title, artist, album, duration_secs, |c, key| {
                Ok(c.put(key, video_id, now)?)
            })
        }
    })
}

/// Forgets a track's match, for one that no longer plays.
///
/// # Safety
/// `cache` must be a live handle; the strings valid (or null where allowed).
#[no_mangle]
pub unsafe extern "C" fn rise_resolution_cache_remove(
    cache: *const RiseResolutionCache,
    title: *const c_char,
    artist: *const c_char,
    album: *const c_char,
    duration_secs: i64,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        unsafe {
            with_cache(cache, title, artist, album, duration_secs, |c, key| {
                Ok(c.remove(key)?)
            })
        }
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ffi::CString;

    /// # Safety
    /// `buffer` must come from this crate and not be used again.
    unsafe fn take(buffer: RiseBuffer) -> String {
        let text = if buffer.data.is_null() {
            String::new()
        } else {
            // SAFETY: caller contract.
            String::from_utf8_lossy(unsafe { std::slice::from_raw_parts(buffer.data, buffer.len) })
                .into_owned()
        };
        // SAFETY: caller contract.
        unsafe { crate::abi::rise_buffer_free(buffer) };
        text
    }

    #[test]
    fn plans_extracts_and_caches_through_the_abi() {
        let url = CString::new("https://cdn.example/live.m3u8").expect("url");
        let html = CString::new("<video src='a.mp4'>").expect("html");
        let base = CString::new("https://site.example/x/").expect("base");
        let dir = std::env::temp_dir().join(format!("rise-ffi-resolution-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        let path = CString::new(dir.join("cache.json").to_string_lossy().as_ref()).expect("path");
        let title = CString::new("Song").expect("title");
        let id = CString::new("dQw4w9WgXcQ").expect("id");
        let null = std::ptr::null();

        // SAFETY: valid pointers throughout; buffers are taken once and the handle is closed.
        unsafe {
            let mut plan = RiseStreamPlan::Passthrough;
            assert_eq!(rise_stream_plan(url.as_ptr(), &mut plan), RiseStatus::Ok);
            assert_eq!(plan, RiseStreamPlan::Manifest);

            let mut out = RiseBuffer::empty();
            assert_eq!(
                rise_stream_extract_media_url(html.as_ptr(), base.as_ptr(), &mut out),
                RiseStatus::Ok
            );
            assert_eq!(take(out), "https://site.example/x/a.mp4");

            let mut cache = std::ptr::null_mut();
            assert_eq!(
                rise_resolution_cache_open(path.as_ptr(), &mut cache),
                RiseStatus::Ok
            );
            assert_eq!(
                rise_resolution_cache_put(cache, title.as_ptr(), null, null, 180, id.as_ptr(), 10),
                RiseStatus::Ok
            );
            let mut out = RiseBuffer::empty();
            assert_eq!(
                rise_resolution_cache_get(cache, title.as_ptr(), null, null, 180, 20, &mut out),
                RiseStatus::Ok
            );
            assert_eq!(take(out), "dQw4w9WgXcQ");
            assert_eq!(
                rise_resolution_cache_put(
                    cache,
                    title.as_ptr(),
                    null,
                    null,
                    180,
                    title.as_ptr(),
                    10
                ),
                RiseStatus::InvalidArgument
            );
            rise_resolution_cache_close(cache);
        }
        let _ = std::fs::remove_dir_all(dir);
    }
}
