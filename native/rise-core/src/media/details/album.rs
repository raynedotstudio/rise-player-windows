//! The tags of the songs of an album, read and written together.

use std::path::Path;

use serde::{Deserialize, Serialize};
use serde_json::{Map, Value};

use super::{details_of, write, Details, Edit};
use crate::CoreResult;

/// What each song has for itself.
const OF_A_SONG: [&str; 6] = ["title", "track", "durationMs", "kbps", "width", "height"];

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Album {
    /// The members of [`Details`] that every song has alike. One that differs is empty, except for
    /// the artwork, which is then the first there is.
    pub details: Map<String, Value>,
    /// The names of those that differ.
    pub mixed: Vec<String>,
    pub songs: Vec<Song>,
}

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Song {
    pub path: String,
    /// Whether its tags could be read.
    pub is_known: bool,
    pub title: String,
    pub track: u32,
    pub disc: u32,
    pub duration_ms: u64,
    pub kbps: u32,
}

/// What to change in one song. It goes before what is changed in all of them.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct SongEdit {
    pub path: String,
    pub title: Option<String>,
    pub track: Option<String>,
    pub disc: Option<String>,
}

#[derive(Debug, Serialize)]
pub struct Failure {
    pub path: String,
    pub error: String,
}

fn nothing_like(value: &Value) -> Value {
    match value {
        Value::String(_) => Value::from(""),
        Value::Number(_) => Value::from(0),
        _ => Value::Null,
    }
}

/// Reads the songs. One that cannot be read is still listed, and has no part in what they share.
pub fn read(paths: &[String]) -> Album {
    let mut shared = Map::new();
    let mut mixed: Vec<String> = Vec::new();
    let mut songs = Vec::with_capacity(paths.len());
    for path in paths {
        let details = details_of(Path::new(path), true);
        let known = details.as_ref().ok();
        songs.push(Song {
            path: path.clone(),
            is_known: known.is_some(),
            title: known.map(|d| d.title.clone()).unwrap_or_default(),
            track: known.map_or(0, |d| d.track),
            disc: known.map_or(0, |d| d.disc),
            duration_ms: known.map_or(0, |d| d.duration_ms),
            kbps: known.map_or(0, |d| d.kbps),
        });
        let Some(Ok(Value::Object(details))) = known.map(serde_json::to_value::<&Details>) else {
            continue;
        };
        if shared.is_empty() {
            shared = details;
            shared.retain(|name, _| !OF_A_SONG.contains(&name.as_str()));
            continue;
        }
        for (name, value) in &mut shared {
            let other = details.get(name).unwrap_or(&Value::Null);
            if name == "artwork" && value.is_null() {
                value.clone_from(other);
            } else if value == other || mixed.contains(name) {
                continue;
            } else if name != "artwork" {
                *value = nothing_like(value);
            }
            if !(name == "artwork" && value.is_null()) {
                mixed.push(name.clone());
            }
        }
    }
    Album {
        details: shared,
        mixed,
        songs,
    }
}

/// Writes `edit` into every song, and what `songs` has for some of them. One that fails does not
/// stop the others.
pub fn write_all(paths: &[String], edit: &Edit, songs: &[SongEdit]) -> Vec<Failure> {
    let write_one = |path: &String| -> CoreResult<()> {
        let mut edit = edit.clone();
        if let Some(song) = songs.iter().find(|song| song.path == *path) {
            edit.title = song.title.clone().or(edit.title);
            edit.track = song.track.clone().or(edit.track);
            edit.disc = song.disc.clone().or(edit.disc);
        }
        write(Path::new(path), &edit)
    };
    let failure = |path: &String| {
        let error = write_one(path).err()?;
        Some(Failure {
            path: path.clone(),
            error: error.to_string(),
        })
    };
    paths.iter().filter_map(failure).collect()
}

#[cfg(test)]
mod tests {
    use super::super::tests::{full, mp3, Folder};
    use super::*;

    #[test]
    fn an_album_shares_what_its_songs_have_alike() {
        let folder = Folder::new("album");
        let paths: Vec<String> = ["1.mp3", "2.mp3"]
            .iter()
            .map(|name| folder.file(name, &mp3()).display().to_string())
            .collect();
        let songs = [SongEdit {
            path: paths[1].clone(),
            title: Some("Second".into()),
            track: Some("4".into()),
            ..SongEdit::default()
        }];
        assert!(write_all(&paths, &full(), &songs).is_empty());
        let album = read(&paths);
        assert_eq!(album.details["album"], "Album");
        assert_eq!(album.details["year"], 1997);
        assert_eq!(album.mixed, Vec::<String>::new());
        assert_eq!(album.songs[0].title, "Title");
        assert_eq!(album.songs[1].title, "Second");
        assert_eq!((album.songs[0].track, album.songs[1].track), (3, 4));

        let other = Edit {
            genres: Some("Pop".into()),
            year: Some("2001".into()),
            artwork: Some(String::new()),
            ..Edit::default()
        };
        write(Path::new(&paths[0]), &other).expect("written");
        let album = read(&paths);
        assert_eq!(album.mixed.len(), 3, "{:?}", album.mixed);
        assert_eq!(album.details["genres"], "");
        assert_eq!(album.details["year"], 0);
        assert!(album.details["artwork"].is_string());

        let lost = vec![paths[0].clone(), "missing.mp3".to_owned()];
        assert!(!read(&lost).songs[1].is_known);
        assert_eq!(write_all(&lost, &other, &[]).len(), 1);
    }
}
