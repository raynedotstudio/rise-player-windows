//! M3U, M3U8, PLS and XSPF playlists: reading them into openable sources and writing them back.

mod codec;
mod location;
pub mod saved;
pub mod service;

use std::fs;
use std::path::Path;

use serde::{Deserialize, Serialize};

pub use codec::{decode, encode, DecodedPlaylist};
pub use location::to_uri;

use crate::error::{CoreError, CoreResult};
use crate::media::formats::extension_of;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum PlaylistFormat {
    M3u,
    M3u8,
    Pls,
    Xspf,
}

impl PlaylistFormat {
    pub const ALL: [Self; 4] = [Self::M3u, Self::M3u8, Self::Pls, Self::Xspf];

    pub fn extension(self) -> &'static str {
        match self {
            Self::M3u => ".m3u",
            Self::M3u8 => ".m3u8",
            Self::Pls => ".pls",
            Self::Xspf => ".xspf",
        }
    }

    /// The format implied by a file's extension.
    pub fn from_path(path: &str) -> Option<Self> {
        let ext = extension_of(path);
        Self::ALL
            .into_iter()
            .find(|format| format.extension() == ext)
    }

    /// Whether this format stores a free-text description.
    pub fn has_description(self) -> bool {
        self == Self::Xspf
    }
}

/// A playlist read from disk, with every entry resolved to something the player can open.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Playlist {
    pub format: PlaylistFormat,
    /// Absolute local paths, stream URLs and disc URIs, in playlist order.
    pub entries: Vec<String>,
    pub description: Option<String>,
    /// How many written entries were dropped because they were missing or unplayable.
    pub skipped: usize,
}

fn format_of(path: &Path) -> CoreResult<PlaylistFormat> {
    PlaylistFormat::from_path(&path.to_string_lossy())
        .ok_or_else(|| CoreError::Unsupported(format!("{} is not a playlist file", path.display())))
}

/// Reads a playlist and resolves its entries against the playlist's own folder.
///
/// Fails with [`CoreError::NotFound`] when the playlist lists entries but none can be opened,
/// so the caller can explain why an apparently empty playlist did nothing.
pub fn read(path: &Path) -> CoreResult<Playlist> {
    let format = format_of(path)?;
    let bytes = fs::read(path).map_err(|e| CoreError::io(path, e))?;
    let decoded = decode(format, &String::from_utf8_lossy(&bytes))?;

    let base_dir = path.parent().unwrap_or_else(|| Path::new(""));
    let written = decoded.entries.len();
    let entries: Vec<String> = decoded
        .entries
        .iter()
        .filter_map(|entry| location::resolve(entry, base_dir))
        .collect();

    if written > 0 && entries.is_empty() {
        return Err(CoreError::NotFound(path.to_path_buf()));
    }
    Ok(Playlist {
        format,
        skipped: written - entries.len(),
        entries,
        description: decoded.description,
    })
}

/// Writes `entries` in the format implied by `path`'s extension, as UTF-8 without a BOM.
/// The file is replaced atomically, so a failed write never leaves a truncated playlist.
pub fn write(path: &Path, entries: &[String], description: Option<&str>) -> CoreResult<()> {
    let format = format_of(path)?;
    let text = encode(format, entries, description);
    write_atomic(path, text.as_bytes())
}

pub(crate) fn write_atomic(path: &Path, contents: &[u8]) -> CoreResult<()> {
    let mut tmp_name = path.file_name().unwrap_or_default().to_os_string();
    tmp_name.push(".tmp");
    let tmp = path.with_file_name(tmp_name);
    fs::write(&tmp, contents).map_err(|e| CoreError::io(&tmp, e))?;
    fs::rename(&tmp, path).map_err(|e| {
        let _ = fs::remove_file(&tmp);
        CoreError::io(path, e)
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    fn temp_dir(name: &str) -> std::path::PathBuf {
        let dir =
            std::env::temp_dir().join(format!("rise_core_playlists_{name}_{}", std::process::id()));
        let _ = fs::remove_dir_all(&dir);
        fs::create_dir_all(&dir).expect("temp dir");
        dir
    }

    #[test]
    fn format_from_extension() {
        assert_eq!(
            PlaylistFormat::from_path(r"C:\x\Mix.M3U8"),
            Some(PlaylistFormat::M3u8)
        );
        assert_eq!(PlaylistFormat::from_path("mix.txt"), None);
    }

    #[test]
    fn write_then_read_resolves_entries_and_keeps_description() {
        let dir = temp_dir("roundtrip");
        let song = dir.join("song.flac");
        fs::write(&song, b"x").expect("song");
        let song = song.canonicalize().expect("canonical");
        let song = song
            .to_string_lossy()
            .trim_start_matches(r"\\?\")
            .to_owned();

        for format in PlaylistFormat::ALL {
            let path = dir.join(format!("mix{}", format.extension()));
            let entries = vec![
                song.clone(),
                "https://example.com/live".to_owned(),
                "gone.mp3".to_owned(),
            ];
            write(&path, &entries, Some("Late night")).expect("write");

            let playlist = read(&path).expect("read");
            assert_eq!(
                playlist.entries,
                [song.clone(), "https://example.com/live".to_owned()],
                "{format:?}"
            );
            assert_eq!(playlist.skipped, 1);
            let expected = format.has_description().then(|| "Late night".to_owned());
            assert_eq!(playlist.description, expected);
        }
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn reading_a_playlist_whose_entries_are_all_missing_is_not_found() {
        let dir = temp_dir("missing");
        let path = dir.join("broken.m3u");
        fs::write(&path, "gone-1.mp3\ngone-2.mp3\n").expect("write");
        assert!(matches!(read(&path), Err(CoreError::NotFound(_))));

        let empty = dir.join("empty.m3u");
        fs::write(&empty, "#EXTM3U\n").expect("write");
        assert!(read(&empty)
            .expect("empty playlist is fine")
            .entries
            .is_empty());
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn unknown_extensions_are_unsupported() {
        assert!(matches!(
            write(Path::new("x.txt"), &[], None),
            Err(CoreError::Unsupported(_))
        ));
    }
}
