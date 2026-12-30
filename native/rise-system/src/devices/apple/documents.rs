//! The documents that apps on an iPhone or iPad share with computers, as iTunes shows them.

use std::collections::HashMap;
use std::fs::{self, File};
use std::io::{Read, Write};
use std::path::Path;
use std::sync::atomic::{AtomicBool, AtomicU32, Ordering};
use std::sync::{Arc, Mutex, OnceLock, PoisonError};

use rise_core::files::safe_file_name;
use rise_core::{CoreError, CoreResult};
use serde::Serialize;

use super::library::{Api, Folder, Mode};
use crate::refused;

/// How much is copied at once. The copy can be stopped in between.
const CHUNK_BYTES: usize = 1024 * 1024;

/// A file or folder on a device.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Entry {
    pub name: String,
    pub path: String,
    pub is_folder: bool,
    pub size: i64,
    /// In milliseconds since 1970.
    pub modified: Option<i64>,
}

pub(super) fn about(files: &Folder, path: &str) -> Option<Entry> {
    let mut entry = Entry {
        name: name_of(path).to_owned(),
        path: path.to_owned(),
        is_folder: false,
        size: 0,
        modified: None,
    };
    for (name, value) in files.about(path)? {
        match name.as_str() {
            "st_ifmt" => entry.is_folder = value == "S_IFDIR",
            "st_size" => entry.size = value.parse().unwrap_or(0),
            "st_mtime" => entry.modified = value.parse().ok().map(|ns: i64| ns / 1_000_000),
            _ => {}
        }
    }
    Some(entry)
}

fn name_of(path: &str) -> &str {
    path.rsplit('/').next().unwrap_or(path)
}

fn join(folder: &str, name: &str) -> String {
    format!("{}/{name}", folder.trim_end_matches('/'))
}

/// The documents of one app, over a connection that does one thing at a time.
struct Documents {
    files: Mutex<Folder>,
    /// Set when they are closed, which ends a copy in progress.
    closed: AtomicBool,
}

/// Those that are open, by number.
fn opened() -> &'static Mutex<HashMap<u32, Arc<Documents>>> {
    static OPENED: OnceLock<Mutex<HashMap<u32, Arc<Documents>>>> = OnceLock::new();
    OPENED.get_or_init(Mutex::default)
}

fn lock<T>(mutex: &Mutex<T>) -> std::sync::MutexGuard<'_, T> {
    mutex.lock().unwrap_or_else(PoisonError::into_inner)
}

/// Opens the documents of an app, and gives the number the other functions know them by, until
/// [`close`]. `None` when the app does not share any, or the device refuses.
pub fn open(libraries: &Path, udid: &str, app: &str) -> Option<u32> {
    let files = Api::load(libraries)?.device(udid)?.documents(app)?;
    Some(add(files))
}

fn add(files: Folder) -> u32 {
    static NUMBER: AtomicU32 = AtomicU32::new(1);
    let number = NUMBER.fetch_add(1, Ordering::Relaxed);
    let documents = Documents {
        files: Mutex::new(files),
        closed: AtomicBool::new(false),
    };
    lock(opened()).insert(number, Arc::new(documents));
    number
}

/// Closes documents. What is being copied stops soon after.
pub fn close(number: u32) {
    if let Some(documents) = lock(opened()).remove(&number) {
        documents.closed.store(true, Ordering::Relaxed);
    }
}

fn with<T>(number: u32, act: impl FnOnce(&Session<'_>) -> CoreResult<T>) -> CoreResult<T> {
    let documents = lock(opened()).get(&number).cloned();
    let documents = documents.ok_or_else(closed)?;
    let files = lock(&documents.files);
    act(&Session {
        files: &files,
        closed: &documents.closed,
    })
}

fn closed() -> CoreError {
    refused("The documents were closed.")
}

/// What is in a folder.
pub fn list(number: u32, folder: &str) -> CoreResult<Vec<Entry>> {
    let mut entries = with(number, |session| session.list(folder))?;
    entries.sort_by_cached_key(|entry| (!entry.is_folder, entry.name.to_lowercase()));
    Ok(entries)
}

/// Copies files, and folders with all that is in them, into a folder of this computer.
pub fn save(number: u32, paths: &[String], folder: &Path) -> CoreResult<()> {
    with(number, |session| {
        paths.iter().try_for_each(|path| session.save(path, folder))
    })
}

/// Copies files of this computer into a folder, over those of the same name.
pub fn add_files(number: u32, files: &[String], folder: &str) -> CoreResult<()> {
    with(number, |session| {
        let mut files = files.iter();
        files.try_for_each(|file| session.add(Path::new(file), folder))
    })
}

/// Deletes files, and folders with all that is in them.
pub fn delete(number: u32, paths: &[String]) -> CoreResult<()> {
    with(number, |session| {
        paths.iter().try_for_each(|path| session.delete(path))
    })
}

struct Session<'a> {
    files: &'a Folder,
    closed: &'a AtomicBool,
}

impl Session<'_> {
    fn go_on(&self) -> CoreResult<()> {
        if self.closed.load(Ordering::Relaxed) {
            Err(closed())
        } else {
            Ok(())
        }
    }

    fn list(&self, folder: &str) -> CoreResult<Vec<Entry>> {
        let names = self.files.names(folder);
        let names = names.ok_or_else(|| refused(format!("Could not read {folder}.")))?;
        let entries = names.iter().map(|name| join(folder, name));
        Ok(entries
            .filter_map(|path| about(self.files, &path))
            .collect())
    }

    fn save(&self, path: &str, folder: &Path) -> CoreResult<()> {
        self.go_on()?;
        let name = name_of(path);
        let unreadable = || refused(format!("Could not read {name}."));
        let entry = about(self.files, path).ok_or_else(unreadable)?;
        // iOS allows names that lead elsewhere here.
        let target = folder.join(safe_file_name(name).ok_or_else(unreadable)?);
        if entry.is_folder {
            fs::create_dir_all(&target).map_err(|error| CoreError::io(&target, error))?;
            let mut entries = self.list(path)?.into_iter();
            return entries.try_for_each(|entry| self.save(&entry.path, &target));
        }

        let file = self.files.open(path, Mode::Read);
        let file = file.ok_or_else(|| refused(format!("Could not open {name}.")))?;
        // Written aside, so that a copy that is cut short does not replace a whole file.
        let mut aside = target.clone().into_os_string();
        aside.push(".part");
        let written = File::create(&aside)
            .map_err(|error| CoreError::io(&aside, error))
            .and_then(|mut output| {
                let mut buffer = vec![0; CHUNK_BYTES];
                loop {
                    self.go_on()?;
                    let count = file.read(&mut buffer).ok_or_else(unreadable)?;
                    if count == 0 {
                        return Ok(());
                    }
                    let written = output.write_all(&buffer[..count]);
                    written.map_err(|error| CoreError::io(&target, error))?;
                }
            })
            .and_then(|()| {
                fs::rename(&aside, &target).map_err(|error| CoreError::io(&target, error))
            });
        if written.is_err() {
            let _ = fs::remove_file(&aside);
        }
        written
    }

    fn add(&self, path: &Path, folder: &str) -> CoreResult<()> {
        // First, as opening the file on the device empties it.
        let mut input = File::open(path).map_err(|error| CoreError::io(path, error))?;
        let name = path.file_name().unwrap_or_default().to_string_lossy();
        self.go_on()?;
        let file = self.files.open(&join(folder, &name), Mode::Write);
        let file = file.ok_or_else(|| refused(format!("Could not open {name}.")))?;
        let mut buffer = vec![0; CHUNK_BYTES];
        loop {
            self.go_on()?;
            let count = input.read(&mut buffer);
            let count = count.map_err(|error| CoreError::io(path, error))?;
            if count == 0 {
                return Ok(());
            }
            file.write(&buffer[..count])
                .ok_or_else(|| refused(format!("Could not write {name}.")))?;
        }
    }

    fn delete(&self, path: &str) -> CoreResult<()> {
        self.go_on()?;
        if self.files.delete(path) {
            Ok(())
        } else {
            Err(refused(format!("Could not delete {}.", name_of(path))))
        }
    }
}

#[cfg(test)]
mod tests {
    use super::super::library::pretend;
    use super::*;

    #[test]
    fn files_go_to_a_device_and_back() {
        let base = std::env::temp_dir().join(format!("rise-documents-{}", std::process::id()));
        let _ = fs::remove_dir_all(&base);
        let (device, here) = (base.join("device"), base.join("here"));
        fs::create_dir_all(device.join("Documents").join("Notes")).expect("folder");
        fs::create_dir_all(&here).expect("folder");
        let number = add(pretend::folder(&device));

        // Longer than what is copied at once.
        let song: Vec<u8> = (0..CHUNK_BYTES + 12_345).map(|i| (i / 7) as u8).collect();
        let source = base.join("Song.mp3");
        fs::write(&source, &song).expect("write");
        let source = [source.to_string_lossy().into_owned()];
        add_files(number, &source, "/Documents/Notes/").expect("add");
        let on_device = device.join("Documents").join("Notes").join("Song.mp3");
        assert_eq!(fs::read(&on_device).expect("read"), song);

        let entries = list(number, "/Documents").expect("list");
        assert_eq!(entries.len(), 1);
        assert!(entries[0].is_folder && entries[0].name == "Notes");
        let entries = list(number, &entries[0].path).expect("list");
        let expected = Entry {
            name: "Song.mp3".into(),
            path: "/Documents/Notes/Song.mp3".into(),
            is_folder: false,
            size: song.len() as i64,
            modified: Some(1_700_000_000_123),
        };
        assert_eq!(entries, [expected]);
        assert!(list(number, "/Documents/None").is_err());

        let notes = ["/Documents/Notes".to_owned()];
        save(number, &notes, &here).expect("save");
        let saved = here.join("Notes");
        assert_eq!(fs::read(saved.join("Song.mp3")).expect("read"), song);
        assert_eq!(fs::read_dir(&saved).expect("list").count(), 1);

        delete(number, &notes).expect("delete");
        assert!(!device.join("Documents").join("Notes").exists());
        assert!(delete(number, &notes).is_err());
        let missing = ["no such file".to_owned()];
        assert!(add_files(number, &missing, "/Documents").is_err());
        assert_eq!(list(number, "/Documents").expect("list"), []);

        close(number);
        assert!(list(number, "/Documents").is_err());
        fs::remove_dir_all(&base).expect("remove");
    }

    #[test]
    fn closing_ends_a_copy() {
        let base = std::env::temp_dir().join(format!("rise-closing-{}", std::process::id()));
        fs::create_dir_all(&base).expect("folder");
        fs::write(base.join("a.txt"), b"a").expect("write");
        let files = pretend::folder(&base);
        let session = Session {
            files: &files,
            closed: &AtomicBool::new(true),
        };
        assert!(session.save("/a.txt", &base.join("elsewhere")).is_err());
        assert!(session.delete("/a.txt").is_err());
        assert!(base.join("a.txt").exists());
        fs::remove_dir_all(&base).expect("remove");
    }
}
