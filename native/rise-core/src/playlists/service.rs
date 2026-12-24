//! The listener's playlists: the list of them in the settings, and what is done with their files.

use std::collections::HashMap;
use std::path::{Path, PathBuf};
use std::sync::Mutex;

use serde::{Deserialize, Serialize};
use serde_json::Value;

use super::saved::{self, SavedPlaylist};
use super::{read, write, Playlist, PlaylistFormat};
use crate::error::{CoreError, CoreResult};
use crate::library::service::Library;
use crate::settings::Store;
use crate::tasks::lock;
use crate::text::same_ignoring_case;

const KEY: &str = "Library.SavedPlaylists";

/// Held while a file is changed, so that two changes at once do not lose one of them.
static CHANGING: Mutex<()> = Mutex::new(());

/// The saved playlists of one settings file.
#[derive(Debug)]
pub struct Playlists<'a> {
    settings: &'a Mutex<Store>,
    folder: PathBuf,
}

/// What a new playlist is made of.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct NewPlaylist {
    pub name: String,
    pub description: Option<String>,
    /// A picture to copy as its cover.
    pub cover_path: Option<String>,
}

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Created {
    pub playlist: SavedPlaylist,
    /// Why the cover could not be copied. The playlist is there without it.
    pub cover_problem: Option<String>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Summary {
    pub playlist: SavedPlaylist,
    pub track_count: usize,
    /// Of the tracks that are in the library.
    pub duration_ms: i64,
    /// Why the file could not be read.
    pub problem: Option<String>,
}

/// Reads a playlist's file, with reasons a listener can be shown.
fn open(path: &str) -> CoreResult<Playlist> {
    let path = Path::new(path);
    read(path).map_err(|error| match error {
        CoreError::NotFound(_) if path.exists() => {
            CoreError::Refused("None of the tracks in this playlist could be found.".into())
        }
        other => in_words(other),
    })
}

fn in_words(error: CoreError) -> CoreError {
    match error {
        CoreError::Unsupported(_) => CoreError::Refused("Unsupported playlist format.".into()),
        other => other,
    }
}

fn save(path: &str, entries: &[String], description: Option<&str>) -> CoreResult<()> {
    write(Path::new(path), entries, description).map_err(in_words)
}

fn filled(text: Option<&str>) -> Option<&str> {
    text.map(str::trim).filter(|text| !text.is_empty())
}

impl<'a> Playlists<'a> {
    /// `folder` is where playlists made in the app are kept, and their covers.
    pub fn new(settings: &'a Mutex<Store>, folder: impl Into<PathBuf>) -> Self {
        Self {
            settings,
            folder: folder.into(),
        }
    }

    fn covers(&self) -> PathBuf {
        self.folder.join(".covers")
    }

    pub fn all(&self) -> Vec<SavedPlaylist> {
        saved::parse(lock(self.settings).get(KEY).as_str().unwrap_or(""))
    }

    fn change<T>(&self, change: impl FnOnce(&mut Vec<SavedPlaylist>) -> T) -> CoreResult<T> {
        let mut settings = lock(self.settings);
        let mut list = saved::parse(settings.get(KEY).as_str().unwrap_or(""));
        let answer = change(&mut list);
        if list.is_empty() {
            settings.remove(KEY)?;
        } else {
            settings.set(KEY, &Value::from(saved::format(&list)))?;
        }
        Ok(answer)
    }

    /// Makes a playlist with a file of its own.
    pub fn create(&self, new: NewPlaylist, entries: &[String]) -> CoreResult<Created> {
        let playlist = {
            let _changing = lock(&CHANGING);
            std::fs::create_dir_all(&self.folder).map_err(|e| CoreError::io(&self.folder, e))?;
            let path = saved::free_path(&self.folder, &new.name);
            let path = path.to_string_lossy().into_owned();
            save(&path, entries, None)?;
            SavedPlaylist {
                name: new.name,
                file_path: path,
                cover_path: None,
                description: filled(new.description.as_deref()).map(str::to_owned),
            }
        };
        self.change(|list| saved::add(list, playlist.clone()))?;
        // Last, and on its own: a picture that cannot be copied does not cost the listener the
        // playlist.
        let covered = match filled(new.cover_path.as_deref()) {
            Some(picture) => self.set_cover(&playlist, Some(picture)),
            None => Ok(playlist.clone()),
        };
        Ok(match covered {
            Ok(playlist) => Created {
                playlist,
                cover_problem: None,
            },
            Err(error) => Created {
                playlist,
                cover_problem: Some(error.to_string()),
            },
        })
    }

    /// Adds somebody's playlist file, which stays where it is; `None` for one without tracks.
    pub fn import(&self, path: &str) -> CoreResult<Option<SavedPlaylist>> {
        let file = open(path)?;
        if file.entries.is_empty() {
            return Ok(None);
        }
        let name = Path::new(path).file_stem().unwrap_or_default();
        let playlist = SavedPlaylist {
            name: name.to_string_lossy().into_owned(),
            file_path: path.to_owned(),
            cover_path: None,
            description: file.description,
        };
        self.change(|list| saved::add(list, playlist.clone()))?;
        Ok(Some(playlist))
    }

    /// Only the name in the list: the file keeps its own.
    pub fn rename(&self, path: &str, name: &str) -> CoreResult<()> {
        self.change(|list| {
            let named = list.iter_mut();
            named
                .filter(|p| same_ignoring_case(&p.file_path, path))
                .for_each(|p| name.clone_into(&mut p.name));
        })
    }

    /// Takes a playlist out of the list. Its file stays; the copy of its cover goes.
    pub fn remove(&self, path: &str) -> CoreResult<()> {
        let removed = self.change(|list| saved::remove(list, path))?;
        if let Some(cover) = removed.and_then(|playlist| playlist.cover_path) {
            self.drop_cover(&cover);
        }
        Ok(())
    }

    /// Gives a playlist a copy of `picture` as its cover, or with none of those the usual one.
    pub fn set_cover(
        &self,
        playlist: &SavedPlaylist,
        picture: Option<&str>,
    ) -> CoreResult<SavedPlaylist> {
        let picture = filled(picture).map(Path::new).filter(|p| p.is_file());
        let cover = match picture {
            Some(picture) => {
                let copy = saved::copy_cover(&self.covers(), &playlist.file_path, picture)?;
                Some(copy.to_string_lossy().into_owned())
            }
            None => None,
        };
        let updated = SavedPlaylist {
            cover_path: cover,
            ..playlist.clone()
        };
        self.change(|list| saved::replace(list, &updated))?;
        if let Some(old) = &playlist.cover_path {
            let new = updated.cover_path.as_deref().unwrap_or("");
            if !same_ignoring_case(old, new) {
                self.drop_cover(old);
            }
        }
        Ok(updated)
    }

    /// Deletes a cover, when it is a copy made here. One that stays is of no consequence.
    fn drop_cover(&self, cover: &str) {
        let cover = Path::new(cover);
        if cover.parent() == Some(self.covers().as_path()) {
            let _ = std::fs::remove_file(cover);
        }
    }

    /// Also in the file, when it is of a kind that has a description.
    pub fn set_description(
        &self,
        playlist: &SavedPlaylist,
        description: Option<&str>,
    ) -> CoreResult<SavedPlaylist> {
        let updated = SavedPlaylist {
            description: filled(description).map(str::to_owned),
            ..playlist.clone()
        };
        self.change(|list| saved::replace(list, &updated))?;
        let format = PlaylistFormat::from_path(&updated.file_path);
        if format.is_some_and(PlaylistFormat::has_description) {
            edit(&updated, |_| {})?;
        }
        Ok(updated)
    }

    /// How long each playlist is, by the running times `library` knows.
    pub fn summaries(&self, library: Option<&Library>) -> CoreResult<Vec<Summary>> {
        let playlists = self.all();
        if playlists.is_empty() {
            return Ok(Vec::new());
        }
        let items = library.map_or_else(|| Ok(Vec::new()), Library::all_items)?;
        let durations: HashMap<String, i64> = items
            .iter()
            .map(|item| (item.path.to_lowercase(), item.duration_ms))
            .collect();
        let summary = |playlist: SavedPlaylist| {
            let (entries, problem) = match open(&playlist.file_path) {
                Ok(file) => (file.entries, None),
                Err(error) => (Vec::new(), Some(error.to_string())),
            };
            let known = entries.iter().map(|path| path.to_lowercase());
            Summary {
                track_count: entries.len(),
                duration_ms: known.filter_map(|path| durations.get(&path)).sum(),
                playlist,
                problem,
            }
        };
        Ok(playlists.into_iter().map(summary).collect())
    }
}

/// The tracks of a playlist, as paths and addresses that can be opened.
pub fn entries(playlist: &SavedPlaylist) -> CoreResult<Vec<String>> {
    Ok(open(&playlist.file_path)?.entries)
}

fn edit(playlist: &SavedPlaylist, edit: impl FnOnce(&mut Vec<String>)) -> CoreResult<()> {
    let _changing = lock(&CHANGING);
    let mut entries = entries(playlist)?;
    edit(&mut entries);
    let description = playlist.description.as_deref();
    save(&playlist.file_path, &entries, description)
}

/// Adds tracks at the end, but for those it has.
pub fn append(playlist: &SavedPlaylist, tracks: Vec<String>) -> CoreResult<()> {
    edit(playlist, |entries| {
        let had = entries.len();
        for track in tracks {
            let is_there = |entry: &String| same_ignoring_case(entry, &track);
            if !entries[..had].iter().any(is_there) {
                entries.push(track);
            }
        }
    })
}

/// Changes a track's place with the one `offset` places on; nothing when there is none.
pub fn move_entry(playlist: &SavedPlaylist, index: usize, offset: isize) -> CoreResult<()> {
    edit(playlist, |entries| {
        if let Some(target) = index.checked_add_signed(offset) {
            if index < entries.len() && target < entries.len() {
                entries.swap(index, target);
            }
        }
    })
}

pub fn remove_entry(playlist: &SavedPlaylist, index: usize) -> CoreResult<()> {
    edit(playlist, |entries| {
        if index < entries.len() {
            entries.remove(index);
        }
    })
}

/// Writes tracks to a new file, whose extension says of what kind.
pub fn export(entries: &[String], path: &str, description: Option<&str>) -> CoreResult<()> {
    save(path, entries, description)
}

#[cfg(test)]
mod tests {
    use super::*;

    struct Stage {
        folder: PathBuf,
        settings: Mutex<Store>,
    }

    impl Stage {
        fn new(name: &str) -> Self {
            let folder =
                std::env::temp_dir().join(format!("rise-playlists-{name}-{}", std::process::id()));
            let _ = std::fs::remove_dir_all(&folder);
            std::fs::create_dir_all(&folder).expect("folder");
            let (store, _) = Store::open(&folder.join("settings.json")).expect("settings");
            Self {
                folder,
                settings: Mutex::new(store),
            }
        }

        fn playlists(&self) -> Playlists<'_> {
            Playlists::new(&self.settings, self.folder.join("Playlists"))
        }

        fn file(&self, name: &str) -> String {
            let path = self.folder.join(name);
            std::fs::write(&path, name).expect("write");
            path.to_string_lossy().into_owned()
        }
    }

    impl Drop for Stage {
        fn drop(&mut self) {
            let _ = std::fs::remove_dir_all(&self.folder);
        }
    }

    fn new(name: &str) -> NewPlaylist {
        NewPlaylist {
            name: name.into(),
            ..NewPlaylist::default()
        }
    }

    #[test]
    fn a_playlist_is_made_edited_and_taken_out() {
        let stage = Stage::new("edit");
        let (a, b, c) = (
            stage.file("a.mp3"),
            stage.file("b.mp3"),
            stage.file("c.mp3"),
        );
        let playlists = stage.playlists();
        let tracks = [a.clone(), b.clone()];
        let made = playlists.create(new("Mine"), &tracks).expect("made");
        let mine = made.playlist;
        assert_eq!(
            (made.cover_problem, playlists.all()),
            (None, vec![mine.clone()])
        );

        append(&mine, vec![b.to_uppercase(), c.clone()]).expect("added");
        assert_eq!(entries(&mine).expect("read"), [&*a, &*b, &*c]);
        move_entry(&mine, 0, 1).expect("moved");
        move_entry(&mine, 0, -1).expect("nowhere to go");
        move_entry(&mine, 2, 1).expect("nowhere to go");
        assert_eq!(entries(&mine).expect("read"), [&*b, &*a, &*c]);
        remove_entry(&mine, 1).expect("removed");
        remove_entry(&mine, 9).expect("not there");
        assert_eq!(entries(&mine).expect("read"), [b, c]);

        playlists.rename(&mine.file_path, "Yours").expect("renamed");
        assert_eq!(playlists.all()[0].name, "Yours");
        let second = playlists.create(new("Mine"), &tracks).expect("made");
        assert_ne!(second.playlist.file_path, mine.file_path);
        playlists.remove(&mine.file_path).expect("removed");
        assert_eq!(playlists.all(), [second.playlist]);
        assert!(Path::new(&mine.file_path).exists());
    }

    #[test]
    fn a_cover_is_copied_and_goes_with_its_playlist() {
        let stage = Stage::new("cover");
        let (png, jpg) = (stage.file("x.png"), stage.file("y.jpg"));
        let playlists = stage.playlists();
        let wanted = NewPlaylist {
            cover_path: Some(png.clone()),
            description: Some("  ".into()),
            ..new("Covered")
        };
        let made = playlists.create(wanted, &[]).expect("made").playlist;
        assert_eq!(made.description, None);
        let first = made.cover_path.clone().expect("a cover");
        let updated = playlists.set_cover(&made, Some(&jpg)).expect("changed");
        let second = updated.cover_path.clone().expect("a cover");
        assert!(!Path::new(&first).exists() && Path::new(&second).exists());
        playlists.remove(&updated.file_path).expect("removed");
        assert!(!Path::new(&second).exists());

        // A picture somewhere else was never the app's to delete.
        let foreign = SavedPlaylist {
            cover_path: Some(png.clone()),
            ..updated
        };
        playlists.set_cover(&foreign, None).expect("cleared");
        assert!(Path::new(&png).exists());
    }

    #[test]
    fn a_file_is_imported_with_its_description_and_exported() {
        let stage = Stage::new("import");
        let track = stage.file("a.mp3");
        let playlists = stage.playlists();
        let file = stage.folder.join("Theirs.xspf");
        let path = file.to_string_lossy().into_owned();
        export(std::slice::from_ref(&track), &path, Some("Old")).expect("written");
        let theirs = playlists.import(&path).expect("read").expect("tracks");
        assert_eq!(
            (&*theirs.name, theirs.description.as_deref()),
            ("Theirs", Some("Old"))
        );
        let updated = playlists
            .set_description(&theirs, Some(" New "))
            .expect("set");
        assert_eq!(updated.description.as_deref(), Some("New"));
        assert_eq!(
            read(&file).expect("read").description.as_deref(),
            Some("New")
        );

        let empty = stage.folder.join("empty.m3u");
        std::fs::write(&empty, "#EXTM3U\n").expect("write");
        let empty = playlists.import(&empty.to_string_lossy()).expect("read");
        assert_eq!(empty, None);
        let why = |path: &str| playlists.import(path).expect_err("refused").to_string();
        assert_eq!(why(&track), "Unsupported playlist format.");
        std::fs::remove_file(&track).expect("deleted");
        let missing = "None of the tracks in this playlist could be found.";
        assert_eq!(why(&path), missing);
        let summaries = playlists.summaries(None).expect("summaries");
        assert_eq!(summaries[0].problem.as_deref(), Some(missing));
        assert_eq!((summaries.len(), summaries[0].track_count), (1, 0));
    }

    #[test]
    fn a_summary_adds_up_what_the_library_knows() {
        let stage = Stage::new("summary");
        let music = stage.folder.join("music");
        std::fs::create_dir_all(&music).expect("folder");
        let mut wav = b"RIFF\x24\x3e\x00\x00WAVEfmt \x10\x00\x00\x00\x01\x00\x01\x00\x40\x1f\x00\x00\x40\x1f\x00\x00\x01\x00\x08\x00data\x40\x1f\x00\x00".to_vec();
        wav.resize(44 + 8000, 0x80);
        let song = music.join("One.wav");
        std::fs::write(&song, wav).expect("write");
        let library = Library::open(&stage.folder.join("library.db")).expect("library");
        let folders = [music.to_string_lossy().into_owned()];
        library.scan(&folders, &[".wav".into()]).expect("scan");

        let playlists = stage.playlists();
        let song = song.to_string_lossy().into_owned();
        let tracks = [song, "https://radio.example/live".to_owned()];
        playlists.create(new("Mine"), &tracks).expect("made");
        let summaries = playlists.summaries(Some(&library)).expect("summaries");
        assert_eq!(
            (summaries[0].track_count, summaries[0].duration_ms),
            (2, 1000)
        );
    }
}
