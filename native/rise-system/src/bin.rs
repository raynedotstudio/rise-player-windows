//! The recycle bin, from which the listener can still take back what the app removes.

use std::io::ErrorKind;
use std::path::Path;

use rise_core::{CoreError, CoreResult};

/// Moves each file to the bin on its own. Gives those that have no bin or are refused by it; they
/// stay where they are, so the listener can be asked before they are deleted for good.
pub fn take(files: &[String]) -> Vec<String> {
    let mut refused = Vec::new();
    for file in files {
        let Ok(path) = std::path::absolute(file) else {
            continue;
        };
        if path.is_file() && !sys::take(&path) {
            refused.push(path.to_string_lossy().into_owned());
        }
    }
    refused
}

/// Deletes files for good, as far as the first that cannot be. One that is gone already is no
/// problem; one that is marked as not to be changed is.
pub fn delete(files: &[String]) -> CoreResult<()> {
    for file in files {
        let path = Path::new(file);
        let is_locked = path
            .metadata()
            .is_ok_and(|about| about.permissions().readonly());
        let deleted = if is_locked {
            Err(ErrorKind::PermissionDenied.into())
        } else {
            std::fs::remove_file(path)
        };
        match deleted {
            Err(error) if error.kind() != ErrorKind::NotFound => {
                return Err(CoreError::io(path, error));
            }
            _ => {}
        }
    }
    Ok(())
}

#[cfg(windows)]
mod sys {
    use super::Path;
    use std::os::windows::ffi::OsStrExt;
    use std::path::Component;

    use windows::core::PCWSTR;
    use windows::Win32::UI::Shell::{
        SHFileOperationW, SHQueryRecycleBinW, FOF_ALLOWUNDO, FOF_NOCONFIRMATION, FOF_SILENT,
        FO_DELETE, SHFILEOPSTRUCTW, SHQUERYRBINFO,
    };

    /// With two zeros at the end, as Windows takes a list here.
    fn list_of(path: &Path) -> Vec<u16> {
        path.as_os_str().encode_wide().chain([0, 0]).collect()
    }

    pub fn take(path: &Path) -> bool {
        has_bin(path) && move_there(path)
    }

    /// Windows deletes for good where there is no bin, and calls that done. So this is asked first.
    fn has_bin(path: &Path) -> bool {
        let is_root =
            |part: &Component<'_>| matches!(part, Component::Prefix(_) | Component::RootDir);
        let root: std::path::PathBuf = path.components().take_while(is_root).collect();
        let root = list_of(&root);
        let mut about = SHQUERYRBINFO {
            cbSize: std::mem::size_of::<SHQUERYRBINFO>() as u32,
            ..Default::default()
        };
        // SAFETY: the text is terminated, and both outlive the call.
        unsafe { SHQueryRecycleBinW(PCWSTR(root.as_ptr()), &mut about) }.is_ok()
    }

    fn move_there(path: &Path) -> bool {
        let from = list_of(path);
        let mut work = SHFILEOPSTRUCTW {
            wFunc: FO_DELETE,
            pFrom: PCWSTR(from.as_ptr()),
            fFlags: (FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT).0 as u16,
            ..Default::default()
        };
        // SAFETY: the list ends with two zeros, and both outlive the call.
        let result = unsafe { SHFileOperationW(&mut work) };
        // Copied, as the fields are packed on x86.
        let is_aborted = work.fAnyOperationsAborted;
        result == 0 && !is_aborted.as_bool()
    }
}

#[cfg(target_os = "macos")]
mod sys {
    use super::Path;
    use objc2_foundation::{NSFileManager, NSString, NSURL};

    pub fn take(path: &Path) -> bool {
        let Some(path) = path.to_str() else {
            return false;
        };
        let url = NSURL::fileURLWithPath(&NSString::from_str(path));
        let files = NSFileManager::defaultManager();
        files
            .trashItemAtURL_resultingItemURL_error(&url, None)
            .is_ok()
    }
}

/// The bins as desktops agreed on them, in the "Trash specification" of freedesktop.org.
#[cfg(all(unix, not(target_os = "macos")))]
mod sys {
    use super::Path;
    use std::fs::{self, DirBuilder, OpenOptions};
    use std::io::{ErrorKind, Write};
    use std::os::unix::fs::{DirBuilderExt, MetadataExt};
    use std::path::PathBuf;

    use rise_core::text::encode_component;

    pub fn take(path: &Path) -> bool {
        // The folder's own address, so the bin is on the same drive as the file and not as a link to it.
        let folder = path.parent().and_then(|folder| folder.canonicalize().ok());
        let (Some(folder), Some(name)) = (folder, path.file_name()) else {
            return false;
        };
        let path = folder.join(name);
        // Moving is all this may do. A copy could fail halfway, and the bin of another drive can be full.
        bin_of(&folder).is_some_and(|bin| bin.take(&path))
    }

    struct Bin {
        folder: PathBuf,
        /// What the places of its files are written from. None for the bin at home, which has whole paths.
        drive: Option<PathBuf>,
    }

    fn bin_of(folder: &Path) -> Option<Bin> {
        let device = |path: &Path| fs::metadata(path).ok().map(|about| about.dev());
        let here = device(folder)?;
        // Not there yet, the bin at home will be on the drive of the first folder above it that is.
        let home = data_folder()?;
        if home.ancestors().find_map(device) == Some(here) {
            return Some(Bin {
                folder: home.join("Trash"),
                drive: None,
            });
        }
        let on_drive = folder
            .ancestors()
            .take_while(|above| device(above) == Some(here));
        let drive = on_drive.last()?;
        // SAFETY: a plain call.
        let user = unsafe { libc::getuid() };
        Some(Bin {
            folder: drive.join(format!(".Trash-{user}")),
            drive: Some(drive.to_owned()),
        })
    }

    fn data_folder() -> Option<PathBuf> {
        let folder = |name| std::env::var_os(name).map(PathBuf::from);
        let data = folder("XDG_DATA_HOME").filter(|data| data.is_absolute());
        data.or_else(|| folder("HOME").map(|home| home.join(".local/share")))
    }

    impl Bin {
        fn take(&self, path: &Path) -> bool {
            let (files, notes) = (self.folder.join("files"), self.folder.join("info"));
            let mut private = DirBuilder::new();
            private.recursive(true).mode(0o700);
            if private.create(&files).is_err() || private.create(&notes).is_err() {
                return false;
            }
            let Some((name, note)) = self.write_note(path, &notes) else {
                return false;
            };
            let is_moved = fs::rename(path, files.join(name)).is_ok();
            if !is_moved {
                let _ = fs::remove_file(note);
            }
            is_moved
        }

        /// Writes where the file was and when it went. Making the note also takes the name in the bin.
        fn write_note(&self, path: &Path, notes: &Path) -> Option<(String, PathBuf)> {
            const TRIES: u32 = 10_000;
            let place = match &self.drive {
                Some(drive) => path.strip_prefix(drive).ok()?,
                None => path,
            };
            let place: Vec<_> = place.to_str()?.split('/').map(encode_component).collect();
            let text = format!(
                "[Trash Info]\nPath={}\nDeletionDate={}\n",
                place.join("/"),
                now()?
            );
            let name = path.file_name()?.to_str()?;
            for number in 1..TRIES {
                let name = match number {
                    1 => name.to_owned(),
                    _ => format!("{name}.{number}"),
                };
                let note = notes.join(format!("{name}.trashinfo"));
                match OpenOptions::new().write(true).create_new(true).open(&note) {
                    Ok(mut file) => {
                        if file.write_all(text.as_bytes()).is_ok() {
                            return Some((name, note));
                        }
                        let _ = fs::remove_file(note);
                        return None;
                    }
                    Err(error) if error.kind() == ErrorKind::AlreadyExists => {}
                    Err(_) => return None,
                }
            }
            None
        }
    }

    /// The time here, as `2026-01-31T18:05:09`.
    fn now() -> Option<String> {
        // SAFETY: both are writable, and all zeros is a valid time.
        let time = unsafe {
            let now = libc::time(std::ptr::null_mut());
            let mut time: libc::tm = std::mem::zeroed();
            (!libc::localtime_r(&now, &mut time).is_null()).then_some(time)
        }?;
        Some(format!(
            "{:04}-{:02}-{:02}T{:02}:{:02}:{:02}",
            time.tm_year + 1900,
            time.tm_mon + 1,
            time.tm_mday,
            time.tm_hour,
            time.tm_min,
            time.tm_sec
        ))
    }

    #[cfg(test)]
    mod tests {
        use super::*;

        #[test]
        fn a_file_goes_to_the_bin_with_a_note_of_where_it_was() {
            let folder = std::env::temp_dir().join(format!("rise-bin-{}", std::process::id()));
            let song = folder.join("My song.mp3");
            let bin = Bin {
                folder: folder.join("bin"),
                drive: Some(folder.clone()),
            };
            fs::create_dir_all(&folder).expect("folder");
            for text in ["first", "second"] {
                fs::write(&song, text).expect("written");
                assert!(bin.take(&song));
                assert!(!song.exists());
            }
            let read = |file: &str| fs::read_to_string(bin.folder.join(file)).expect(file);
            assert_eq!(read("files/My song.mp3"), "first");
            assert_eq!(read("files/My song.mp3.2"), "second");
            let note = read("info/My song.mp3.2.trashinfo");
            assert!(note.starts_with("[Trash Info]\nPath=My%20song.mp3\nDeletionDate=2"));

            // What cannot be moved leaves nothing behind.
            assert!(!bin.take(&folder.join("missing.mp3")));
            assert!(!bin.folder.join("info/missing.mp3.trashinfo").exists());
            fs::remove_dir_all(folder).expect("removed");
        }
    }
}

#[cfg(test)]
mod tests {
    #[test]
    fn a_file_that_is_not_there_is_left_out() {
        let files = [String::from("no such file"), String::new()];
        assert!(super::take(&files).is_empty());
    }

    #[test]
    fn files_are_deleted_unless_they_are_locked() {
        let folder = std::env::temp_dir().join(format!("rise-delete-{}", std::process::id()));
        std::fs::create_dir_all(&folder).expect("folder");
        let file = folder.join("a.mp3");
        std::fs::write(&file, b"a").expect("write");
        let files = [file.to_string_lossy().into_owned()];
        let lock = |on| {
            let mut may = file.metadata().expect("file").permissions();
            may.set_readonly(on);
            std::fs::set_permissions(&file, may).expect("permissions");
        };
        lock(true);
        assert!(super::delete(&files).is_err());
        assert!(file.is_file());
        lock(false);
        super::delete(&files).expect("deleted");
        assert!(!file.exists());
        super::delete(&files).expect("gone already");
        let _ = std::fs::remove_dir_all(&folder);
    }
}
