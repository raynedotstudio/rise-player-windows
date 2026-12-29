//! The listener's playlists: the list of them in the settings, and what is done with their files.

use std::collections::{BTreeMap, BTreeSet, HashMap, HashSet};
use std::path::{Path, PathBuf};
use std::sync::Mutex;

use serde::{Deserialize, Serialize};
use serde_json::Value;

use super::saved::{self, SavedPlaylist};
use super::{decode, read, write, write_atomic, Playlist, PlaylistFormat};
use crate::error::{CoreError, CoreResult};
use crate::library::service::Library;
use crate::media::source;
use crate::settings::Store;
use crate::streaming::client::LikedSongs;
use crate::streaming::model::Provider;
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

/// The favourites keep their file's name whatever the listener calls them.
const FAVOURITES: &str = "Favourites.m3u8";
/// What the streamed songs in the playlists are called, as a playlist's file holds only paths. The
/// favourites were the first to have it, which its name is from.
const SONG_DETAILS: &str = ".favourites.json";
/// Which of the favourites are there because a streaming service has them as liked.
const FOLLOWED: &str = ".followed-favourites.json";

/// A song to keep in a playlist. The details matter only for one without a file.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct PlaylistSong {
    pub path: String,
    pub title: String,
    pub artist: String,
    pub album: String,
    pub artwork_url: Option<String>,
    pub duration_ms: i64,
}

/// The liked songs of a streaming service, among the favourites. Paths are in lower case.
#[derive(Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
struct Followed {
    /// Those that were added for the service, and go when it no longer has them.
    added: BTreeSet<String>,
    /// Those the listener took out again, which do not come back.
    removed: BTreeSet<String>,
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
    pub fn create(&self, new: NewPlaylist, songs: Vec<PlaylistSong>) -> CoreResult<Created> {
        let playlist = {
            let entries: Vec<String> = songs.iter().map(|song| song.path.clone()).collect();
            let _changing = lock(&CHANGING);
            std::fs::create_dir_all(&self.folder).map_err(|e| CoreError::io(&self.folder, e))?;
            let path = saved::free_path(&self.folder, &new.name);
            let path = path.to_string_lossy().into_owned();
            save(&path, &entries, None)?;
            SavedPlaylist {
                name: new.name,
                file_path: path,
                cover_path: None,
                description: filled(new.description.as_deref()).map(str::to_owned),
            }
        };
        self.change(|list| saved::add(list, playlist.clone()))?;
        self.note_songs(songs)?;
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

    fn favourites_file(&self) -> PathBuf {
        self.folder.join(FAVOURITES)
    }

    fn is_favourites(&self, path: &str) -> bool {
        same_ignoring_case(&self.favourites_file().to_string_lossy(), path)
    }

    /// The favourites, which every listener has. They are made, first in the list, when they are not
    /// there; `name` is what to call them then.
    pub fn favourites(&self, name: &str) -> CoreResult<SavedPlaylist> {
        let file = self.favourites_file();
        let path = file.to_string_lossy().into_owned();
        {
            let _changing = lock(&CHANGING);
            if !file.exists() {
                std::fs::create_dir_all(&self.folder)
                    .map_err(|e| CoreError::io(&self.folder, e))?;
                save(&path, &[], None)?;
            }
        }
        let is_it = |playlist: &SavedPlaylist| same_ignoring_case(&playlist.file_path, &path);
        if let Some(known) = self.all().into_iter().find(is_it) {
            return Ok(known);
        }
        let playlist = SavedPlaylist {
            name: name.to_owned(),
            file_path: path,
            cover_path: None,
            description: None,
        };
        self.change(|list| list.insert(0, playlist.clone()))?;
        Ok(playlist)
    }

    /// The paths of the favourites, with those whose files are out of reach for now: a drive that is
    /// not plugged in does not cost a song its place.
    pub fn favourite_paths(&self) -> CoreResult<Vec<String>> {
        let file = self.favourites_file();
        match std::fs::read(&file) {
            Ok(bytes) => {
                let text = String::from_utf8_lossy(&bytes);
                Ok(decode(PlaylistFormat::M3u8, &text)?.entries)
            }
            Err(error) if error.kind() == std::io::ErrorKind::NotFound => Ok(Vec::new()),
            Err(error) => Err(CoreError::io(&file, error)),
        }
    }

    /// Adds songs at the end of a playlist, but for those it has.
    pub fn append(&self, playlist: &SavedPlaylist, songs: Vec<PlaylistSong>) -> CoreResult<()> {
        append(
            playlist,
            songs.iter().map(|song| song.path.clone()).collect(),
        )?;
        self.note_songs(songs)
    }

    /// Keeps what streamed songs are called, for as long as a playlist has them.
    fn note_songs(&self, new: Vec<PlaylistSong>) -> CoreResult<()> {
        let is_online =
            |song: &PlaylistSong| source::kinds_of(&song.path) & source::is::ONLINE != 0;
        let mut new = new.into_iter().filter(is_online).peekable();
        if new.peek().is_none() {
            return Ok(());
        }
        let _changing = lock(&CHANGING);
        self.save_details(new.collect())
    }

    /// The caller holds [`CHANGING`].
    fn save_details(&self, new: Vec<PlaylistSong>) -> CoreResult<()> {
        let mut details: BTreeMap<String, PlaylistSong> = self
            .song_details()
            .into_iter()
            .chain(new)
            .map(|song| (song.path.to_lowercase(), song))
            .collect();
        // While a playlist cannot be read, its songs are not known to be gone.
        if let Some(listed) = self.listed() {
            details.retain(|path, _| listed.contains(path));
        }
        let json = serde_json::to_vec(&details.into_values().collect::<Vec<_>>());
        std::fs::create_dir_all(&self.folder).map_err(|e| CoreError::io(&self.folder, e))?;
        write_atomic(&self.folder.join(SONG_DETAILS), &json.unwrap_or_default())
    }

    /// The path of everything in the playlists, in lower case; `None` when one cannot be read.
    fn listed(&self) -> Option<HashSet<String>> {
        let mut listed: HashSet<String> = HashSet::new();
        let mut note = |paths: Vec<String>| listed.extend(paths.iter().map(|p| p.to_lowercase()));
        note(self.favourite_paths().ok()?);
        for playlist in self.all() {
            let format = PlaylistFormat::from_path(&playlist.file_path)?;
            let bytes = std::fs::read(&playlist.file_path).ok()?;
            note(
                decode(format, &String::from_utf8_lossy(&bytes))
                    .ok()?
                    .entries,
            );
        }
        Some(listed)
    }

    /// What the streamed songs in the playlists are called.
    pub fn song_details(&self) -> Vec<PlaylistSong> {
        let json = std::fs::read(self.folder.join(SONG_DETAILS)).unwrap_or_default();
        serde_json::from_slice(&json).unwrap_or_default()
    }

    /// Adds songs to the favourites, but for those that are there, and gives how many were added.
    pub fn add_favourites(&self, songs: Vec<PlaylistSong>) -> CoreResult<usize> {
        let _changing = lock(&CHANGING);
        let mut paths = self.favourite_paths()?;
        let mut known: HashSet<String> = paths.iter().map(|path| path.to_lowercase()).collect();
        let new: Vec<PlaylistSong> = songs
            .into_iter()
            .filter(|song| !song.path.trim().is_empty() && known.insert(song.path.to_lowercase()))
            .collect();
        let added = new.len();
        paths.extend(new.iter().map(|song| song.path.clone()));
        self.save_favourites(&paths, new)?;
        Ok(added)
    }

    pub fn remove_favourites(&self, paths: &[String]) -> CoreResult<()> {
        let _changing = lock(&CHANGING);
        let gone: HashSet<String> = paths.iter().map(|path| path.to_lowercase()).collect();
        let mut kept = self.favourite_paths()?;
        kept.retain(|path| !gone.contains(&path.to_lowercase()));
        self.save_favourites(&kept, Vec::new())
    }

    /// Makes the favourites have the songs the streaming services have as liked, besides the listener's
    /// own. A liked song the listener takes out stays out. Gives whether anything changed.
    pub fn follow_favourites(&self, liked: LikedSongs) -> CoreResult<bool> {
        let _changing = lock(&CHANGING);
        let file = self.folder.join(FOLLOWED);
        let before: Followed =
            serde_json::from_slice(&std::fs::read(&file).unwrap_or_default()).unwrap_or_default();
        let mut paths = self.favourite_paths()?;
        let mut here: HashSet<String> = paths.iter().map(|path| path.to_lowercase()).collect();

        let mut now = Followed::default();
        // One that was added for the service and is gone was taken out by the listener. One that they
        // added themselves later is theirs.
        let taken_out = before.added.iter().filter(|path| !here.contains(*path));
        now.removed.extend(taken_out.cloned());
        let still_out = before.removed.iter().filter(|path| !here.contains(*path));
        now.removed.extend(still_out.cloned());

        let LikedSongs {
            songs: liked,
            unknown,
        } = liked;
        let mut wanted: HashSet<String> =
            liked.iter().map(|song| song.path.to_lowercase()).collect();
        // A service that did not say may well have the same as before.
        let is_unknown = |path: &str| {
            let kinds = source::kinds_of(path);
            unknown.iter().any(|provider| match provider {
                Provider::AppleMusic => kinds & source::is::APPLE_MUSIC != 0,
                Provider::Spotify => kinds & source::is::SPOTIFY != 0,
            })
        };
        let of_unknown = paths.iter().filter(|path| is_unknown(path));
        wanted.extend(of_unknown.map(|path| path.to_lowercase()));
        let is_stale = |path: &str| before.added.contains(path) && !wanted.contains(path);
        let count = paths.len();
        paths.retain(|path| !is_stale(&path.to_lowercase()));
        let mut has_changed = paths.len() != count;
        now.added = before
            .added
            .iter()
            .filter(|path| here.contains(*path))
            .cloned()
            .collect();
        now.added.retain(|path| wanted.contains(path));

        // Services list the newest first, so new ones go before the others.
        let place = paths
            .iter()
            .position(|path| now.added.contains(&path.to_lowercase()))
            .unwrap_or(paths.len());
        let new: Vec<PlaylistSong> = liked
            .into_iter()
            .filter(|song| {
                let path = song.path.to_lowercase();
                !path.trim().is_empty() && !now.removed.contains(&path) && here.insert(path)
            })
            .collect();
        now.added
            .extend(new.iter().map(|song| song.path.to_lowercase()));
        has_changed |= !new.is_empty();
        paths.splice(place..place, new.iter().map(|song| song.path.clone()));

        if has_changed {
            self.save_favourites(&paths, new)?;
        }
        if now != before {
            let json = serde_json::to_vec(&now).unwrap_or_default();
            std::fs::create_dir_all(&self.folder).map_err(|e| CoreError::io(&self.folder, e))?;
            write_atomic(&file, &json)?;
        }
        Ok(has_changed)
    }

    fn save_favourites(&self, paths: &[String], new: Vec<PlaylistSong>) -> CoreResult<()> {
        std::fs::create_dir_all(&self.folder).map_err(|e| CoreError::io(&self.folder, e))?;
        save(&self.favourites_file().to_string_lossy(), paths, None)?;
        let is_online =
            |song: &PlaylistSong| source::kinds_of(&song.path) & source::is::ONLINE != 0;
        self.save_details(new.into_iter().filter(is_online).collect())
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
        if self.is_favourites(path) {
            let why = "The favourites can be emptied, but not removed.";
            return Err(CoreError::Refused(why.into()));
        }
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
        // Streamed songs need not be in the library, so their own running times count.
        let streamed = self.song_details();
        let streamed = streamed.iter().map(|song| (&song.path, song.duration_ms));
        let durations: HashMap<String, i64> = streamed
            .chain(items.iter().map(|item| (&item.path, item.duration_ms)))
            .map(|(path, length)| (path.to_lowercase(), length))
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
fn append(playlist: &SavedPlaylist, tracks: Vec<String>) -> CoreResult<()> {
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

/// Moves a track `offset` places on, the ones between closing up; nothing when there is no such place.
pub fn move_entry(playlist: &SavedPlaylist, index: usize, offset: isize) -> CoreResult<()> {
    edit(playlist, |entries| {
        if let Some(target) = index.checked_add_signed(offset) {
            if index < entries.len() && target < entries.len() {
                let entry = entries.remove(index);
                entries.insert(target, entry);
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

    fn songs(paths: &[String]) -> Vec<PlaylistSong> {
        let song = |path: &String| PlaylistSong {
            path: path.clone(),
            ..PlaylistSong::default()
        };
        paths.iter().map(song).collect()
    }

    #[test]
    fn streamed_songs_keep_their_names_while_a_playlist_has_them() {
        let stage = Stage::new("streamed");
        let playlists = stage.playlists();
        let song = |path: &str, title: &str| PlaylistSong {
            path: path.into(),
            title: title.into(),
            duration_ms: 2_000,
            ..PlaylistSong::default()
        };
        let (one, two) = ("applemusic://song/1", "https://youtu.be/2");
        let mine = playlists
            .create(new("Mine"), vec![song(one, "One")])
            .expect("made")
            .playlist;
        let file = stage.file("a.mp3");
        playlists
            .append(&mine, vec![song(two, "Two"), song(&file, "File")])
            .expect("added");
        assert_eq!(entries(&mine).expect("read"), [one, two, &*file]);
        let named = || {
            let details = playlists.song_details().into_iter();
            details.map(|song| song.title).collect::<Vec<_>>()
        };
        assert_eq!(named(), ["One", "Two"]);
        assert_eq!(
            playlists.summaries(None).expect("read")[0].duration_ms,
            4_000
        );

        remove_entry(&mine, 0).expect("removed");
        playlists
            .add_favourites(vec![song("applemusic://song/3", "Three")])
            .expect("added");
        assert_eq!(named(), ["Three", "Two"]);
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
        let made = playlists.create(new("Mine"), songs(&tracks)).expect("made");
        let mine = made.playlist;
        assert_eq!(
            (made.cover_problem, playlists.all()),
            (None, vec![mine.clone()])
        );

        playlists
            .append(&mine, songs(&[b.to_uppercase(), c.clone()]))
            .expect("added");
        assert_eq!(entries(&mine).expect("read"), [&*a, &*b, &*c]);
        move_entry(&mine, 0, 1).expect("moved");
        move_entry(&mine, 0, -1).expect("nowhere to go");
        move_entry(&mine, 2, 1).expect("nowhere to go");
        assert_eq!(entries(&mine).expect("read"), [&*b, &*a, &*c]);
        move_entry(&mine, 0, 2).expect("moved");
        assert_eq!(entries(&mine).expect("read"), [&*a, &*c, &*b]);
        move_entry(&mine, 2, -2).expect("moved");
        assert_eq!(entries(&mine).expect("read"), [&*b, &*a, &*c]);
        remove_entry(&mine, 1).expect("removed");
        remove_entry(&mine, 9).expect("not there");
        assert_eq!(entries(&mine).expect("read"), [b, c]);

        playlists.rename(&mine.file_path, "Yours").expect("renamed");
        assert_eq!(playlists.all()[0].name, "Yours");
        let second = playlists.create(new("Mine"), songs(&tracks)).expect("made");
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
        let made = playlists.create(wanted, Vec::new()).expect("made").playlist;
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
        playlists.create(new("Mine"), songs(&tracks)).expect("made");
        let summaries = playlists.summaries(Some(&library)).expect("summaries");
        assert_eq!(
            (summaries[0].track_count, summaries[0].duration_ms),
            (2, 1000)
        );
    }

    #[test]
    fn favourites_follow_what_a_service_has_as_liked() {
        let stage = Stage::new("followed");
        let playlists = stage.playlists();
        let song = |id: &str| PlaylistSong {
            path: format!("spotify:track:{id:a<22}"),
            title: id.to_owned(),
            ..PlaylistSong::default()
        };
        let follow = |ids: &[&str]| {
            let liked = LikedSongs {
                songs: ids.iter().map(|id| song(id)).collect(),
                unknown: Vec::new(),
            };
            playlists.follow_favourites(liked).expect("followed")
        };
        let now = || {
            let paths = playlists.favourite_paths().expect("paths");
            let ids = paths
                .iter()
                .map(|path| path[14..].trim_end_matches('a').to_owned());
            ids.collect::<Vec<_>>().join(" ")
        };
        playlists
            .add_favourites(vec![song("own"), song("both")])
            .expect("added");
        assert!(follow(&["x", "both", "y"]));
        assert_eq!(now(), "own both x y");
        assert!(!follow(&["x", "both", "y"]));
        // A new one goes before the ones the service had. One it no longer has goes.
        assert!(follow(&["z", "x"]));
        assert_eq!(now(), "own both z x");
        // The listener's say is final.
        playlists
            .remove_favourites(&[song("x").path])
            .expect("removed");
        assert!(!follow(&["z", "x"]));
        assert_eq!(now(), "own both z");
        // Signing out takes the service's along, but for one the listener added again themselves.
        playlists.add_favourites(vec![song("x")]).expect("added");
        assert!(follow(&[]));
        assert_eq!(now(), "own both x");
        assert!(follow(&["z", "x"]));
        assert!(follow(&[]));
        assert_eq!(now(), "own both x");
    }

    #[test]
    fn favourites_are_always_there_and_remember_streamed_songs() {
        let stage = Stage::new("favourites");
        let playlists = stage.playlists();
        playlists.create(new("Mine"), Vec::new()).expect("made");
        let made = playlists.favourites("Favourites").expect("made");
        assert_eq!(playlists.all()[0], made);
        playlists.rename(&made.file_path, "Loved").expect("renamed");
        let again = playlists.favourites("Favourites").expect("there");
        assert_eq!((&*again.name, playlists.all().len()), ("Loved", 2));
        assert!(playlists.remove(&made.file_path).is_err());

        let song = |path: &str, title: &str| PlaylistSong {
            path: path.into(),
            title: title.into(),
            ..PlaylistSong::default()
        };
        let file = stage.file("a.mp3");
        let away = "Z:\\away.mp3".to_owned();
        let songs = vec![
            song("applemusic://song/1", "One"),
            song(&file, "File"),
            song(&away, "Away"),
            song(&file.to_uppercase(), "File"),
        ];
        assert_eq!(playlists.add_favourites(songs).expect("added"), 3);
        let streamed = PlaylistSong {
            duration_ms: 5_000,
            ..song("applemusic://song/2", "Two")
        };
        playlists.add_favourites(vec![streamed]).expect("added");
        let found = entries(&again).expect("read");
        assert_eq!((found.len(), &*found[0]), (3, "applemusic://song/1"));
        assert!(playlists.favourite_paths().expect("read").contains(&away));
        let named = || {
            let details = playlists.song_details().into_iter();
            details.map(|song| song.title).collect::<Vec<_>>()
        };
        assert_eq!(named(), ["One", "Two"]);
        let summaries = playlists.summaries(None).expect("summaries");
        assert_eq!(summaries[0].duration_ms, 5_000);

        let gone = [file, "APPLEMUSIC://song/1".to_owned()];
        playlists.remove_favourites(&gone).expect("removed");
        let left = playlists.favourite_paths().expect("read");
        assert_eq!(
            (left, named()),
            (vec![away, "applemusic://song/2".into()], vec!["Two".into()])
        );
    }
}
