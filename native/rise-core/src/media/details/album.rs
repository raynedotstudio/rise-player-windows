//! The tags of the songs of an album, read and written together.

use std::collections::BTreeMap;
use std::path::Path;

use serde::{Deserialize, Serialize};
use serde_json::{Map, Value};

use super::{details_of, write, Details, Edit, BETWEEN};
use crate::{CoreError, CoreResult};

/// What each song has for itself.
const OF_A_SONG: [&str; 6] = ["title", "track", "durationMs", "kbps", "width", "height"];

/// Those that can have several values in one song.
const LISTS: [&str; 8] = [
    "artist",
    "albumArtist",
    "composers",
    "genres",
    "directors",
    "producers",
    "writers",
    "keywords",
];

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Album {
    /// The members of [`Details`] that every song has alike. One that differs is empty, except for
    /// the artwork, which is then the first there is.
    pub details: Map<String, Value>,
    /// The names of those that differ.
    pub mixed: Vec<String>,
    /// Every value of those that differ, the most common first.
    pub values: BTreeMap<String, Vec<Shared>>,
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

/// A value, and how many songs have it.
#[derive(Debug, PartialEq, Eq, Serialize)]
pub struct Shared {
    pub text: String,
    pub count: usize,
}

/// What to do with the separate values of a member that differs between the songs.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(default)]
pub struct ValueChange {
    /// Only for the songs that have them.
    pub replace: Vec<Replace>,
    /// For all the songs. Only a list can have more values.
    pub add: Vec<String>,
}

#[derive(Debug, Clone, Default, Deserialize)]
#[serde(default)]
pub struct Replace {
    pub from: String,
    /// Blank to take it away.
    pub to: String,
}

#[derive(Debug, Serialize)]
pub struct Failure {
    pub path: String,
    pub error: String,
}

/// A picture is not a value to choose, and stars have their own control.
fn has_values(name: &str) -> bool {
    !OF_A_SONG.contains(&name) && !["artwork", "rating", "lyrics"].contains(&name)
}

fn nothing_like(value: &Value) -> Value {
    match value {
        Value::String(_) => Value::from(""),
        Value::Number(_) => Value::from(0),
        _ => Value::Null,
    }
}

/// The separate values a song has for a member.
fn values_of(details: &Map<String, Value>, name: &str) -> Vec<String> {
    let text = match details.get(name) {
        Some(Value::String(text)) => text.clone(),
        Some(Value::Number(number)) if number.as_u64() != Some(0) => number.to_string(),
        _ => String::new(),
    };
    let parts: Vec<&str> = if LISTS.contains(&name) {
        text.split(';').map(str::trim).collect()
    } else {
        vec![text.as_str()]
    };
    let parts = parts.into_iter().filter(|part| !part.is_empty());
    parts.map(str::to_owned).collect()
}

fn changed(old: &[String], change: &ValueChange, is_list: bool) -> Vec<String> {
    let replaced = old.iter().map(|value| {
        let new = change.replace.iter().find(|r| r.from == *value);
        new.map_or(value.as_str(), |r| r.to.trim())
    });
    let added = change.add.iter().filter(|_| is_list);
    let mut all: Vec<String> = Vec::new();
    for value in replaced.chain(added.map(|value| value.trim())) {
        if !value.is_empty() && !all.iter().any(|known| known == value) {
            all.push(value.to_owned());
        }
    }
    all
}

/// Puts what becomes of a song's own values into its edit.
fn with_values(
    path: &Path,
    edit: Edit,
    values: &BTreeMap<String, ValueChange>,
) -> CoreResult<Edit> {
    if values.is_empty() {
        return Ok(edit);
    }
    let broken = |e: serde_json::Error| CoreError::InvalidArgument(e.to_string());
    let details = serde_json::to_value(details_of(path, false)?).map_err(broken)?;
    let mut edit = serde_json::to_value(edit).map_err(broken)?;
    if let (Value::Object(details), Value::Object(edit)) = (&details, &mut edit) {
        for (name, change) in values {
            let is_list = LISTS.contains(&name.as_str());
            let old = values_of(details, name);
            let new = changed(&old, change, is_list);
            if new == old || edit.get(name) != Some(&Value::Null) {
                continue;
            }
            let mut text = new.join(BETWEEN);
            // Otherwise the comma would make it two.
            if is_list && !text.contains(';') && text.contains(',') {
                text.push(';');
            }
            edit.insert(name.clone(), text.into());
        }
    }
    serde_json::from_value(edit).map_err(broken)
}

/// Reads the songs. One that cannot be read is still listed, and has no part in what they share.
pub fn read(paths: &[String]) -> Album {
    let mut shared = Map::new();
    let mut mixed: Vec<String> = Vec::new();
    let mut values: BTreeMap<String, Vec<Shared>> = BTreeMap::new();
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
        for name in details.keys().filter(|name| has_values(name)) {
            let all = values.entry(name.clone()).or_default();
            for text in values_of(&details, name) {
                match all.iter_mut().find(|known| known.text == text) {
                    Some(known) => known.count += 1,
                    None => all.push(Shared { text, count: 1 }),
                }
            }
        }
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
    values.retain(|name, _| mixed.contains(name));
    for all in values.values_mut() {
        all.sort_by_key(|value| std::cmp::Reverse(value.count));
    }
    Album {
        details: shared,
        mixed,
        values,
        songs,
    }
}

/// Writes `edit` into every song, what `values` makes of the values each has, and what `songs` has
/// for some of them. One that fails does not stop the others.
pub fn write_all(
    paths: &[String],
    edit: &Edit,
    songs: &[SongEdit],
    values: &BTreeMap<String, ValueChange>,
) -> Vec<Failure> {
    let write_one = |path: &String| -> CoreResult<()> {
        let mut edit = with_values(Path::new(path), edit.clone(), values)?;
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
        assert!(write_all(&paths, &full(), &songs, &BTreeMap::new()).is_empty());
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
        assert_eq!(write_all(&lost, &other, &[], &BTreeMap::new()).len(), 1);
    }

    #[test]
    fn values_change_only_where_they_are() {
        let folder = Folder::new("album_values");
        let paths: Vec<String> = ["1.mp3", "2.mp3"]
            .iter()
            .map(|name| folder.file(name, &mp3()).display().to_string())
            .collect();
        for (path, genres, year) in [(0, "Pop; Rock", "2001"), (1, "Pop; Jazz", "2002")] {
            let edit = Edit {
                genres: Some(genres.into()),
                year: Some(year.into()),
                ..Edit::default()
            };
            write(Path::new(&paths[path]), &edit).expect("written");
        }
        let counts = |album: &Album, name: &str| -> Vec<(String, usize)> {
            let all = album.values[name].iter();
            all.map(|v| (v.text.clone(), v.count)).collect()
        };
        let album = read(&paths);
        let of = |text: &str, count| (text.to_owned(), count);
        assert_eq!(
            counts(&album, "genres"),
            [of("Pop", 2), of("Rock", 1), of("Jazz", 1)]
        );
        assert_eq!(counts(&album, "year"), [of("2001", 1), of("2002", 1)]);
        assert!(!album.values.contains_key("album"));

        let change = serde_json::from_str(
            r#"{ "genres": { "replace": [{ "from": "Pop", "to": "" }, { "from": "Jazz", "to": "Swing" }],
                             "add": ["Folk, old"] },
                 "year": { "replace": [{ "from": "2002", "to": "" }], "add": ["1"] } }"#,
        )
        .expect("read");
        assert!(write_all(&paths, &Edit::default(), &[], &change).is_empty());
        let genres = |at: usize| super::super::read(Path::new(&paths[at])).expect("read");
        assert_eq!(genres(0).genres, "Rock; Folk, old");
        assert_eq!(genres(1).genres, "Swing; Folk, old");
        assert_eq!((genres(0).year, genres(1).year), (2001, 0));

        // A name with a comma stays one, also on its own.
        let change = serde_json::from_str(
            r#"{ "genres": { "replace": [{ "from": "Rock", "to": "" }, { "from": "Swing", "to": "" }] } }"#,
        )
        .expect("read");
        assert!(write_all(&paths, &Edit::default(), &[], &change).is_empty());
        let album = read(&paths);
        assert_eq!(album.details["genres"], "Folk, old");
        assert!(!album.mixed.contains(&"genres".to_owned()));
    }
}
