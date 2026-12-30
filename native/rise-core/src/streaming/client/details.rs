//! What the songs that are played from elsewhere are called, by the path that plays them, and their
//! covers. The paths themselves say nothing, and there is no file to ask.

use std::fs;
use std::sync::Arc;

use serde::{Deserialize, Deserializer, Serialize};
use url::Url;

use super::net::Request;
use super::{Client, KnownSong};
use crate::streaming::apple::link;
use crate::tasks::lock;
use crate::text::is_blank;

const LARGEST_COVER: usize = 8 * 1024 * 1024;

/// What the player shows of a song that has no file to say.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct TrackDetails {
    #[serde(default, deserialize_with = "or_empty")]
    pub title: String,
    #[serde(default, deserialize_with = "or_empty")]
    pub artist: String,
    #[serde(default, deserialize_with = "or_empty")]
    pub album: String,
    #[serde(default)]
    pub artwork_url: Option<String>,
    /// Whether its path plays only a short preview clip of a music video.
    #[serde(default)]
    pub is_video_preview: bool,
    /// In milliseconds; 0 when its service did not say.
    #[serde(default)]
    pub duration: i64,
}

/// Text that a player's page did not give is empty.
fn or_empty<'de, D: Deserializer<'de>>(value: D) -> Result<String, D::Error> {
    Ok(Option::deserialize(value)?.unwrap_or_default())
}

impl Client {
    /// Notes what the song at `path` is called.
    pub fn set_track_details(&self, path: &str, details: TrackDetails) {
        lock(&self.track_details).insert(path.to_owned(), details);
    }

    /// Notes the song that the station at `path` has moved on to, and gives what to show. A live
    /// broadcast may name no song or artist, and then shows as its station.
    pub fn note_station_song(&self, path: &str, song: TrackDetails) -> TrackDetails {
        let mut shown = song;
        if let Some(station) = self.track_details(path) {
            for (own, known) in [
                (&mut shown.title, station.title),
                (&mut shown.artist, station.artist),
                (&mut shown.album, station.album),
            ] {
                if is_blank(own) {
                    *own = known;
                }
            }
            let picture = shown.artwork_url.filter(|url| !is_blank(url));
            shown.artwork_url = picture.or(station.artwork_url);
        }
        self.set_track_details(path, shown.clone());
        shown
    }

    /// What the song at `path` is called: what was noted, or else what the listener's library on
    /// the service says.
    pub fn track_details(&self, path: &str) -> Option<TrackDetails> {
        let noted = lock(&self.track_details).get(path).cloned();
        noted.or_else(|| self.fused_details(path))
    }

    /// What to search for a song by, when its service has nothing to say about its path.
    pub fn known_song(&self, path: &str) -> Option<KnownSong> {
        self.track_details(path).map(|details| KnownSong {
            title: details.title,
            artist: details.artist,
            album: details.album,
        })
    }

    /// As [`Client::known_song`], for the first song of Apple Music among `paths`.
    pub fn known_apple_song(&self, paths: &[String]) -> Option<KnownSong> {
        let song = paths.iter().find(|path| link::song_id_of(path).is_some())?;
        self.known_song(song)
    }

    fn artwork_of(&self, path: &str) -> Option<String> {
        self.track_details(path)?
            .artwork_url
            .filter(|url| !url.is_empty())
    }

    /// The picture of the song at `path`. The songs of an album share one download, and the last
    /// few pictures are kept.
    pub async fn track_artwork(self: &Arc<Self>, path: &str) -> Option<Arc<Vec<u8>>> {
        let url = match self.artwork_of(path) {
            Some(url) => url,
            None => self.find_spotify_cover(path).await?,
        };
        let (client, address) = (Arc::clone(self), url.clone());
        let picture = self.track_covers.get(url, || async move {
            let picture = client.read_cover(&address).await;
            Ok(picture.filter(|bytes| !bytes.is_empty()).map(Arc::new))
        });
        picture.await.ok().flatten()
    }

    /// The picture of the song at `path` when it is here already.
    pub fn ready_artwork(&self, path: &str) -> Option<Arc<Vec<u8>>> {
        self.track_covers.known(&self.artwork_of(path)?)
    }

    async fn read_cover(&self, url: &str) -> Option<Vec<u8>> {
        // Covers whose links expire were saved with the library.
        let file = Url::parse(url).ok().filter(|url| url.scheme() == "file");
        if let Some(file) = file {
            return fs::read(file.to_file_path().ok()?).ok();
        }
        let request = Request::get(url).at_most(LARGEST_COVER + 1);
        let picture = self.net.public(request).await?;
        (picture.len() <= LARGEST_COVER).then_some(picture)
    }
}
