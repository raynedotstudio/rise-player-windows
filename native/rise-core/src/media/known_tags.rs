//! What the songs that were read before are called, so that a long queue is not read from the disk
//! again each time it is shown.

use std::collections::{HashMap, VecDeque};
use std::path::Path;
use std::sync::{Arc, Mutex};

use sha2::{Digest, Sha256};

use super::source::display_name;
use super::tags::{read_media_tags, MediaTags};
use crate::extensions::package::hex;
use crate::tasks::lock;

const MOST_SONGS: usize = 4096;
const MOST_COVER_BYTES: usize = 24 * 1024 * 1024;

/// What a song's file says about it.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct SongTags {
    /// The name of the file when it does not say.
    pub title: String,
    pub artist: String,
    pub album: String,
    /// 0 when not known.
    pub duration_ms: u64,
    /// What [`KnownTags::cover`] gives the picture for.
    pub cover: Option<String>,
}

impl SongTags {
    fn unread(path: &str) -> Self {
        Self {
            title: display_name(path),
            ..Self::default()
        }
    }
}

#[derive(Debug, Default)]
struct Known {
    songs: HashMap<String, SongTags>,
    /// The songs of an album usually carry the same cover, which is kept once. The oldest is first.
    covers: VecDeque<(String, Arc<Vec<u8>>)>,
}

impl Known {
    fn has_cover(&self, key: &str) -> bool {
        self.covers.iter().any(|(kept, _)| kept == key)
    }

    fn keep_cover(&mut self, picture: Vec<u8>) -> String {
        let key = hex(Sha256::digest(&picture));
        if !self.has_cover(&key) {
            self.covers.push_back((key.clone(), Arc::new(picture)));
        }
        let mut size: usize = self.covers.iter().map(|(_, it)| it.len()).sum();
        // The one that was just read is about to be shown.
        while size > MOST_COVER_BYTES && self.covers.len() > 1 {
            size -= self.covers.pop_front().map_or(0, |(_, it)| it.len());
        }
        key
    }

    fn keep(&mut self, path: &str, read: Option<MediaTags>) -> SongTags {
        let mut song = SongTags::unread(path);
        if let Some(read) = read {
            let title = read.title.filter(|it| !it.trim().is_empty());
            song = SongTags {
                title: title.unwrap_or(song.title),
                artist: read.artist.unwrap_or_default(),
                album: read.album.unwrap_or_default(),
                duration_ms: read.duration_ms,
                cover: read
                    .artwork
                    .filter(|it| !it.is_empty())
                    .map(|it| self.keep_cover(it)),
            };
        }
        if self.songs.len() >= MOST_SONGS {
            self.songs.clear();
        }
        self.songs.insert(path.to_lowercase(), song.clone());
        song
    }
}

#[derive(Debug, Default)]
pub struct KnownTags(Mutex<Known>);

impl KnownTags {
    /// What is known of the song without reading it, and whether that includes its cover.
    pub fn known(&self, path: &str) -> Option<(SongTags, bool)> {
        let known = lock(&self.0);
        let song = known.songs.get(&path.to_lowercase())?.clone();
        let is_whole = song.cover.as_ref().is_none_or(|key| known.has_cover(key));
        Some((song, is_whole))
    }

    /// What the song is called, from its file unless that was read before.
    pub fn read(&self, path: &str) -> SongTags {
        if let Some((song, true)) = self.known(path) {
            return song;
        }
        // It may be back later, such as on a drive that is plugged in again.
        if !Path::new(path).exists() {
            return SongTags::unread(path);
        }
        let read = read_media_tags(Path::new(path), true);
        lock(&self.0).keep(path, read)
    }

    /// Has the next read come from the file, which was edited.
    pub fn forget(&self, path: &str) {
        lock(&self.0).songs.remove(&path.to_lowercase());
    }

    pub fn cover(&self, key: &str) -> Option<Arc<Vec<u8>>> {
        let known = lock(&self.0);
        let found = known.covers.iter().find(|(kept, _)| kept == key);
        found.map(|(_, picture)| Arc::clone(picture))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn tags(title: &str, cover: Vec<u8>) -> Option<MediaTags> {
        Some(MediaTags {
            title: Some(title.into()),
            artwork: Some(cover),
            ..MediaTags::default()
        })
    }

    #[test]
    fn songs_share_the_cover_they_have_in_common() {
        let known = KnownTags::default();
        let one = lock(&known.0).keep("C:/Music/1.mp3", tags("One", vec![1, 2]));
        let two = lock(&known.0).keep("C:/Music/2.mp3", tags(" ", vec![1, 2]));
        assert_eq!((one.title.as_str(), two.title.as_str()), ("One", "2.mp3"));
        assert_eq!(one.cover, two.cover);
        assert_eq!(lock(&known.0).covers.len(), 1);
        let picture = known.cover(&one.cover.clone().expect("cover"));
        assert_eq!(picture.as_deref(), Some(&vec![1, 2]));

        assert_eq!(known.known("c:/music/1.MP3"), Some((one, true)));
        known.forget("c:/music/1.MP3");
        assert_eq!(known.known("C:/Music/1.mp3"), None);
    }

    #[test]
    fn the_oldest_covers_make_room() {
        let known = KnownTags::default();
        let large = |byte| vec![byte; MOST_COVER_BYTES / 2];
        for (name, byte) in [("a", 1), ("b", 2), ("c", 3)] {
            lock(&known.0).keep(name, tags(name, large(byte)));
        }
        let is_whole = |name| known.known(name).map(|(_, is_whole)| is_whole);
        assert_eq!(is_whole("a"), Some(false));
        assert_eq!((is_whole("b"), is_whole("c")), (Some(true), Some(true)));

        // One that is larger than all the room there is can still be shown.
        let huge = lock(&known.0).keep("d", tags("d", vec![4; MOST_COVER_BYTES + 1]));
        assert!(known.cover(&huge.cover.expect("cover")).is_some());
    }

    #[test]
    fn a_missing_file_is_looked_for_again() {
        let known = KnownTags::default();
        let missing = known.read("C:/nowhere/Lost song.mp3");
        assert_eq!(missing.title, "Lost song.mp3");
        assert_eq!(known.known("C:/nowhere/Lost song.mp3"), None);
    }
}
