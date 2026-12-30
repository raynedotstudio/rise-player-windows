//! The covers inside songs. They are kept whole, at up to several megabytes each: those of the
//! songs around the one that is playing.

use std::collections::VecDeque;
use std::path::Path;
use std::sync::{Arc, Mutex};
use std::thread;
use std::time::SystemTime;

use rise_core::media::tags::read_media_tags;
use rise_core::playback::opening::{item_of, MediaKind};

use crate::meter::lock;
use crate::player::Player;

const MOST: usize = 4;

/// What a file says about itself.
#[derive(Debug, Clone, Default)]
pub(crate) struct Cover {
    pub(crate) is_video: bool,
    picture: Option<Arc<Vec<u8>>>,
}

impl Cover {
    fn read(path: &str) -> Self {
        let Some(tags) = read_media_tags(Path::new(path), true) else {
            return Self::default();
        };
        let picture = tags.artwork.filter(|_| !tags.is_video);
        Self {
            is_video: tags.is_video,
            picture: picture.filter(|it| !it.is_empty()).map(Arc::new),
        }
    }
}

/// Tells a file from what it was before it was written to.
type Stamp = Option<(u64, SystemTime)>;

fn stamp(path: &str) -> Stamp {
    let file = std::fs::metadata(path).ok()?;
    Some((file.len(), file.modified().ok()?))
}

struct Kept {
    path: String,
    stamp: Stamp,
    cover: Cover,
}

#[derive(Default)]
pub(crate) struct Covers(Mutex<VecDeque<Kept>>);

impl Covers {
    fn known(&self, path: &str, stamp: Stamp) -> Option<Cover> {
        let path = path.to_lowercase();
        let covers = lock(&self.0);
        let found = covers.iter().find(|it| it.path == path);
        found
            .filter(|it| it.stamp == stamp)
            .map(|it| it.cover.clone())
    }

    fn keep(&self, path: &str, stamp: Stamp, cover: Cover) {
        let path = path.to_lowercase();
        let mut covers = lock(&self.0);
        covers.retain(|it| it.path != path);
        covers.push_back(Kept { path, stamp, cover });
        while covers.len() > MOST {
            covers.pop_front();
        }
    }

    fn of(&self, path: &str) -> Cover {
        let stamp = stamp(path);
        self.known(path, stamp).unwrap_or_else(|| {
            let cover = Cover::read(path);
            self.keep(path, stamp, cover.clone());
            cover
        })
    }

    /// Reads what a song says of itself in the background. `None` for anything but a song that is
    /// a file, going by its name.
    pub(crate) fn begin(self: &Arc<Self>, path: &str) -> Option<thread::JoinHandle<Cover>> {
        if !is_song_file(path) {
            return None;
        }
        let (covers, path) = (Arc::clone(self), path.to_owned());
        let reading = thread::Builder::new().name("rise-cover".into());
        reading.spawn(move || covers.of(&path)).ok()
    }
}

fn is_song_file(path: &str) -> bool {
    item_of(path).is_ok_and(|item| item.kind == MediaKind::File && !item.is_video)
}

impl Player {
    /// Reads the cover of a song that may be played soon, in the background.
    pub fn preload_cover(&self, path: &str) {
        self.covers().begin(path);
    }

    /// The picture in a song. `None` when it has none, or is not a file.
    pub fn cover(&self, path: &str) -> Option<Arc<Vec<u8>>> {
        let covers = self.covers();
        is_song_file(path)
            .then(|| covers.of(path).picture)
            .flatten()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_oldest_cover_goes_first() {
        let covers = Covers::default();
        for name in ["A", "b", "c", "d", "e"] {
            covers.keep(name, None, Cover::default());
        }
        let known = |name: &str| covers.known(name, None).is_some();
        assert!(!known("a") && known("B") && known("c") && known("d") && known("E"));
    }

    #[test]
    fn a_file_that_was_written_to_is_read_again() {
        let covers = Covers::default();
        let was = Some((5, SystemTime::UNIX_EPOCH));
        let cover = Cover {
            is_video: true,
            picture: None,
        };
        covers.keep("a", was, cover);
        assert!(covers.known("a", was).is_some_and(|cover| cover.is_video));
        let is = Some((6, SystemTime::UNIX_EPOCH));
        assert!(covers.known("a", is).is_none());
        covers.keep("a", is, Cover::default());
        assert!(covers.known("a", was).is_none() && covers.known("a", is).is_some());
    }

    #[test]
    fn only_songs_that_are_files_are_read() {
        assert!(is_song_file("a.mp3"));
        for path in ["a.mkv", "dvd://", "https://a.com/b.mp3", "a.iso"] {
            assert!(!is_song_file(path), "{path}");
        }
    }
}
