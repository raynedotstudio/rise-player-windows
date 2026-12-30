//! Smart queue: songs like the one playing, to go on with when the queue runs out. A signed-in
//! service recommends them while the computer is online; otherwise they come from the listener's
//! own library.

use std::collections::HashSet;
use std::sync::{Arc, Mutex};

use super::{random_seed, Client, Seed};
use crate::library::{fold_case, HubCatalog};
use crate::media::source::{is, kinds_of};
use crate::playback::queue::XorShift64Star;
use crate::playback::smart::{song_key, SongTraits};
use crate::playback::taste::{Liking, NamedSong, Taste};
use crate::tasks::{at_once, lock};

const BATCH: usize = 5;

/// A song of the library.
struct Pick {
    path: String,
    key: String,
}

/// What to choose songs by.
struct Wish {
    seed: Seed,
    traits: SongTraits,
    /// The paths, and the title and artist keys, of songs not to give.
    exclude: HashSet<String>,
    taste: Taste,
}

impl Wish {
    fn from_library(
        &self,
        library: Option<&Mutex<HubCatalog>>,
        only_favourites: bool,
        count: usize,
    ) -> Vec<Pick> {
        let Some(library) = library else {
            return Vec::new();
        };
        let exclude: Vec<String> = self.exclude.iter().cloned().collect();
        let library = lock(library);
        let (traits, taste) = (&self.traits, &self.taste);
        let songs = library.similar(
            traits,
            &exclude,
            taste,
            only_favourites,
            count,
            random_seed(),
        );
        let picks = songs.into_iter().map(|song| Pick {
            path: song.paths[0].clone(),
            key: song_key(&song.title, &song.artist),
        });
        picks.collect()
    }
}

impl Client {
    /// A few songs to play after `playing`, by path. `queued` are the songs in the queue, which are
    /// not given again from any source, nor is one that was given before. Without `is_online` only
    /// the `library` is looked in.
    pub async fn more_songs(
        self: &Arc<Self>,
        library: Option<Arc<Mutex<HubCatalog>>>,
        playing: Seed,
        queued: Vec<NamedSong>,
        taste: Taste,
        is_online: bool,
    ) -> Vec<String> {
        let library = library.as_deref();
        let mut exclude = lock(&self.suggested).clone();
        for song in queued {
            exclude.insert(song_key(&song.title, &song.artist));
            exclude.insert(song.path);
        }
        let (seed, traits) = self.known_of(library, playing);
        let mut wish = Wish {
            seed,
            traits,
            exclude,
            taste,
        };
        if is_online {
            let songs = self.recommended_songs(library, &mut wish).await;
            if !songs.is_empty() {
                return songs;
            }
        }
        let picks = wish.from_library(library, false, BATCH);
        let mut suggested = lock(&self.suggested);
        let paths = picks.into_iter().map(|pick| {
            suggested.insert(pick.key);
            pick.path
        });
        paths.collect()
    }

    /// What is known of the song playing: its tags when it is in the library, or else what it was
    /// queued with, or what the player shows.
    fn known_of(&self, library: Option<&Mutex<HubCatalog>>, playing: Seed) -> (Seed, SongTraits) {
        let path = playing.path.clone();
        let row = library.and_then(|library| lock(library).rows_for_paths(&[path.clone()]).pop());
        // A row without a date is not in the library: it says no more than the file's name.
        let is_online = kinds_of(&path) & is::ONLINE != 0;
        let row = row.filter(|row| row.modified_ms != 0 || !is_online);
        let (title, artist, genre, year) = if let Some(row) = row {
            (row.title, row.artist, row.genre, row.year)
        } else if let Some(noted) = self.track_details(&path) {
            (noted.title, noted.artist, String::new(), 0)
        } else {
            (playing.title, playing.artist, String::new(), 0)
        };
        let traits = SongTraits {
            title: title.clone(),
            artist: artist.clone(),
            genre,
            year,
            liking: Liking::Usual,
        };
        let seed = Seed {
            path,
            title,
            artist,
        };
        (seed, traits)
    }

    /// What a service recommends, with one of the listener's favourites that is like the song.
    async fn recommended_songs(
        self: &Arc<Self>,
        library: Option<&Mutex<HubCatalog>>,
        wish: &mut Wish,
    ) -> Vec<String> {
        let favourite = wish.from_library(library, true, 1).pop();
        if let Some(pick) = &favourite {
            wish.exclude.extend([pick.path.clone(), pick.key.clone()]);
        }
        let count = BATCH - usize::from(favourite.is_some());
        let tracks = self
            .recommend(&wish.seed, &wish.exclude, &wish.taste, count)
            .await;
        let found = tracks.into_iter().map(|track| async move {
            let path = self.playable(track.clone()).await?;
            Some((track, path))
        });
        let found = at_once(usize::MAX, found).await;

        let mut known: HashSet<String> = wish.exclude.iter().map(|it| fold_case(it)).collect();
        let mut paths = Vec::new();
        for (track, path) in found.into_iter().flatten() {
            if known.insert(fold_case(&path)) {
                self.note_track(&track, &path);
                lock(&self.suggested).insert(song_key(&track.title, &track.artist));
                paths.push(path);
            }
        }
        let Some(pick) = favourite else {
            return paths;
        };
        if paths.is_empty() {
            // It may still be chosen from the library.
            wish.exclude.remove(&pick.path);
            wish.exclude.remove(&pick.key);
            return paths;
        }
        lock(&self.suggested).insert(pick.key);
        let place = XorShift64Star::new(random_seed()).below(paths.len() + 1);
        paths.insert(place, pick.path);
        paths
    }
}

#[cfg(test)]
mod tests {
    use serde_json::json;

    use super::super::tests::{run, Stage};
    use super::*;
    use crate::library::IndexedItem;

    fn library() -> Arc<Mutex<HubCatalog>> {
        let songs = ["Alpha", "Bravo", "Delta"].map(|title| IndexedItem {
            path: format!("C:/{title}.mp3"),
            title: Some(title.into()),
            artist: Some("Band".into()),
            modified_ms: 1,
            ..IndexedItem::default()
        });
        Arc::new(Mutex::new(HubCatalog::new(songs.into(), &[])))
    }

    fn playing(path: &str) -> Seed {
        Seed {
            path: path.into(),
            title: "Song 1".into(),
            artist: "Band".into(),
        }
    }

    fn queued(path: &str, title: &str) -> Vec<NamedSong> {
        vec![NamedSong {
            path: path.into(),
            title: title.into(),
            artist: "Band".into(),
        }]
    }

    #[test]
    fn offline_songs_come_from_the_library_and_only_once() {
        let stage = Stage::new();
        let ask = |queued: Vec<NamedSong>| {
            let (library, playing) = (library(), playing("C:/Alpha.mp3"));
            let taste = Taste::default();
            let mut songs = run!(stage, |client| client.more_songs(
                Some(library),
                playing,
                queued,
                taste,
                false
            ));
            songs.sort();
            songs
        };
        // Bravo is queued from elsewhere.
        let mut songs = queued("C:/Alpha.mp3", "Alpha");
        songs.extend(queued("applemusic://song/7", "BRAVO"));
        assert_eq!(ask(songs), ["C:/Delta.mp3"]);
        assert_eq!(ask(queued("C:/Alpha.mp3", "Alpha")), ["C:/Bravo.mp3"]);
        assert!(ask(queued("C:/Alpha.mp3", "Alpha")).is_empty());
    }

    #[test]
    fn a_favourite_joins_what_a_service_recommends() {
        let stage = Stage::apple();
        let song = |id: u32| {
            json!({ "id": id.to_string(), "type": "songs", "attributes": {
                "name": format!("Song {id}"), "artistName": "Band", "albumName": "",
                "playParams": { "id": id.to_string(), "kind": "song" } } })
        };
        let artists = json!({ "artists": { "data": [{ "id": "9" }] } });
        let details = json!({ "data": [{ "id": "1", "relationships": artists }] });
        let top: Vec<_> = (200..205).map(song).collect();
        stage
            .reply("songs/1?include=artists", 200, details)
            .reply("similar-artists", 200, json!({ "data": [{ "id": "20" }] }))
            .reply("artists/9/view/top-songs", 200, json!({ "data": [] }))
            .reply("artists/20/view/top-songs", 200, json!({ "data": top }));
        let library = library();
        let taste = r#"{ "favourites": ["bravo|band"] }"#;
        let taste: Taste = serde_json::from_str(taste).expect("taste");
        let playing = playing("applemusic://song/1");
        let queued = queued("applemusic://song/200", "Song 200");
        let songs = run!(stage, |client| client.more_songs(
            Some(library),
            playing,
            queued,
            taste,
            true
        ));
        assert_eq!(songs.len(), BATCH, "{songs:?}");
        assert!(songs.contains(&"C:/Bravo.mp3".to_owned()));
        assert!(!songs.contains(&"applemusic://song/200".to_owned()));
        let noted = stage.client.track_details("applemusic://song/201");
        assert_eq!(noted.expect("details").title, "Song 201");
    }
}
