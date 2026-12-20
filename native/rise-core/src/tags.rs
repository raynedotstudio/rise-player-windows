use lofty::config::{ParseOptions, WriteOptions};
use lofty::file::{AudioFile, TaggedFileExt};
use lofty::picture::{Picture, PictureType};
use lofty::probe::Probe;
use lofty::tag::{Accessor, ItemKey, Tag, TagExt};
use std::io::Cursor;
use std::path::Path;

#[derive(Debug, Clone, Default)]
pub struct MediaTags {
    pub title: Option<String>,
    pub album: Option<String>,
    pub artist: Option<String>,
    pub genre: Option<String>,
    pub year: u32,
    pub track_number: u32,
    pub duration_ms: u64,
    pub rating: Option<f64>,
    pub artwork: Option<Vec<u8>>,
    pub is_video: bool,
}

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

pub fn is_video_extension(ext: &str) -> bool {
    matches!(
        ext.to_ascii_lowercase().as_str(),
        ".mp4" | ".m4v" | ".mkv" | ".avi" | ".mov" | ".wmv" | ".webm" | ".ogv" | ".mpeg" | ".mpg" | ".3gp" | ".3g2"
    )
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
    let ext = path
        .extension()
        .and_then(|e| e.to_str())
        .map(|e| format!(".{e}"))
        .unwrap_or_default();

    let is_video = is_video_extension(&ext);

    let parse_opts = ParseOptions::new().read_cover_art(include_artwork);
    let tagged_file = Probe::open(path)
        .ok()?
        .options(parse_opts)
        .read()
        .ok()?;

    let duration_ms = tagged_file.properties().duration().as_millis() as u64;
    let tag = tagged_file.primary_tag().or_else(|| tagged_file.first_tag());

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
                    let stars = ((raw as f64 / 255.0) * 5.0 * 10.0).round() / 10.0;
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

pub struct WriteTagsInput<'a> {
    pub title: Option<&'a str>,
    pub artist: Option<&'a str>,
    pub album: Option<&'a str>,
    pub album_artist: Option<&'a str>,
    pub genre: Option<&'a str>,
    pub track_number: u32,
    pub track_count: u32,
    pub year: u32,
    pub artwork: Option<&'a [u8]>,
}

/// Writes metadata tags and optional front-cover artwork to an audio file.
pub fn write_media_tags(path: &Path, input: &WriteTagsInput<'_>) -> bool {
    let Ok(probe) = Probe::open(path) else {
        return false;
    };
    let Ok(mut tagged_file) = probe.read() else {
        return false;
    };

    let tag_type = tagged_file.primary_tag_type();
    if tagged_file.tag(tag_type).is_none() {
        tagged_file.insert_tag(Tag::new(tag_type));
    }
    let Some(tag) = tagged_file.tag_mut(tag_type) else {
        return false;
    };

    if let Some(title) = non_empty(input.title) {
        tag.set_title(title);
    }
    if let Some(artist) = non_empty(input.artist) {
        tag.set_artist(artist);
    }
    if let Some(album) = non_empty(input.album) {
        tag.set_album(album);
    }
    if let Some(album_artist) = non_empty(input.album_artist) {
        tag.insert_text(ItemKey::AlbumArtist, album_artist);
    }
    if let Some(genre) = non_empty(input.genre) {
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
    if let Some(bytes) = input.artwork.filter(|b| !b.is_empty()) {
        if let Ok(mut pic) = Picture::from_reader(&mut Cursor::new(bytes)) {
            pic.set_pic_type(PictureType::CoverFront);
            tag.push_picture(pic);
        }
    }

    tag.save_to_path(path, WriteOptions::default()).is_ok()
}
