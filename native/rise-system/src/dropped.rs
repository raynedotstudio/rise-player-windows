//! What to do with files and folders that were dropped on the player.

use std::path::Path;

use rise_core::media::formats::is_media_file;
use walkdir::WalkDir;

use crate::cd::video_address;

/// What to play of what was dropped on the page without anything on it: the files, and then the
/// films of which a folder has the disc.
pub fn to_play(paths: &[String]) -> Vec<String> {
    let files = paths.iter().filter(|path| is_media_file(path));
    let files = files.filter(|path| !Path::new(path).is_dir()).cloned();
    files.chain(films_in(paths)).collect()
}

/// What to add to the queue, in the order it was dropped: what is not a folder as it is, and of a
/// folder its film or else every file in it and the folders inside it, by name.
pub fn to_queue(paths: &[String]) -> Vec<String> {
    let mut found = Vec::new();
    for path in paths.iter().filter(|path| !path.is_empty()) {
        let folder = Path::new(path);
        if !folder.is_dir() {
            found.push(path.clone());
        } else if let Some(film) = video_address(folder) {
            found.push(film);
        } else {
            found.extend(files_in(folder));
        }
    }
    found
}

/// The films of which a folder has the disc. The files of one belong together: played one by one they
/// are pieces of it.
pub fn films_in(folders: &[String]) -> Vec<String> {
    let folders = folders.iter().filter(|path| !path.is_empty());
    folders
        .filter_map(|path| video_address(Path::new(path)))
        .collect()
}

fn files_in(folder: &Path) -> Vec<String> {
    let entries = WalkDir::new(folder).into_iter().filter_map(Result::ok);
    let files = entries.filter(|entry| entry.file_type().is_file());
    let mut files: Vec<_> = files
        .map(|entry| entry.path().to_string_lossy().into_owned())
        .filter(|path| is_media_file(path))
        .collect();
    files.sort_by_cached_key(|path| path.to_lowercase());
    files
}

#[cfg(test)]
mod tests {
    use std::fs;
    use std::path::PathBuf;

    use super::*;

    struct Folder(PathBuf);

    impl Folder {
        fn new() -> Self {
            let name = format!("rise-dropped-{}", std::process::id());
            let folder = Self(std::env::temp_dir().join(name));
            for file in [
                "album/b.mp3",
                "album/A.flac",
                "album/disc 2/a.mp3",
                "album/cover.jpg",
            ] {
                folder.write(file);
            }
            folder.write("film/VIDEO_TS/VIDEO_TS.IFO");
            folder.write("one.mp3");
            folder.write("notes.txt");
            folder
        }

        fn write(&self, name: &str) {
            let file = self.0.join(name);
            fs::create_dir_all(file.parent().expect("parent")).expect("folder");
            fs::write(file, b"1").expect("write");
        }

        fn paths(&self, names: &[&str]) -> Vec<String> {
            let path = |name: &&str| {
                let parts = name
                    .split('/')
                    .fold(self.0.clone(), |path, part| path.join(part));
                parts.to_string_lossy().into_owned()
            };
            names.iter().map(path).collect()
        }
    }

    impl Drop for Folder {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }

    #[test]
    fn folders_and_files_are_told_apart() {
        let folder = Folder::new();
        let dropped = folder.paths(&["film", "album", "one.mp3", "notes.txt"]);
        let films = films_in(&dropped);
        assert!(
            films.len() == 1 && films[0].starts_with("dvd://"),
            "{films:?}"
        );

        let played = to_play(&dropped);
        assert_eq!(played, [folder.paths(&["one.mp3"]), films.clone()].concat());

        // A shell cannot always name what is dropped, such as a file inside a zip.
        let queued = to_queue(&[dropped, vec![String::new()]].concat());
        let expected = [
            "album/A.flac",
            "album/b.mp3",
            "album/disc 2/a.mp3",
            "one.mp3",
            "notes.txt",
        ];
        assert_eq!(queued, [films, folder.paths(&expected)].concat());
    }
}
