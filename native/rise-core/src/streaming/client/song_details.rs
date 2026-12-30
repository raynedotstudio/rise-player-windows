//! What to show of an item before the player has it: in a row of the queue, and while it opens. A
//! streamed song is what its service calls it, and a file what it says itself.

use std::sync::Arc;

use serde::Serialize;

use super::Client;
use crate::media::known_tags::SongTags;
use crate::media::source::{display_name, is, kinds_of};
use crate::playback::opening::item_of;

#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct SongDetails {
    pub title: String,
    pub artist: String,
    pub album: String,
    /// In milliseconds; 0 when not known.
    pub duration: i64,
    pub artwork_url: Option<String>,
    /// What [`Client::song_cover`] gives the picture for.
    pub cover: Option<String>,
    /// There is more to show once [`Client::read_song`] has read the file.
    pub needs_reading: bool,
}

/// An item that is being opened.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct OpeningDetails {
    #[serde(flatten)]
    pub song: SongDetails,
    pub is_stream: bool,
    pub is_video: bool,
}

impl From<SongTags> for SongDetails {
    fn from(tags: SongTags) -> Self {
        Self {
            title: tags.title,
            artist: tags.artist,
            album: tags.album,
            duration: i64::try_from(tags.duration_ms).unwrap_or(0),
            cover: tags.cover,
            ..Self::default()
        }
    }
}

fn named(path: &str) -> SongDetails {
    SongDetails {
        title: display_name(path),
        ..SongDetails::default()
    }
}

/// Only opening another kind of stream tells whether it has a picture.
fn looks_like_video(kinds: u32) -> bool {
    kinds & is::YOUTUBE != 0 && kinds & is::YOUTUBE_MUSIC == 0
}

impl Client {
    fn streamed(&self, path: &str) -> Option<SongDetails> {
        let known = self.track_details(path)?;
        Some(SongDetails {
            title: known.title,
            artist: known.artist,
            album: known.album,
            duration: known.duration,
            artwork_url: known.artwork_url,
            ..SongDetails::default()
        })
    }

    fn read_before(&self, path: &str) -> Option<SongDetails> {
        let (tags, is_whole) = self.known_tags.known(path)?;
        Some(SongDetails {
            needs_reading: !is_whole,
            ..tags.into()
        })
    }

    /// What is known of an item without waiting for anything.
    pub fn song(&self, path: &str) -> SongDetails {
        if let Some(streamed) = self.streamed(path) {
            return streamed;
        }
        if kinds_of(path) & (is::ONLINE | is::DISC) != 0 {
            return named(path);
        }
        self.read_before(path).unwrap_or_else(|| SongDetails {
            needs_reading: true,
            ..named(path)
        })
    }

    /// What the file of a song says, which can take a while to read.
    pub fn read_song(&self, path: &str) -> SongDetails {
        self.known_tags.read(path).into()
    }

    /// Has the file read again, as it was edited.
    pub fn forget_song(&self, path: &str) {
        self.known_tags.forget(path);
    }

    pub fn song_cover(&self, key: &str) -> Option<Arc<Vec<u8>>> {
        self.known_tags.cover(key)
    }

    /// What to show while `path` opens. `None` for what opens at once, or says itself what it is.
    pub fn opening_details(&self, path: &str) -> Option<OpeningDetails> {
        let kinds = kinds_of(path);
        if kinds & is::DISC != 0 {
            return None;
        }
        let is_online = kinds & is::ONLINE != 0;
        let streamed = self.streamed(path);
        if is_online || streamed.is_some() {
            return Some(OpeningDetails {
                song: streamed.unwrap_or_else(|| named(path)),
                is_stream: is_online,
                is_video: looks_like_video(kinds),
            });
        }
        let is_video = item_of(path).is_ok_and(|item| item.is_video);
        let song = if is_video {
            named(path)
        } else {
            self.read_before(path)?
        };
        Some(OpeningDetails {
            song,
            is_video,
            is_stream: false,
        })
    }
}
