//! The pictures that are kept so they need not be fetched or drawn again: covers, artists, stills of
//! videos, and small copies of all of them.

use std::fs;
use std::path::{Path, PathBuf};

use serde::Serialize;

use crate::files::trim_pictures;

/// Enough for a few thousand covers.
const MOST_KEPT: u64 = 64 * 1024 * 1024;

/// Where they are.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct PictureCache {
    pub albums: PathBuf,
    pub artists: PathBuf,
    /// Small copies of covers from anywhere, for the places that show them small.
    pub small: PathBuf,
    pub videos: PathBuf,
    /// Where pictures go while the user wants none kept. It is emptied at the next start.
    pub passing: PathBuf,
}

/// What of it the user clears at once.
#[derive(Debug, Clone, Copy, PartialEq, Eq, serde::Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Kind {
    Albums,
    Artists,
    Videos,
}

impl PictureCache {
    /// `data` is the folder for what can be made again, and `passing` the one for what does not last.
    pub fn new(data: &Path, passing: &Path) -> Self {
        let albums = data.join("artwork");
        Self {
            artists: albums.join("artists"),
            small: albums.join("small"),
            albums,
            videos: data.join("thumbnails"),
            passing: passing.join("artwork-transient"),
        }
    }

    /// Deletes the pictures of a kind, and the small copies, which can be of any kind. What is in use is
    /// left.
    pub fn clear(&self, kind: Kind) {
        delete_folder(&self.small);
        match kind {
            // The other kinds are inside its folder.
            Kind::Albums => {
                trim_pictures(&self.albums, 0);
            }
            Kind::Artists => delete_folder(&self.artists),
            Kind::Videos => delete_folder(&self.videos),
        }
    }

    /// Deletes what an earlier start left that was not to be kept. Before anything new is put there.
    pub fn forget_passing(&self) {
        delete_folder(&self.passing);
    }

    /// Deletes the pictures used longest ago when there are too many.
    pub fn trim(&self) {
        for folder in [&self.albums, &self.artists, &self.small, &self.videos] {
            trim_pictures(folder, MOST_KEPT);
        }
    }
}

fn delete_folder(folder: &Path) {
    // It may not be there, or be in use.
    let _ = fs::remove_dir_all(folder);
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn each_kind_is_cleared_by_itself() {
        let root = std::env::temp_dir().join(format!("rise-kept-{}", std::process::id()));
        let cache = PictureCache::new(&root.join("data"), &root.join("passing"));
        let folders = [
            &cache.albums,
            &cache.artists,
            &cache.small,
            &cache.videos,
            &cache.passing,
        ];
        let fill = || {
            for folder in folders {
                fs::create_dir_all(folder).expect("folder");
                fs::write(folder.join("a.img"), b"1").expect("write");
            }
            fs::write(cache.albums.join("notes.json"), b"1").expect("write");
        };
        let left = || folders.map(|folder| folder.join("a.img").exists());

        fill();
        cache.clear(Kind::Albums);
        assert_eq!(left(), [false, true, false, true, true]);
        assert!(cache.albums.join("notes.json").exists());
        fill();
        cache.clear(Kind::Artists);
        assert_eq!(left(), [true, false, false, true, true]);
        fill();
        cache.clear(Kind::Videos);
        assert_eq!(left(), [true, true, false, false, true]);
        fill();
        cache.trim();
        cache.forget_passing();
        assert_eq!(left(), [true, true, true, true, false]);
        let _ = fs::remove_dir_all(&root);
    }
}
