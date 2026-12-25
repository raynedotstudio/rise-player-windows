//! Reading and writing embedded metadata (title, artist, artwork, ...) via `lofty`.

use lofty::config::{ParseOptions, WriteOptions};
use lofty::file::{AudioFile, TaggedFileExt};
use lofty::picture::{Picture, PictureType};
use lofty::probe::Probe;
use lofty::tag::{Accessor, ItemKey, Tag, TagExt};
use std::io::Cursor;
use std::path::Path;

use serde::{Deserialize, Serialize};

use super::details::{self, Details, Edit};
use super::formats::is_video_file;
use crate::error::{CoreError, CoreResult};
use crate::text::encode_base64;

/// Metadata read from a media file. Artwork is skipped by serde: it crosses the FFI boundary as
/// raw bytes, never inside JSON.
#[derive(Debug, Clone, Default, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct MediaTags {
    pub title: Option<String>,
    pub album: Option<String>,
    pub artist: Option<String>,
    pub genre: Option<String>,
    pub year: u32,
    pub track_number: u32,
    pub duration_ms: u64,
    pub rating: Option<f64>,
    #[serde(skip)]
    pub artwork: Option<Vec<u8>>,
    pub is_video: bool,
}

/// Whether `lofty` can read tags from files with this extension (lowercase, leading dot).
pub fn is_supported_tag_extension(ext: &str) -> bool {
    matches!(
        ext.to_ascii_lowercase().as_str(),
        ".aac"
            | ".aif"
            | ".aiff"
            | ".ape"
            | ".asf"
            | ".wma"
            | ".wmv"
            | ".flac"
            | ".m4a"
            | ".m4b"
            | ".m4v"
            | ".mp4"
            | ".mp3"
            | ".mpc"
            | ".mpeg"
            | ".mpg"
            | ".mp2"
            | ".mpa"
            | ".mp1"
            | ".ogg"
            | ".oga"
            | ".ogv"
            | ".opus"
            | ".spx"
            | ".wav"
            | ".w64"
            | ".wv"
            | ".3g2"
            | ".3gp"
    )
}

/// Whether a file is a video of a kind that `lofty` does not know, or takes for a sound.
fn is_only_known_here(path: &Path) -> bool {
    path.extension().is_some_and(|ext| {
        ["ogv", "mpg", "mpeg"]
            .iter()
            .any(|known| ext.eq_ignore_ascii_case(known))
    })
}

impl From<Details> for MediaTags {
    fn from(details: Details) -> Self {
        let text = |text: String| non_empty(Some(&text));
        Self {
            title: text(details.title),
            album: text(details.album),
            artist: text(details.artist),
            genre: text(details.genres),
            year: details.year,
            track_number: details.track,
            duration_ms: details.duration_ms,
            rating: details.rating,
            artwork: None,
            is_video: true,
        }
    }
}

impl TagEdit {
    /// The same edit for the properties window's writer, where an empty text removes a field.
    fn to_details(&self, artwork: Option<&[u8]>) -> Edit {
        let text = |text: &Option<String>| non_empty(text.as_deref());
        let number = |number: u32| (number > 0).then(|| number.to_string());
        Edit {
            title: text(&self.title),
            artist: text(&self.artist),
            album: text(&self.album),
            album_artist: text(&self.album_artist),
            genres: text(&self.genre),
            track: number(self.track_number),
            track_count: number(self.track_count),
            year: number(self.year),
            artwork: artwork.filter(|b| !b.is_empty()).map(encode_base64),
            ..Edit::default()
        }
    }
}

fn non_empty(value: Option<&str>) -> Option<String> {
    value
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .map(ToOwned::to_owned)
}

/// Reads metadata tags, duration, and optionally embedded front cover artwork from a media file.
/// Returns `None` if the file cannot be opened or its container/tags are corrupt/unreadable.
pub fn read_media_tags(path: &Path, include_artwork: bool) -> Option<MediaTags> {
    if is_only_known_here(path) {
        return details::read(path).ok().map(MediaTags::from);
    }
    let is_video = is_video_file(&path.to_string_lossy());

    let parse_opts = ParseOptions::new().read_cover_art(include_artwork);
    let tagged_file = Probe::open(path).ok()?.options(parse_opts).read().ok()?;

    let duration_ms = tagged_file.properties().duration().as_millis() as u64;
    let tag = tagged_file
        .primary_tag()
        .or_else(|| tagged_file.first_tag());

    let mut result = MediaTags {
        duration_ms,
        is_video,
        ..Default::default()
    };

    if let Some(tag) = tag {
        result.title = non_empty(tag.title().as_deref());
        result.album = non_empty(tag.album().as_deref());
        result.artist = non_empty(tag.artist().as_deref());
        result.genre = non_empty(tag.genre().as_deref());
        result.year = tag.date().map(|d| u32::from(d.year)).unwrap_or(0);
        result.track_number = tag.track().unwrap_or(0);

        if let Some(popm) = tag.get_string(ItemKey::Popularimeter) {
            if let Ok(raw) = popm.trim().parse::<u8>() {
                if raw > 0 {
                    let stars = ((f64::from(raw) / 255.0) * 5.0 * 10.0).round() / 10.0;
                    result.rating = Some(stars);
                }
            }
        }

        if include_artwork && !is_video {
            let pictures = tag.pictures();
            let front = pictures
                .iter()
                .find(|p| p.pic_type() == PictureType::CoverFront && !p.data().is_empty())
                .or_else(|| pictures.iter().find(|p| !p.data().is_empty()));
            if let Some(pic) = front {
                result.artwork = Some(pic.data().to_vec());
            }
        }
    }

    Some(result)
}

/// The fields to change when editing a file's metadata. `None`, blank text and zero numbers are
/// left untouched, so an edit only ever overwrites what the user actually filled in.
#[derive(Debug, Clone, Default, PartialEq, Eq, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct TagEdit {
    pub title: Option<String>,
    pub artist: Option<String>,
    pub album: Option<String>,
    pub album_artist: Option<String>,
    pub genre: Option<String>,
    pub track_number: u32,
    pub track_count: u32,
    pub year: u32,
}

/// Writes `edit` (and, when given, `artwork` as the front cover) into the file at `path`.
pub fn write_media_tags(path: &Path, edit: &TagEdit, artwork: Option<&[u8]>) -> CoreResult<()> {
    let metadata_error =
        |e: &dyn std::fmt::Display| CoreError::Metadata(format!("{}: {e}", path.display()));
    if !path.is_file() {
        return Err(CoreError::NotFound(path.to_path_buf()));
    }
    if is_only_known_here(path) {
        return details::write(path, &edit.to_details(artwork));
    }
    let mut tagged_file = Probe::open(path)
        .map_err(|e| metadata_error(&e))?
        .read()
        .map_err(|e| metadata_error(&e))?;

    let tag_type = tagged_file.primary_tag_type();
    if tagged_file.tag(tag_type).is_none() {
        tagged_file.insert_tag(Tag::new(tag_type));
    }
    let tag = tagged_file
        .tag_mut(tag_type)
        .ok_or_else(|| CoreError::Unsupported(format!("{} cannot hold tags", path.display())))?;
    let input = edit;

    if let Some(title) = non_empty(input.title.as_deref()) {
        tag.set_title(title);
    }
    if let Some(artist) = non_empty(input.artist.as_deref()) {
        tag.set_artist(artist);
    }
    if let Some(album) = non_empty(input.album.as_deref()) {
        tag.set_album(album);
    }
    if let Some(album_artist) = non_empty(input.album_artist.as_deref()) {
        tag.insert_text(ItemKey::AlbumArtist, album_artist);
    }
    if let Some(genre) = non_empty(input.genre.as_deref()) {
        tag.set_genre(genre);
    }
    if input.track_number > 0 {
        tag.set_track(input.track_number);
    }
    if input.track_count > 0 {
        tag.set_track_total(input.track_count);
    }
    if input.year > 0 {
        tag.insert_text(ItemKey::RecordingDate, input.year.to_string());
    }
    if let Some(bytes) = artwork.filter(|b| !b.is_empty()) {
        if let Ok(mut pic) = Picture::from_reader(&mut Cursor::new(bytes)) {
            pic.set_pic_type(PictureType::CoverFront);
            // Replace, never stack: re-saving artwork must not accumulate duplicate covers.
            tag.remove_picture_type(PictureType::CoverFront);
            tag.push_picture(pic);
        }
    }

    tag.save_to_path(path, WriteOptions::default())
        .map_err(|e| metadata_error(&e))
}

#[cfg(test)]
mod tests {
    use super::*;

    /// A minimal valid MPEG-1 Layer III stream (20 silent frames).
    fn write_mp3(path: &Path) {
        let mut frame = [0u8; 417];
        frame[..4].copy_from_slice(&[0xFF, 0xFB, 0x90, 0x00]);
        std::fs::write(path, frame.repeat(20)).expect("write mp3");
    }

    /// A 1x1 PNG, the smallest artwork lofty will accept.
    const PNG: &[u8] = &[
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44,
        0x52, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x08, 0x06, 0x00, 0x00, 0x00, 0x1F,
        0x15, 0xC4, 0x89, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x44, 0x41, 0x54, 0x78, 0x9C, 0x63, 0x00,
        0x01, 0x00, 0x00, 0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00, 0x00, 0x00, 0x00, 0x49,
        0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82,
    ];

    #[test]
    fn write_then_read_round_trips_and_replaces_artwork() {
        let dir = std::env::temp_dir().join(format!("rise_core_tags_{}", std::process::id()));
        std::fs::create_dir_all(&dir).expect("dir");
        let mp3 = dir.join("track.mp3");
        write_mp3(&mp3);

        let edit = TagEdit {
            title: Some("Track One".into()),
            artist: Some("Rise Artist".into()),
            album: Some("Rise Album".into()),
            album_artist: Some("Rise Album Artist".into()),
            genre: Some("Electronic".into()),
            track_number: 1,
            track_count: 10,
            year: 2026,
        };
        write_media_tags(&mp3, &edit, Some(PNG)).expect("first write");
        write_media_tags(&mp3, &TagEdit::default(), Some(PNG)).expect("second write");

        let tags = read_media_tags(&mp3, true).expect("readable");
        assert_eq!(
            tags.title.as_deref(),
            Some("Track One"),
            "blank edits leave fields alone"
        );
        assert_eq!(tags.artist.as_deref(), Some("Rise Artist"));
        assert_eq!(tags.album.as_deref(), Some("Rise Album"));
        assert_eq!(tags.genre.as_deref(), Some("Electronic"));
        assert_eq!((tags.track_number, tags.year), (1, 2026));
        assert_eq!(tags.artwork.as_deref(), Some(PNG));

        let tagged = Probe::open(&mp3)
            .and_then(lofty::probe::Probe::read)
            .expect("probe");
        let covers = tagged.primary_tag().map_or(0, |t| t.pictures().len());
        assert_eq!(covers, 1, "re-saving artwork must not stack covers");

        let missing = write_media_tags(&dir.join("missing.mp3"), &edit, None);
        assert!(matches!(missing, Err(CoreError::NotFound(_))));
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn a_film_of_another_kind_is_written_and_read() {
        let folder = std::env::temp_dir().join(format!("rise_core_film_{}", std::process::id()));
        std::fs::create_dir_all(&folder).expect("dir");
        let film = folder.join("Film.MPG");
        std::fs::write(&film, [&[0, 0, 1, 0xBA][..], &[0x55; 200]].concat()).expect("film");
        let edit = TagEdit {
            title: Some("Film".into()),
            year: 1999,
            ..TagEdit::default()
        };
        write_media_tags(&film, &edit, Some(PNG)).expect("write");
        write_media_tags(&film, &TagEdit::default(), None).expect("nothing to write");
        let tags = read_media_tags(&film, true).expect("readable");
        assert_eq!((tags.title.as_deref(), tags.year), (Some("Film"), 1999));
        assert!(tags.is_video);
        let _ = std::fs::remove_dir_all(&folder);
    }
}
