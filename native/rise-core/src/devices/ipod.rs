//! What is on an iPod that shows up as a drive.

use std::collections::HashMap;
use std::fs;
use std::io;
use std::path::{Path, PathBuf};

use serde::Serialize;
use walkdir::WalkDir;

use super::itunes_db::{self, Category, Entry};
use crate::error::{CoreError, CoreResult};
use crate::media::tags::read_media_tags;
use crate::text::is_blank;

pub(super) const AUDIO: [&str; 9] = [
    "mp3", "m4a", "aac", "alac", "wav", "aiff", "aif", "flac", "ogg",
];
pub(super) const VIDEO: [&str; 5] = ["mp4", "m4v", "mov", "avi", "mkv"];
pub(super) const PHOTO: [&str; 8] = ["jpg", "jpeg", "png", "heic", "bmp", "gif", "tif", "tiff"];

/// A song or video on a device.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Media {
    pub title: String,
    pub subtitle: String,
    pub duration_ms: u64,
    pub path: PathBuf,
    pub category: Category,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Photo {
    pub name: String,
    pub path: PathBuf,
}

/// What is on an iPod, and how much room it takes.
#[derive(Debug, Default, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Library {
    /// What the iPod calls itself; empty when it does not say.
    pub name: String,
    pub media: Vec<Media>,
    pub photos: Vec<Photo>,
    pub audio_bytes: u64,
    pub video_bytes: u64,
    pub photo_bytes: u64,
}

/// Every file in a folder and the folders in it. What cannot be read is passed over.
fn files_in(folder: &Path) -> impl Iterator<Item = walkdir::DirEntry> {
    let entries = WalkDir::new(folder).into_iter().filter_map(Result::ok);
    entries.filter(|entry| entry.file_type().is_file())
}

fn size_of(entry: &walkdir::DirEntry) -> u64 {
    entry.metadata().map_or(0, |about| about.len())
}

pub(super) fn has_extension(path: &Path, extensions: &[&str]) -> bool {
    let extension = path.extension().unwrap_or_default().to_string_lossy();
    extensions.iter().any(|e| extension.eq_ignore_ascii_case(e))
}

/// The iPod's own disk does not tell case apart.
fn case_key(path: &Path) -> String {
    path.to_string_lossy().to_lowercase()
}

/// The file at a place the database gives, which has a colon between folders.
fn file_at(root: &Path, location: &str) -> Option<PathBuf> {
    let location = location.trim();
    let parts = location.split(':').filter(|part| !part.is_empty());
    let path = parts.fold(PathBuf::new(), |path, part| path.join(part));
    // One that leads elsewhere is damaged.
    let is_inside = path
        .components()
        .all(|part| matches!(part, std::path::Component::Normal(_)));
    (is_inside && !path.as_os_str().is_empty()).then(|| root.join(path))
}

/// Joins what is known.
fn subtitle(first: &str, second: &str) -> String {
    let known: Vec<_> = [first, second]
        .into_iter()
        .filter(|part| !is_blank(part))
        .collect();
    known.join(" · ")
}

fn read_or_none(path: &Path) -> Option<Vec<u8>> {
    fs::read(path).ok()
}

/// The name an iPod gives itself in its `DeviceInfo` file or its database.
pub fn name(root: &Path) -> Option<String> {
    let folder = root.join("iPod_Control/iTunes");
    let own = read_or_none(&folder.join("DeviceInfo"));
    let own = own.map(|file| itunes_db::device_info_name(&file));
    own.filter(|name| !name.is_empty())
        .or_else(|| itunes_db::device_name(&read_or_none(&folder.join("iTunesDB"))?))
}

/// Everything on the iPod whose drive is at `root`.
pub fn library(root: &Path) -> Library {
    let mut library = Library {
        name: name(root).unwrap_or_default(),
        ..Library::default()
    };
    let music = root.join("iPod_Control").join("Music");
    let sizes: HashMap<String, u64> = files_in(&music)
        .map(|entry| (case_key(entry.path()), size_of(&entry)))
        .collect();

    let database = read_or_none(&root.join("iPod_Control/iTunes/iTunesDB")).unwrap_or_default();
    for entry in itunes_db::entries(&database) {
        library.add(root, entry, &sizes);
    }
    // Files the database leaves out are most likely songs.
    let all: u64 = sizes.values().sum();
    let songs = all.saturating_sub(library.video_bytes);
    library.audio_bytes = library.audio_bytes.max(songs);

    if library.media.is_empty() {
        library.media = scan_media(root);
    }
    for folder in ["Photos", "DCIM", "Pictures"] {
        library.add_photos(&root.join(folder));
    }
    if library.photo_bytes == 0 {
        let own = root.join("iPod_Control").join("Photos");
        library.photo_bytes = files_in(&own).map(|entry| size_of(&entry)).sum();
    }
    library
}

impl Library {
    fn add(&mut self, root: &Path, entry: Entry, sizes: &HashMap<String, u64>) {
        let Some(path) = file_at(root, &entry.location) else {
            return;
        };
        let size = match sizes.get(&case_key(&path)) {
            Some(size) => *size,
            None if path.is_file() => u64::from(entry.size),
            None => return,
        };
        let (total, by, on) = match entry.category {
            Category::Music => (&mut self.audio_bytes, &entry.artist, &entry.album),
            Category::Movie => (&mut self.video_bytes, &entry.artist, &entry.album),
            Category::TvShow => (&mut self.video_bytes, &entry.show, &entry.artist),
        };
        *total += size;
        self.media.push(Media {
            subtitle: subtitle(by, on),
            title: entry.title,
            duration_ms: u64::from(entry.duration_ms),
            path,
            category: entry.category,
        });
    }

    fn add_photos(&mut self, folder: &Path) {
        for entry in files_in(folder) {
            let path = entry.path();
            // The iPod keeps small copies in here.
            let is_copy = path.parent().is_some_and(|folder| {
                folder
                    .components()
                    .any(|part| part.as_os_str().eq_ignore_ascii_case("Thumbs"))
            });
            if is_copy || !has_extension(path, &PHOTO) {
                continue;
            }
            self.photo_bytes += size_of(&entry);
            self.photos.push(Photo {
                name: entry.file_name().to_string_lossy().into_owned(),
                path: path.to_owned(),
            });
        }
    }
}

/// The songs and videos in the usual folders, for an iPod without a database.
fn scan_media(root: &Path) -> Vec<Media> {
    let folders = [
        "iPod_Control/Music",
        "Music",
        "Movies",
        "Videos",
        "TV Shows",
    ];
    let mut found = Vec::new();
    for folder in folders {
        let folder_path: PathBuf = root.join(folder).components().collect();
        for entry in files_in(&folder_path) {
            let path = entry.path();
            let category = if has_extension(path, &AUDIO) {
                Category::Music
            } else if !has_extension(path, &VIDEO) {
                continue;
            } else if folder == "TV Shows" {
                Category::TvShow
            } else {
                Category::Movie
            };
            found.push(read_file(path, category));
        }
    }
    found
}

fn read_file(path: &Path, category: Category) -> Media {
    // A damaged file is listed by its name.
    let tags = read_media_tags(path, false).unwrap_or_default();
    let name = path.file_stem().unwrap_or_default().to_string_lossy();
    Media {
        title: tags.title.unwrap_or_else(|| name.into_owned()),
        subtitle: subtitle(
            tags.artist.as_deref().unwrap_or_default(),
            tags.album.as_deref().unwrap_or_default(),
        ),
        duration_ms: tags.duration_ms,
        path: path.to_owned(),
        category,
    }
}

/// Gives the iPod another name. `false` when it is not one that keeps its name in a file.
pub fn rename(root: &Path, name: &str) -> CoreResult<bool> {
    let folder = root.join("iPod_Control/iTunes");
    if is_blank(name) || !folder.is_dir() {
        return Ok(false);
    }
    let path = folder.join("DeviceInfo");
    let old = match fs::read(&path) {
        Ok(old) => old,
        Err(e) if e.kind() == io::ErrorKind::NotFound => Vec::new(),
        Err(e) => return Err(CoreError::io(path, e)),
    };
    let changed = itunes_db::with_device_name(&old, name);
    fs::write(&path, changed).map_err(|e| CoreError::io(path, e))?;
    Ok(true)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::devices::itunes_db::tests::{database, track};

    struct Drive(PathBuf);

    impl Drive {
        fn new(name: &str) -> Self {
            let root =
                std::env::temp_dir().join(format!("rise-ipod-{name}-{}", std::process::id()));
            let _ = fs::remove_dir_all(&root);
            Self(root)
        }

        fn put(&self, file: &str, content: &[u8]) {
            let path = self.0.join(file);
            fs::create_dir_all(path.parent().expect("a folder")).expect("folder");
            fs::write(path, content).expect("file");
        }
    }

    impl Drop for Drive {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }

    #[test]
    fn a_library_comes_from_the_database_and_its_files() {
        let drive = Drive::new("database");
        let songs = [
            track(
                1,
                5,
                &[
                    (1, "Song"),
                    (2, ":iPod_Control:Music:F00:ABCD.mp3"),
                    (3, "Album"),
                    (4, "Artist"),
                ],
            ),
            track(
                0x40,
                5,
                &[
                    (1, "Pilot"),
                    (2, ":iPod_Control:Music:F00:EP.m4v"),
                    (18, "Show"),
                ],
            ),
            track(
                1,
                5,
                &[(1, "Gone"), (2, ":iPod_Control:Music:F00:GONE.mp3")],
            ),
            track(1, 5, &[(1, "Elsewhere"), (2, ":..:..:secret.mp3")]),
        ];
        drive.put("iPod_Control/iTunes/iTunesDB", &database(&songs, "My iPod"));
        drive.put("iPod_Control/Music/F00/ABCD.mp3", &[0; 100]);
        drive.put("iPod_Control/Music/F00/EP.m4v", &[0; 40]);
        drive.put("iPod_Control/Music/F00/OTHER.mp3", &[0; 7]);
        drive.put("Photos/one.JPG", &[0; 3]);
        drive.put("Photos/Thumbs/one.jpg", &[0; 1]);
        drive.put("Photos/notes.txt", &[0; 1]);

        let library = library(&drive.0);
        assert_eq!(library.name, "My iPod");
        let titles: Vec<_> = library.media.iter().map(|m| m.title.as_str()).collect();
        assert_eq!(titles, ["Song", "Pilot"]);
        assert_eq!(library.media[0].subtitle, "Artist · Album");
        assert_eq!(library.media[1].subtitle, "Show");
        assert_eq!((library.audio_bytes, library.video_bytes), (107, 40));
        assert_eq!((library.photos.len(), library.photo_bytes), (1, 3));
    }

    #[test]
    fn without_a_database_the_folders_are_searched() {
        let drive = Drive::new("folders");
        drive.put("Music/A song.mp3", b"not really");
        drive.put("TV Shows/Pilot.mkv", b"");
        drive.put("Movies/Film.mov", b"");
        drive.put("Movies/cover.jpg", b"");
        let library = library(&drive.0);
        let found: Vec<_> = library
            .media
            .iter()
            .map(|m| (m.title.as_str(), m.category))
            .collect();
        assert_eq!(
            found,
            [
                ("A song", Category::Music),
                ("Film", Category::Movie),
                ("Pilot", Category::TvShow)
            ]
        );
    }

    #[test]
    fn a_name_is_kept_on_the_ipod() {
        let drive = Drive::new("name");
        assert!(!rename(&drive.0, "Kitchen").expect("no iPod"));
        drive.put(
            "iPod_Control/iTunes/iTunesDB",
            &database(&[], "From iTunes"),
        );
        assert_eq!(name(&drive.0).as_deref(), Some("From iTunes"));
        assert!(rename(&drive.0, "Kitchen").expect("renamed"));
        assert_eq!(name(&drive.0).as_deref(), Some("Kitchen"));
    }
}
