//! The songs, videos and photos on a device whose files are not on a drive, such as an iPhone.
//! Each folder takes a while to list, so only the first few levels are looked at, and only for as
//! long as there is time.

use std::path::Path;

use serde::Serialize;

use super::ipod::{has_extension, AUDIO, PHOTO, VIDEO};
use super::itunes_db::Category;

/// Below the device: its storage, and the folders of a camera with those in them.
const DEEPEST: usize = 3;
const MOST_PHOTOS: usize = 60;

/// A file or folder, by what the device knows it by.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Item {
    pub id: String,
    pub name: String,
    pub is_folder: bool,
}

/// A song or video.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Media {
    pub id: String,
    /// With its extension.
    pub name: String,
    pub title: String,
    /// The folder it is in.
    pub subtitle: String,
    pub category: Category,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Photo {
    pub id: String,
    pub name: String,
}

#[derive(Debug, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Found {
    pub media: Vec<Media>,
    pub photos: Vec<Photo>,
}

/// Looks through a device from the folder with this id. `list` gives what is in one.
pub fn find(root: &str, goes_on: &dyn Fn() -> bool, list: &dyn Fn(&str) -> Vec<Item>) -> Found {
    let mut found = Found::default();
    found.look(root, "", 0, goes_on, list);
    found
}

impl Found {
    fn look(
        &mut self,
        folder: &str,
        called: &str,
        depth: usize,
        goes_on: &dyn Fn() -> bool,
        list: &dyn Fn(&str) -> Vec<Item>,
    ) {
        if !goes_on() || self.photos.len() >= MOST_PHOTOS {
            return;
        }
        let (folders, files): (Vec<_>, Vec<_>) =
            list(folder).into_iter().partition(|item| item.is_folder);
        for file in files {
            self.add(file, called);
        }
        if depth < DEEPEST {
            for folder in folders {
                self.look(&folder.id, &folder.name, depth + 1, goes_on, list);
            }
        }
    }

    fn add(&mut self, file: Item, folder: &str) {
        let path = Path::new(&file.name);
        let category = if has_extension(path, &AUDIO) {
            Category::Music
        } else if has_extension(path, &VIDEO) {
            if folder.to_lowercase().contains("tv") {
                Category::TvShow
            } else {
                Category::Movie
            }
        } else {
            if has_extension(path, &PHOTO) && self.photos.len() < MOST_PHOTOS {
                let Item { id, name, .. } = file;
                self.photos.push(Photo { id, name });
            }
            return;
        };
        let title = path.file_stem().unwrap_or_default().to_string_lossy();
        self.media.push(Media {
            title: title.into_owned(),
            subtitle: folder.to_owned(),
            category,
            id: file.id,
            name: file.name,
        });
    }
}

#[cfg(test)]
mod tests {
    use std::cell::Cell;

    use super::*;

    fn item(id: &str, is_folder: bool) -> Item {
        let name = id.rsplit('/').next().unwrap_or(id).to_owned();
        let id = id.to_owned();
        Item {
            id,
            name,
            is_folder,
        }
    }

    fn list(folder: &str) -> Vec<Item> {
        let (folders, files): (&[&str], &[&str]) = match folder {
            "root" => (&["Storage"], &["a.txt"]),
            "Storage" => (&["TV Shows", "DCIM"], &["Song.MP3"]),
            "TV Shows" => (&[], &["Pilot.mkv"]),
            "DCIM" => (&["DCIM/1"], &[]),
            "DCIM/1" => (&["DCIM/1/deep"], &["one.HEIC", "clip.mov"]),
            _ => (&[], &["never.mp3"]),
        };
        let folders = folders.iter().map(|id| item(id, true));
        folders
            .chain(files.iter().map(|id| item(id, false)))
            .collect()
    }

    #[test]
    fn media_is_found_in_the_first_folders() {
        let found = find("root", &|| true, &list);
        let media = found
            .media
            .iter()
            .map(|m| (&*m.title, &*m.subtitle, m.category));
        let media: Vec<_> = media.collect();
        assert_eq!(
            media,
            [
                ("Song", "Storage", Category::Music),
                ("Pilot", "TV Shows", Category::TvShow),
                ("clip", "1", Category::Movie),
            ]
        );
        assert_eq!(found.photos.len(), 1);
        assert_eq!(found.photos[0].name, "one.HEIC");
    }

    #[test]
    fn it_ends_in_time_and_with_enough_photos() {
        let left = Cell::new(2);
        let goes_on = || left.replace(left.get().max(1) - 1) > 0;
        let found = find("root", &goes_on, &list);
        assert_eq!((found.media.len(), found.photos.len()), (1, 0));
        let many = |_: &str| (0..100).map(|n| item(&format!("{n}.jpg"), false)).collect();
        assert_eq!(find("", &|| true, &many).photos.len(), MOST_PHOTOS);
    }
}
