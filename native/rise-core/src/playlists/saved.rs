//! The list of the listener's playlists, which the settings hold as text: one playlist a line, of
//! its name, file, cover and description, with tabs between them. Released versions read and write
//! this, so it must not change.

use std::path::{Path, PathBuf};

use serde::{Deserialize, Serialize};

use crate::error::{CoreError, CoreResult};
use crate::files::{name_for, safe_file_name};
use crate::media::formats::extension_of;
use crate::text::same_ignoring_case;

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SavedPlaylist {
    pub name: String,
    pub file_path: String,
    /// The listener's own picture for it.
    #[serde(default)]
    pub cover_path: Option<String>,
    #[serde(default)]
    pub description: Option<String>,
}

const ESCAPES: [(&str, &str); 4] = [("%", "%25"), ("\t", "%09"), ("\r", "%0D"), ("\n", "%0A")];

fn escape(text: &str) -> String {
    let start = text.to_owned();
    ESCAPES
        .iter()
        .fold(start, |t, (plain, code)| t.replace(plain, code))
}

fn unescape(text: &str) -> String {
    let start = text.to_owned();
    let codes = ESCAPES.iter().rev();
    codes.fold(start, |t, (plain, code)| t.replace(code, plain))
}

pub fn parse(text: &str) -> Vec<SavedPlaylist> {
    let read = |line: &str| {
        let mut fields = line.split('\t').map(|field| {
            let field = unescape(field);
            (!field.is_empty()).then_some(field)
        });
        Some(SavedPlaylist {
            name: fields.next()??,
            file_path: fields.next()??,
            cover_path: fields.next().flatten(),
            description: fields.next().flatten(),
        })
    };
    text.split('\n').filter_map(read).collect()
}

pub fn format(playlists: &[SavedPlaylist]) -> String {
    let write = |playlist: &SavedPlaylist| {
        let optional = |field: &Option<String>| escape(field.as_deref().unwrap_or(""));
        let fields = [
            escape(&playlist.name),
            escape(&playlist.file_path),
            optional(&playlist.cover_path),
            optional(&playlist.description),
        ];
        fields.join("\t").trim_end_matches('\t').to_owned()
    };
    playlists.iter().map(write).collect::<Vec<_>>().join("\n")
}

/// Puts a playlist at the end, in place of the one with its file.
pub fn add(playlists: &mut Vec<SavedPlaylist>, playlist: SavedPlaylist) {
    remove(playlists, &playlist.file_path);
    playlists.push(playlist);
}

/// Changes the playlist that has the file of `playlist`, where it stands.
pub fn replace(playlists: &mut [SavedPlaylist], playlist: &SavedPlaylist) {
    let path = &playlist.file_path;
    let same = playlists
        .iter_mut()
        .filter(|p| same_ignoring_case(&p.file_path, path));
    same.for_each(|place| place.clone_from(playlist));
}

/// Takes out the playlist with this file, and gives it.
pub fn remove(playlists: &mut Vec<SavedPlaylist>, file_path: &str) -> Option<SavedPlaylist> {
    let mut removed = None;
    playlists.retain(|playlist| {
        let is_it = same_ignoring_case(&playlist.file_path, file_path);
        if is_it {
            removed = Some(playlist.clone());
        }
        !is_it
    });
    removed
}

/// A file for a new playlist of this name that is not there yet, so that a second "Party" never
/// replaces the first.
pub fn free_path(folder: &Path, name: &str) -> PathBuf {
    let name = safe_file_name(name).unwrap_or_else(|| "Playlist".to_owned());
    let mut path = folder.join(format!("{name}.m3u8"));
    let mut number = 2;
    while path.exists() {
        path = folder.join(format!("{name} ({number}).m3u8"));
        number += 1;
    }
    path
}

/// Copies a picture into `covers` as a playlist's own, and gives the copy.
pub fn copy_cover(covers: &Path, playlist: &str, picture: &Path) -> CoreResult<PathBuf> {
    let extension = match extension_of(&picture.to_string_lossy()) {
        extension if extension.is_empty() => ".jpg".to_owned(),
        extension => extension,
    };
    let name = name_for(playlist)[..16].to_uppercase();
    let cover = covers.join(name + &extension);
    std::fs::create_dir_all(covers).map_err(|e| CoreError::io(covers, e))?;
    if cover != picture {
        std::fs::copy(picture, &cover).map_err(|e| CoreError::io(picture, e))?;
    }
    Ok(cover)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn playlist(name: &str, file: &str) -> SavedPlaylist {
        SavedPlaylist {
            name: name.into(),
            file_path: file.into(),
            cover_path: None,
            description: None,
        }
    }

    #[test]
    fn the_list_is_written_as_released_versions_read_it() {
        let described = SavedPlaylist {
            description: Some("50%\tof\nit".into()),
            ..playlist("A", "a.m3u")
        };
        let covered = SavedPlaylist {
            cover_path: Some("c.png".into()),
            ..playlist("%0A", "b.m3u")
        };
        let list = [described, covered, playlist("C", "c.m3u")];
        let text = format(&list);
        assert_eq!(
            text,
            "A\ta.m3u\t\t50%25%09of%0Ait\n%250A\tb.m3u\tc.png\nC\tc.m3u"
        );
        assert_eq!(parse(&text), list);
        assert!(parse("\n\tno name\nno file\n").is_empty());
    }

    #[test]
    fn a_playlist_is_known_by_its_file() {
        let mut list = vec![playlist("A", "a.m3u"), playlist("B", "b.m3u")];
        replace(&mut list, &playlist("A2", "A.M3U"));
        assert_eq!(list[0].name, "A2");
        add(&mut list, playlist("A3", "a.m3u"));
        assert_eq!(list[1].name, "A3");
        assert_eq!(remove(&mut list, "B.m3u").expect("there").name, "B");
        assert_eq!(remove(&mut list, "B.m3u"), None);
        assert_eq!(list.len(), 1);
    }

    #[test]
    fn a_new_file_never_replaces_another() {
        let folder = std::env::temp_dir().join(format!("rise-saved-{}", std::process::id()));
        std::fs::create_dir_all(&folder).expect("folder");
        assert_eq!(free_path(&folder, "a/b?"), folder.join("a_b_.m3u8"));
        assert_eq!(free_path(&folder, " . "), folder.join("Playlist.m3u8"));
        std::fs::write(folder.join("Party.m3u8"), "").expect("write");
        std::fs::write(folder.join("Party (2).m3u8"), "").expect("write");
        assert_eq!(free_path(&folder, "Party"), folder.join("Party (3).m3u8"));

        let picture = folder.join("Mine.PNG");
        std::fs::write(&picture, "1").expect("write");
        let cover = copy_cover(&folder.join("c"), "abc", &picture).expect("copy");
        assert_eq!(cover, folder.join("c").join("BA7816BF8F01CFEA.png"));
        assert!(cover.exists());
        let _ = std::fs::remove_dir_all(&folder);
    }
}
