//! Media formats, embedded tags and container inspection.

use std::ffi::c_char;
use std::path::Path;

use rise_core::media::{self, formats, source, spherical, tags};
use serde::Serialize;

use crate::abi::{
    bytes_arg, guard, json_arg, json_buffer, str_arg, write_out, FfiError, RiseBuffer, RiseStatus,
};

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct FormatTables {
    media: &'static [&'static str],
    audio: &'static [&'static str],
    video: &'static [&'static str],
    picture: &'static [&'static str],
    subtitle: &'static [&'static str],
    midi: &'static [&'static str],
}

/// Writes the extension tables as JSON `{media, audio, video, picture, subtitle, midi}`: each a
/// sorted array of lowercase extensions with the leading dot. Shells load them once and classify paths
/// locally, so the hot path (filtering folder listings) needs no calls.
///
/// # Safety
/// `out` must be valid for writes.
#[no_mangle]
pub unsafe extern "C" fn rise_media_format_tables(out: *mut RiseBuffer) -> RiseStatus {
    guard(|| {
        let tables = FormatTables {
            media: formats::MEDIA_EXTENSIONS,
            audio: formats::AUDIO_EXTENSIONS,
            video: formats::VIDEO_EXTENSIONS,
            picture: formats::PICTURE_EXTENSIONS,
            subtitle: formats::SUBTITLE_EXTENSIONS,
            midi: formats::MIDI_EXTENSIONS,
        };
        // SAFETY: caller contract.
        unsafe { write_out(out, json_buffer(&tables)?, "out") }
    })
}

/// What a queue path is. One can be several of these.
#[repr(C)]
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct RiseMediaSource {
    /// An address on a network.
    pub stream: bool,
    pub disc: bool,
    /// Played by Apple Music's own player.
    pub apple_music: bool,
    /// Played by Spotify's own player.
    pub spotify: bool,
    pub youtube: bool,
    /// Also `youtube`.
    pub youtube_music: bool,
    /// A MIDI file, which has notes and no sound.
    pub midi: bool,
    /// The player can open it.
    pub supported: bool,
    /// What a menu may offer for it: the values of `RiseMediaAction`, added up.
    pub actions: u32,
}

/// What a menu may offer for an item.
#[repr(u32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RiseMediaAction {
    Play = 1,
    /// Play next and Add to queue.
    Queue = 2,
    /// Saved playlists hold file paths, so only files can join one.
    AddToPlaylist = 4,
    ShareInfo = 8,
    ShareLink = 16,
    ShareFile = 32,
    /// Album and artist pages.
    Details = 64,
    ShowInFolder = 128,
    Properties = 256,
    /// Open with and Convert.
    FileTools = 512,
    HideFromLibrary = 1024,
    Delete = 2048,
}

/// Writes what a queue path is, going by its look alone. Cheap enough to ask for each row of a list.
///
/// # Safety
/// `path` must be a valid string argument; `out` must be valid for writes.
#[no_mangle]
pub unsafe extern "C" fn rise_media_source(
    path: *const c_char,
    out: *mut RiseMediaSource,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let kinds = source::kinds_of(unsafe { str_arg(path, "path") }?);
        let is = |kind| kinds & kind != 0;
        let found = RiseMediaSource {
            stream: is(source::is::STREAM),
            disc: is(source::is::DISC),
            apple_music: is(source::is::APPLE_MUSIC),
            spotify: is(source::is::SPOTIFY),
            youtube: is(source::is::YOUTUBE),
            youtube_music: is(source::is::YOUTUBE_MUSIC),
            midi: is(source::is::MIDI),
            supported: is(source::is::SUPPORTED),
            actions: source::actions_for(kinds),
        };
        // SAFETY: caller contract.
        unsafe { write_out(out, found, "out") }
    })
}

/// Reads a file's tags. Writes JSON `MediaTags` to `out_tags` and, when `include_artwork` is
/// true and the file has a front cover, the encoded image bytes to `out_artwork` (otherwise an
/// empty buffer). Fails with `Metadata` when the file has no readable tags.
///
/// # Safety
/// `path` must be a valid string argument; both out pointers must be valid for writes.
#[no_mangle]
pub unsafe extern "C" fn rise_media_read_tags(
    path: *const c_char,
    include_artwork: bool,
    out_tags: *mut RiseBuffer,
    out_artwork: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let path = Path::new(unsafe { str_arg(path, "path") }?);
        if out_tags.is_null() || out_artwork.is_null() {
            return Err(FfiError::invalid("output buffers must not be null"));
        }
        let mut read = tags::read_media_tags(path, include_artwork).ok_or_else(|| {
            FfiError::new(
                RiseStatus::Metadata,
                format!("no readable tags in {}", path.display()),
            )
        })?;
        let artwork = read
            .artwork
            .take()
            .map_or_else(RiseBuffer::empty, RiseBuffer::from_vec);
        let json = json_buffer(&read)?;
        // SAFETY: both checked non-null above; caller guarantees they are writable.
        unsafe {
            out_tags.write(json);
            out_artwork.write(artwork);
        }
        Ok(())
    })
}

/// Writes tags into a file. `edit_json` is a `TagEdit` (`title`, `artist`, `album`,
/// `albumArtist`, `genre`, `trackNumber`, `trackCount`, `year`; omitted or blank fields are left
/// alone). When `artwork_len > 0` the bytes replace the front cover.
///
/// # Safety
/// String arguments must be valid; `artwork` must be valid for `artwork_len` bytes.
#[no_mangle]
pub unsafe extern "C" fn rise_media_write_tags(
    path: *const c_char,
    edit_json: *const c_char,
    artwork: *const u8,
    artwork_len: usize,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (path, edit, artwork) = unsafe {
            (
                str_arg(path, "path")?,
                json_arg::<tags::TagEdit>(edit_json, "edit_json")?,
                bytes_arg(artwork, artwork_len, "artwork")?,
            )
        };
        let artwork = (!artwork.is_empty()).then_some(artwork);
        Ok(tags::write_media_tags(Path::new(path), &edit, artwork)?)
    })
}

/// Whether a file carries 360° video metadata (spherical v1/v2 or Matroska projection).
///
/// # Safety
/// `path` must be a valid string argument; `out` must be valid for writes.
#[no_mangle]
pub unsafe extern "C" fn rise_media_is_spherical_file(
    path: *const c_char,
    out: *mut bool,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let path = unsafe { str_arg(path, "path") }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, spherical::is_spherical_file(Path::new(path)), "out") }
    })
}

/// As `rise_media_is_spherical_file`, for an in-memory container (for sources not on disk).
/// `extension` is the container's extension with the leading dot, e.g. `".mp4"`.
///
/// # Safety
/// `data` must be valid for `len` bytes; `extension` a valid string; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_media_is_spherical_bytes(
    data: *const u8,
    len: usize,
    extension: *const c_char,
    out: *mut bool,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (data, extension) = unsafe {
            (
                bytes_arg(data, len, "data")?,
                str_arg(extension, "extension")?,
            )
        };
        // SAFETY: caller contract.
        unsafe { write_out(out, spherical::is_spherical_bytes(data, extension), "out") }
    })
}

/// The width:height a video should be shown at: its decoded size with width and height swapped
/// for 90°/270° rotations, or `reported_aspect` when the size is not known yet.
#[no_mangle]
pub extern "C" fn rise_media_display_aspect(
    width: f64,
    height: f64,
    rotation_degrees: f64,
    reported_aspect: f64,
) -> f64 {
    media::display_aspect(width, height, rotation_degrees, reported_aspect)
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ffi::CString;

    fn source_of(path: &str) -> RiseMediaSource {
        let path = CString::new(path).expect("no NUL");
        let mut found = RiseMediaSource::default();
        // SAFETY: a valid string and out pointer.
        let status = unsafe { rise_media_source(path.as_ptr(), &mut found) };
        assert_eq!(status, RiseStatus::Ok);
        found
    }

    #[test]
    fn sources_and_their_actions_cross_the_abi() {
        use source::can;
        use RiseMediaAction as Action;
        for (action, bit) in [
            (Action::Play, can::PLAY),
            (Action::Queue, can::QUEUE),
            (Action::AddToPlaylist, can::ADD_TO_PLAYLIST),
            (Action::ShareInfo, can::SHARE_INFO),
            (Action::ShareLink, can::SHARE_LINK),
            (Action::ShareFile, can::SHARE_FILE),
            (Action::Details, can::DETAILS),
            (Action::ShowInFolder, can::SHOW_IN_FOLDER),
            (Action::Properties, can::PROPERTIES),
            (Action::FileTools, can::FILE_TOOLS),
            (Action::HideFromLibrary, can::HIDE_FROM_LIBRARY),
            (Action::Delete, can::DELETE),
        ] {
            assert_eq!(action as u32, bit, "{action:?}");
        }
        let video = source_of("https://music.youtube.com/watch?v=1");
        assert!(video.stream && video.youtube && video.youtube_music && video.supported);
        assert_eq!(video.actions, can::ONLINE);
        assert!(source_of("applemusic://song/1").apple_music);
        assert!(!source_of("notes.txt").supported);
    }
}
