//! The cover of a media file: the one in it, or else a picture beside it.

use std::fs;
use std::path::{Path, PathBuf};

use super::tags::read_media_tags;
use crate::error::CoreResult;
use crate::files::{keep_picture, media_key};

const NAMES: [&str; 5] = ["cover", "folder", "albumart", "album", "front"];
const KINDS: [&str; 5] = ["jpg", "jpeg", "png", "bmp", "webp"];

/// The cover of the file at `path`, kept in `folder` for the next time; `None` when it has none.
pub fn keep_cover(path: &str, folder: &Path) -> CoreResult<Option<PathBuf>> {
    let media = Path::new(path);
    if !media.is_file() {
        return Ok(None);
    }
    let key = media_key(path)?;
    let kept = folder.join(format!("{key}.img"));
    if kept.is_file() {
        return Ok(Some(kept));
    }
    let own = read_media_tags(media, true).and_then(|tags| tags.artwork);
    let picture = own
        .filter(|picture| !picture.is_empty())
        .or_else(|| beside(media));
    picture
        .map(|picture| keep_picture(folder, &key, &picture))
        .transpose()
}

fn beside(media: &Path) -> Option<Vec<u8>> {
    let folder = media.parent()?;
    let names = NAMES.iter().flat_map(|name| {
        let files = KINDS.iter().map(move |kind| format!("{name}.{kind}"));
        // Where names are told apart by case, both ways are common.
        files.flat_map(|file| {
            let capital = file[..1].to_uppercase() + &file[1..];
            [file, capital]
        })
    });
    let mut pictures = names.filter_map(|name| fs::read(folder.join(name)).ok());
    pictures.find(|picture| !picture.is_empty())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_picture_beside_a_file_is_its_cover() {
        let root = std::env::temp_dir().join(format!("rise-cover-{}", std::process::id()));
        let cache = root.join("cache");
        fs::create_dir_all(&root).unwrap();
        let song = root.join("a.mp3");
        fs::write(&song, b"no tags").unwrap();
        let song = song.to_string_lossy();
        assert_eq!(keep_cover(&song, &cache).unwrap(), None);
        fs::write(root.join("folder.png"), b"second").unwrap();
        fs::write(root.join("cover.webp"), b"first").unwrap();
        let kept = keep_cover(&song, &cache).unwrap().unwrap();
        assert_eq!(fs::read(&kept).unwrap(), b"first");
        // It is not looked for again.
        fs::remove_file(root.join("cover.webp")).unwrap();
        assert_eq!(keep_cover(&song, &cache).unwrap(), Some(kept));
        assert_eq!(keep_cover("nowhere.mp3", &cache).unwrap(), None);
        fs::remove_dir_all(&root).unwrap();
    }
}
