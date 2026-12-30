//! The songs that an item of a menu stands for: its files, or those of the song, album, playlist or
//! music video on a streaming service that it links to.

use std::sync::Arc;

use serde::{Deserialize, Serialize};

use super::{Client, Problem, SharedCatalog, StreamInfo, TrackDetails};
use crate::library::HubEntry;
use crate::media::source::{is, is_service_music, kinds_of};
use crate::playlists::service::PlaylistSong;
use crate::streaming::item_ref;
use crate::streaming::model::Track;
use crate::streaming::{apple, spotify};
use crate::tasks::{at_once, lock};

const FOUND_AT_ONCE: usize = 3;

/// An item as its card or row says it.
#[derive(Debug, Clone, Default, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Entry {
    pub paths: Vec<String>,
    pub title: String,
    pub artist: String,
    pub album: String,
    pub artwork_url: Option<String>,
    pub duration: i64,
    pub is_video: bool,
}

/// Why there are none. Nothing is worth saying of an item that has no songs.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase", tag = "kind")]
pub enum NoSongs {
    /// The service did not say what is behind `link`.
    Service { problem: Problem, link: String },
    /// There is nothing to play the video from.
    VideoNotFound,
}

#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
pub struct EntrySongs {
    pub songs: Vec<PlaylistSong>,
    pub problem: Option<NoSongs>,
}

impl EntrySongs {
    fn none(problem: Option<NoSongs>) -> Self {
        Self {
            songs: Vec::new(),
            problem,
        }
    }
}

impl From<Vec<PlaylistSong>> for EntrySongs {
    fn from(songs: Vec<PlaylistSong>) -> Self {
        Self {
            songs,
            problem: None,
        }
    }
}

fn from_details(path: &str, details: TrackDetails) -> PlaylistSong {
    PlaylistSong {
        path: path.to_owned(),
        title: details.title,
        artist: details.artist,
        album: details.album,
        artwork_url: details.artwork_url,
        duration_ms: details.duration,
    }
}

fn from_info(path: &str, info: StreamInfo) -> PlaylistSong {
    PlaylistSong {
        path: path.to_owned(),
        title: info.title,
        artist: info.artist,
        album: info.album,
        artwork_url: info.artwork_url,
        duration_ms: 0,
    }
}

fn from_row(path: &str, row: HubEntry) -> PlaylistSong {
    PlaylistSong {
        path: path.to_owned(),
        title: row.title,
        artist: row.artist,
        album: row.album,
        artwork_url: row.artwork_url,
        duration_ms: row.duration_ms,
    }
}

fn from_track(path: String, track: Track) -> PlaylistSong {
    PlaylistSong {
        path,
        title: track.title,
        artist: track.artist,
        album: track.album,
        artwork_url: track.artwork_url,
        duration_ms: track.duration,
    }
}

impl Entry {
    fn key(&self) -> String {
        self.paths.join("\n")
    }

    /// The paths that play it. `None` when a service has to say what they are.
    fn own_paths(&self) -> Option<Vec<String>> {
        let own = |path: &String| match item_ref::parse(path).and_then(|item| item.queue_path()) {
            Some(song) => Some(song),
            None if is_service_music(path) => None,
            None => Some(path.clone()),
        };
        self.paths.iter().map(own).collect()
    }

    /// The only video of a card, which says all there is to know about it.
    fn video(&self) -> Option<Track> {
        (self.is_video && self.paths.len() == 1).then(|| Track {
            title: self.title.clone(),
            artist: self.artist.clone(),
            album: self.album.clone(),
            artwork_url: self.artwork_url.clone(),
            duration: self.duration,
            is_video: true,
            ..Track::default()
        })
    }

    fn as_song(&self, path: &str) -> PlaylistSong {
        PlaylistSong {
            path: path.to_owned(),
            title: self.title.clone(),
            artist: self.artist.clone(),
            album: self.album.clone(),
            artwork_url: self.artwork_url.clone(),
            duration_ms: self.duration,
        }
    }
}

/// A path that plays a song without looking for it anywhere.
fn path_of(track: &Track) -> Option<String> {
    let apple = || {
        track
            .apple_music_id
            .as_deref()
            .and_then(apple::link::queue_path)
    };
    let spotify = || track.spotify_id.as_deref().and_then(spotify::playable_uri);
    track.library_path.clone().or_else(apple).or_else(spotify)
}

impl Client {
    /// The songs as far as they are known without asking a service. `None` when it has to be asked.
    pub fn known_songs(&self, library: &SharedCatalog, entry: &Entry) -> Option<Vec<PlaylistSong>> {
        if let Some(asked) = lock(&self.entry_songs).get(&entry.key()) {
            return Some(asked.clone());
        }
        let paths = entry.own_paths()?;
        let rows = match library {
            Some(library) => lock(library).rows_for_paths(&paths),
            None => paths.iter().map(|path| HubEntry::of_file(path)).collect(),
        };
        let is_alone = paths.len() == 1;
        let song = |(path, row): (&String, HubEntry)| {
            // Only the library's own rows have a date; the others are named after the file.
            if row.modified_ms != 0 {
                return from_row(path, row);
            }
            let named = match is_alone {
                true => entry.as_song(path),
                false => from_row(path, row),
            };
            match self.track_details(path) {
                Some(details) => {
                    let song = from_details(path, details);
                    let artwork_url = song.artwork_url.or(named.artwork_url);
                    PlaylistSong {
                        artwork_url,
                        ..song
                    }
                }
                None => named,
            }
        };
        Some(paths.iter().zip(rows).map(song).collect())
    }

    /// The songs, asking the service when it has to. With `all`, music videos and songs that have to be
    /// looked for elsewhere are among them.
    pub async fn songs_behind(
        self: &Arc<Self>,
        library: SharedCatalog,
        entry: Entry,
        all: bool,
    ) -> EntrySongs {
        if let Some(known) = self.known_songs(&library, &entry) {
            return self.with_names(known).await.into();
        }
        let tracks = match self.tracks_of(&entry).await {
            Ok(tracks) => tracks,
            Err(problem) => return EntrySongs::none(Some(problem)),
        };
        let paths = tracks.iter().map(|track| self.path_for(track, all));
        let paths = at_once(FOUND_AT_ONCE, paths).await;
        let (count, has_video) = (tracks.len(), tracks.iter().any(|track| track.is_video));
        let found = paths.into_iter().zip(tracks);
        let songs: Vec<_> = found
            .filter_map(|(path, track)| Some(from_track(path?, track)))
            .collect();
        if songs.is_empty() {
            return EntrySongs::none(has_video.then_some(NoSongs::VideoNotFound));
        }
        // What was left out now is not to be left out of a playlist later.
        if all || songs.len() == count {
            lock(&self.entry_songs).insert(entry.key(), songs.clone());
        }
        songs.into()
    }

    /// A link that has not been played yet is still called after its address.
    async fn with_names(self: &Arc<Self>, songs: Vec<PlaylistSong>) -> Vec<PlaylistSong> {
        if let [song] = songs.as_slice() {
            let is_unnamed = kinds_of(&song.path) & is::YOUTUBE != 0;
            if is_unnamed && self.track_details(&song.path).is_none() {
                if let Some(info) = self.stream_info(&song.path).await {
                    return vec![from_info(&song.path, info)];
                }
            }
        }
        songs
    }

    async fn tracks_of(self: &Arc<Self>, entry: &Entry) -> Result<Vec<Track>, NoSongs> {
        if let Some(video) = entry.video() {
            return Ok(vec![video]);
        }
        let mut tracks = Vec::new();
        for link in &entry.paths {
            let found = self.collection(link).await;
            if let Some(problem) = found.problem {
                let link = link.clone();
                return Err(NoSongs::Service { problem, link });
            }
            tracks.extend(found.tracks);
        }
        Ok(tracks)
    }

    /// Where a song plays in full; a playlist has no use for a preview.
    async fn path_for(self: &Arc<Self>, track: &Track, all: bool) -> Option<String> {
        let own = path_of(track).filter(|_| !track.is_video);
        if own.is_some() || !all {
            return own;
        }
        let path = self.playable(track.clone()).await;
        path.filter(|path| Some(path) != track.preview_url.as_ref())
    }
}
