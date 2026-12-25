//! Converting playlist entries between their written form and something the player can open.

use std::path::{Path, PathBuf};

use url::Url;

use crate::media::formats::{classify_source, SourceKind};
use crate::media::source::{is, kinds_of};

/// The URI written into an XSPF `<location>`: streams and other URIs as given, absolute local
/// paths as percent-encoded `file://` URIs. Relative paths stay relative (valid relative URIs).
pub fn to_uri(entry: &str) -> String {
    if entry.contains("://") || plays_in_service(entry) {
        return entry.to_owned();
    }
    Url::from_file_path(entry).map_or_else(|()| entry.replace('\\', "/"), String::from)
}

/// Whether a streaming service's own player plays it.
fn plays_in_service(entry: &str) -> bool {
    kinds_of(entry) & (is::APPLE_MUSIC | is::SPOTIFY) != 0
}

/// Resolves one written entry into an openable source, or `None` when it cannot be played:
/// streams, songs of a streaming service and disc URIs pass through, `file://` URIs are decoded, relative paths are joined to
/// `base_dir`, and local files must exist with a playable extension.
pub fn resolve(entry: &str, base_dir: &Path) -> Option<String> {
    let entry = entry.trim();
    if plays_in_service(entry) {
        return Some(entry.to_owned());
    }
    match classify_source(entry) {
        Some(SourceKind::Stream | SourceKind::Disc) => return Some(entry.to_owned()),
        Some(SourceKind::File) => {}
        None => return None,
    }

    let path = if entry
        .get(..7)
        .is_some_and(|scheme| scheme.eq_ignore_ascii_case("file://"))
    {
        Url::parse(entry).ok()?.to_file_path().ok()?
    } else {
        let written = PathBuf::from(entry);
        if written.is_absolute() {
            written
        } else {
            base_dir.join(written)
        }
    };

    let path = path.canonicalize().ok().filter(|p| p.is_file())?;
    Some(display_path(&path))
}

/// Renders a canonical path the way the platform shows it (no `\\?\` prefix on Windows).
fn display_path(path: &Path) -> String {
    let text = path.to_string_lossy();
    match text.strip_prefix(r"\\?\") {
        Some(rest) if !rest.starts_with("UNC\\") => rest.to_owned(),
        Some(rest) => format!(r"\\{}", &rest[4..]),
        None => text.into_owned(),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn streams_pass_through_and_local_paths_become_encoded_file_uris() {
        assert_eq!(
            to_uri("https://example.com/a b.mp3"),
            "https://example.com/a b.mp3"
        );
        #[cfg(windows)]
        assert_eq!(
            to_uri(r"C:\My Music\Track #1.mp3"),
            "file:///C:/My%20Music/Track%20%231.mp3"
        );
        #[cfg(unix)]
        assert_eq!(
            to_uri("/my music/track #1.mp3"),
            "file:///my%20music/track%20%231.mp3"
        );
        assert_eq!(to_uri(r"relative\a.mp3"), "relative/a.mp3");
    }

    #[test]
    fn resolves_relative_entries_file_uris_and_rejects_missing_or_unplayable() {
        let dir = std::env::temp_dir().join(format!("rise_core_location_{}", std::process::id()));
        std::fs::create_dir_all(dir.join("sub dir")).expect("temp dir");
        let track = dir.join("sub dir").join("song.mp3");
        std::fs::write(&track, b"x").expect("write track");
        std::fs::write(dir.join("notes.txt"), b"x").expect("write notes");
        let expected = display_path(&track.canonicalize().expect("canonical"));

        assert_eq!(
            resolve("sub dir/song.mp3", &dir).as_deref(),
            Some(expected.as_str())
        );
        let uri = Url::from_file_path(&track).expect("file uri").to_string();
        assert_eq!(
            resolve(&uri, Path::new("/elsewhere")).as_deref(),
            Some(expected.as_str())
        );
        assert_eq!(resolve("missing.mp3", &dir), None);
        assert_eq!(resolve("notes.txt", &dir), None);
        assert_eq!(resolve("cdda://E:/2", &dir).as_deref(), Some("cdda://E:/2"));
        for song in [
            "applemusic://song/1",
            "spotify:track:4uLU6hMCjMI75M1A2tKUQC",
        ] {
            assert_eq!(resolve(song, &dir).as_deref(), Some(song));
            assert_eq!(to_uri(song), song);
        }

        let _ = std::fs::remove_dir_all(&dir);
    }
}
