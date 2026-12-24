//! What the player can open: file extensions by media kind, and source classification
//! (local file, network stream, optical disc). The single source of truth for every platform.

use crate::error::{CoreError, CoreResult};
use crate::text::case_key;

/// Every container/codec extension the player opens, lowercase with a leading dot.
pub const MEDIA_EXTENSIONS: &[&str] = &[
    ".3g2", ".3gp", ".aac", ".ac3", ".aif", ".aiff", ".alac", ".amr", ".ape", ".asf", ".au",
    ".avchd", ".avi", ".divx", ".drc", ".dts", ".dv", ".eac3", ".flac", ".flv", ".h261", ".h263",
    ".h264", ".iso", ".it", ".kar", ".m1v", ".m2t", ".m2ts", ".m2v", ".m4a", ".m4v", ".mid",
    ".midi", ".mjpeg", ".mjpg", ".mka", ".mkv", ".mlp", ".mod", ".mov", ".mp1", ".mp2", ".mp3",
    ".mp4", ".mpa", ".mpc", ".mpeg", ".mpg", ".mts", ".mxf", ".oga", ".ogg", ".ogm", ".ogv",
    ".opus", ".qt", ".ra", ".ram", ".rm", ".rmi", ".rmvb", ".s3m", ".snd", ".spx", ".tak", ".thd",
    ".ts", ".tta", ".vob", ".voc", ".w64", ".wav", ".webm", ".wma", ".wmv", ".wv", ".xm",
];

/// The audio-only subset of [`MEDIA_EXTENSIONS`].
pub const AUDIO_EXTENSIONS: &[&str] = &[
    ".aac", ".ac3", ".aif", ".aiff", ".alac", ".amr", ".ape", ".au", ".dts", ".eac3", ".flac",
    ".m4a", ".mka", ".mp1", ".mp2", ".mp3", ".mpa", ".mpc", ".oga", ".ogg", ".opus", ".ra", ".ram",
    ".spx", ".tak", ".thd", ".tta", ".w64", ".wav", ".wma", ".wv",
];

/// Extensions treated as video when grouping a library.
pub const VIDEO_EXTENSIONS: &[&str] = &[
    ".3g2", ".3gp", ".avi", ".flv", ".m4v", ".mkv", ".mov", ".mp4", ".mpeg", ".mpg", ".ogv", ".ts",
    ".webm", ".wmv",
];

/// Extensions that mean moving pictures when a file is opened. Wider than [`VIDEO_EXTENSIONS`], which
/// groups a library.
const PICTURE_EXTENSIONS: &[&str] = &[
    ".3g2", ".3gp", ".asf", ".avchd", ".avi", ".divx", ".dv", ".flv", ".h261", ".h263", ".h264",
    ".m1v", ".m2t", ".m2ts", ".m2v", ".m4v", ".mjpeg", ".mjpg", ".mkv", ".mov", ".mp4", ".mpeg",
    ".mpg", ".mts", ".mxf", ".ogm", ".ogv", ".qt", ".rm", ".rmvb", ".ts", ".vob", ".webm", ".wmv",
];

/// Standalone subtitle files that can be loaded alongside a video.
pub const SUBTITLE_EXTENSIONS: &[&str] = &[
    ".aqt", ".ass", ".dvbsub", ".gsub", ".idx", ".jss", ".mpl", ".pjs", ".psb", ".sami", ".smi",
    ".srt", ".ssa", ".stl", ".sub", ".sup", ".usf", ".vtt",
];

/// Extensions the platform's MIDI backend plays instead of the main engine.
pub const MIDI_EXTENSIONS: &[&str] = &[".kar", ".mid", ".midi", ".rmi"];

const STREAM_SCHEMES: &[&str] = &["http", "https", "rtsp", "rtmp", "rtmps"];
const DISC_SCHEMES: &[&str] = &["cdda", "dvd", "dvdnav", "bd"];

/// Where a media source lives, which decides how it is opened.
#[derive(Debug, Clone, Copy, PartialEq, Eq, serde::Serialize)]
#[serde(rename_all = "camelCase")]
pub enum SourceKind {
    /// A local file path (or `file://` URI).
    File,
    /// An http(s)/rtsp/rtmp(s) URL with a host.
    Stream,
    /// An optical disc URI such as `cdda://` or `bd://`.
    Disc,
}

/// Returns the lowercase extension of `path` including the leading dot, or `""` when there is none.
pub fn extension_of(path: &str) -> String {
    let file_name = path.rsplit(['/', '\\']).next().unwrap_or(path);
    match file_name.rfind('.') {
        Some(dot) if dot > 0 => file_name[dot..].to_ascii_lowercase(),
        _ => String::new(),
    }
}

fn has_extension_in(path: &str, set: &[&str]) -> bool {
    let ext = extension_of(path);
    !ext.is_empty() && set.contains(&ext.as_str())
}

pub fn is_media_file(path: &str) -> bool {
    has_extension_in(path, MEDIA_EXTENSIONS)
}

pub fn is_audio_file(path: &str) -> bool {
    has_extension_in(path, AUDIO_EXTENSIONS)
}

pub fn is_video_file(path: &str) -> bool {
    has_extension_in(path, VIDEO_EXTENSIONS)
}

pub fn is_subtitle_file(path: &str) -> bool {
    has_extension_in(path, SUBTITLE_EXTENSIONS)
}

/// Whether opening `path` is expected to show moving pictures.
pub fn is_picture_file(path: &str) -> bool {
    has_extension_in(path, PICTURE_EXTENSIONS)
}

/// Whether `source` is a song in a file of its own, which the main engine plays and no picture
/// goes with: not a stream, a disc or its image, a video or MIDI.
pub fn is_local_song(source: &str) -> bool {
    scheme_of(source).is_none()
        && std::path::Path::new(source).is_absolute()
        && is_media_file(source)
        && !is_picture_file(source)
        && !has_extension_in(source, MIDI_EXTENSIONS)
        && !has_extension_in(source, &[".iso"])
}

/// Splits `scheme://rest`, accepting only RFC 3986 scheme characters.
fn scheme_of(source: &str) -> Option<(&str, &str)> {
    let (scheme, rest) = source.split_once("://")?;
    let valid = scheme.starts_with(|c: char| c.is_ascii_alphabetic())
        && scheme
            .chars()
            .all(|c| c.is_ascii_alphanumeric() || matches!(c, '+' | '-' | '.'));
    valid.then_some((scheme, rest))
}

/// Classifies a source string. Returns `None` for local files whose extension is not playable.
pub fn classify_source(source: &str) -> Option<SourceKind> {
    let source = source.trim();
    if let Some((scheme, rest)) = scheme_of(source) {
        let scheme = scheme.to_ascii_lowercase();
        if STREAM_SCHEMES.contains(&scheme.as_str()) {
            let host = rest.split(['/', '?', '#']).next().unwrap_or_default();
            let host = host.rsplit('@').next().unwrap_or_default();
            return (!host.is_empty()).then_some(SourceKind::Stream);
        }
        if DISC_SCHEMES.contains(&scheme.as_str()) {
            return Some(SourceKind::Disc);
        }
        if scheme != "file" {
            return None;
        }
    }
    is_media_file(source).then_some(SourceKind::File)
}

/// Whether the player can open `source` at all.
pub fn is_supported_source(source: &str) -> bool {
    classify_source(source).is_some()
}

/// Whether `source` is a local MIDI file (played by the platform MIDI backend).
pub fn is_midi_source(source: &str) -> bool {
    classify_source(source) == Some(SourceKind::File) && has_extension_in(source, MIDI_EXTENSIONS)
}

/// The files in `folder` the player opens, by name. Folders inside it are not looked into.
pub fn media_files_in(folder: &std::path::Path) -> CoreResult<Vec<String>> {
    let entries = std::fs::read_dir(folder).map_err(|e| CoreError::io(folder, e))?;
    let mut files: Vec<(String, String)> = entries
        .filter_map(Result::ok)
        .filter(|entry| !entry.file_type().is_ok_and(|kind| kind.is_dir()))
        .filter_map(|entry| {
            let name = case_key(&entry.file_name().to_string_lossy());
            let path = entry.path().to_string_lossy().into_owned();
            is_media_file(&path).then_some((name, path))
        })
        .collect();
    files.sort();
    Ok(files.into_iter().map(|(_, path)| path).collect())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn extension_is_lowercased_and_ignores_directories_and_dotfiles() {
        assert_eq!(extension_of(r"C:\Music\Album.v2\Track.FLAC"), ".flac");
        assert_eq!(extension_of("/home/me/.hidden"), "");
        assert_eq!(extension_of("no_extension"), "");
    }

    #[test]
    fn extension_lists_are_sorted_lowercase_and_consistent() {
        for list in [
            MEDIA_EXTENSIONS,
            PICTURE_EXTENSIONS,
            AUDIO_EXTENSIONS,
            VIDEO_EXTENSIONS,
            SUBTITLE_EXTENSIONS,
            MIDI_EXTENSIONS,
        ] {
            assert!(
                list.windows(2).all(|w| w[0] < w[1]),
                "list must be sorted and unique: {list:?}"
            );
            assert!(list
                .iter()
                .all(|e| e.starts_with('.') && *e == e.to_ascii_lowercase()));
        }
        for subset in [
            AUDIO_EXTENSIONS,
            VIDEO_EXTENSIONS,
            PICTURE_EXTENSIONS,
            MIDI_EXTENSIONS,
        ] {
            assert!(
                subset.iter().all(|e| MEDIA_EXTENSIONS.contains(e)),
                "{subset:?} must be playable"
            );
        }
    }

    #[test]
    fn classifies_sources() {
        assert_eq!(
            classify_source("https://example.com/live.m3u8"),
            Some(SourceKind::Stream)
        );
        assert_eq!(
            classify_source("RTSP://cam.local/feed"),
            Some(SourceKind::Stream)
        );
        assert_eq!(classify_source("https:///no-host"), None);
        assert_eq!(classify_source("cdda://E:/3"), Some(SourceKind::Disc));
        assert_eq!(
            classify_source(r"D:\Films\Movie.MKV"),
            Some(SourceKind::File)
        );
        assert_eq!(
            classify_source("file:///D:/Films/Movie.mkv"),
            Some(SourceKind::File)
        );
        assert_eq!(classify_source(r"D:\Docs\notes.txt"), None);
        assert_eq!(classify_source("ftp://example.com/song.mp3"), None);
    }

    #[test]
    fn a_local_song_is_a_file_with_only_sound() {
        let song = std::env::temp_dir().join("song.flac");
        let named = |name: &str| song.with_file_name(name).display().to_string();
        assert!(is_local_song(&named("song.FLAC")));
        for other in ["film.asf", "tune.mid", "disc.iso", "notes.txt"] {
            assert!(!is_local_song(&named(other)), "{other}");
        }
        assert!(!is_local_song("https://example.com/song.mp3"));
        assert!(!is_local_song("cdda://E:/3"));
        assert!(!is_local_song("song.mp3"));
    }

    #[test]
    fn a_folder_lists_its_media_by_name() {
        let folder = std::env::temp_dir().join(format!("rise-folder-{}", std::process::id()));
        std::fs::create_dir_all(folder.join("more.mp3")).expect("folder");
        for name in ["b.mp3", "A.flac", "notes.txt"] {
            std::fs::write(folder.join(name), "").expect("file");
        }
        let files = media_files_in(&folder).expect("list");
        let expected = ["A.flac", "b.mp3"].map(|n| folder.join(n).to_string_lossy().into_owned());
        assert_eq!(files, expected);
        let _ = std::fs::remove_dir_all(&folder);
        assert!(media_files_in(&folder).is_err());
    }

    #[test]
    fn midi_only_for_local_files() {
        assert!(is_midi_source(r"C:\Songs\tune.MID"));
        assert!(!is_midi_source("https://example.com/tune.mid"));
    }
}
