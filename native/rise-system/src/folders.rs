//! The folders the computer itself keeps music and videos in, and those the app keeps its own files in.

use std::path::PathBuf;

/// What released versions named theirs.
const APP: &str = "RiseMediaPlayer";

/// Those there are, music first.
pub fn media() -> Vec<PathBuf> {
    let folders = sys::media().into_iter().flatten();
    folders.filter(|folder| folder.is_absolute()).collect()
}

/// Where programs of this user keep their files on this computer, such as `~/.local/share`.
pub fn local() -> PathBuf {
    let found = sys::local().filter(|folder| folder.is_absolute());
    found.unwrap_or_else(std::env::temp_dir)
}

/// For what can be made or fetched again, such as pictures.
pub fn data() -> PathBuf {
    local().join(APP)
}

/// For what only lasts for a while. The system clears it at times.
pub fn passing() -> PathBuf {
    std::env::temp_dir().join(APP)
}

/// For what the system may clear at any time.
pub fn cache() -> PathBuf {
    sys::cache().unwrap_or_else(passing)
}

/// For what the equaliser app reads and writes too.
pub fn shared() -> PathBuf {
    sys::shared().unwrap_or_else(data)
}

/// For what the user would miss: the settings and playlists, and the logs with them.
pub fn state() -> PathBuf {
    sys::state().unwrap_or_else(data)
}

#[cfg(windows)]
mod sys {
    use std::path::PathBuf;

    use windows::core::{h, GUID};
    use windows::Storage::{ApplicationData, StorageFolder};
    use windows::Win32::System::Com::CoTaskMemFree;
    use windows::Win32::UI::Shell::{
        FOLDERID_LocalAppData, FOLDERID_Music, FOLDERID_Videos, SHGetKnownFolderPath,
        KF_FLAG_DEFAULT,
    };

    pub fn media() -> [Option<PathBuf>; 2] {
        [&FOLDERID_Music, &FOLDERID_Videos].map(known)
    }

    pub fn local() -> Option<PathBuf> {
        known(&FOLDERID_LocalAppData)
    }

    /// The folder Windows gives an installed app, and deletes with it. A program that was not installed
    /// has none.
    pub fn state() -> Option<PathBuf> {
        of_app(ApplicationData::LocalFolder)
    }

    pub fn cache() -> Option<PathBuf> {
        of_app(ApplicationData::LocalCacheFolder)
    }

    pub fn shared() -> Option<PathBuf> {
        of_app(|data| data.GetPublisherCacheFolder(h!("RiseEqualiser")))
    }

    fn of_app(
        which: impl Fn(&ApplicationData) -> windows::core::Result<StorageFolder>,
    ) -> Option<PathBuf> {
        let folder = which(&ApplicationData::Current().ok()?).ok()?;
        Some(PathBuf::from(folder.Path().ok()?.to_os_string()))
    }

    fn known(folder: &GUID) -> Option<PathBuf> {
        // SAFETY: the folder is a constant, and no other user is asked about.
        let path = unsafe { SHGetKnownFolderPath(folder, KF_FLAG_DEFAULT, None) }.ok()?;
        // SAFETY: Windows gave a terminated string.
        let text = unsafe { path.to_string() };
        // SAFETY: the string is ours to free, and has been copied.
        unsafe { CoTaskMemFree(Some(path.0.cast_const().cast())) };
        text.ok().map(PathBuf::from)
    }
}

#[cfg(not(windows))]
mod sys {
    use std::path::{Path, PathBuf};

    pub fn media() -> [Option<PathBuf>; 2] {
        let Some(home) = std::env::var_os("HOME").map(PathBuf::from) else {
            return [None, None];
        };
        if cfg!(target_os = "macos") {
            return [Some(home.join("Music")), Some(home.join("Movies"))];
        }
        // The desktop lets the user move and rename these, and notes where they are.
        let config =
            std::env::var_os("XDG_CONFIG_HOME").map_or_else(|| home.join(".config"), PathBuf::from);
        let notes = std::fs::read_to_string(config.join("user-dirs.dirs")).unwrap_or_default();
        [("MUSIC", "Music"), ("VIDEOS", "Videos")].map(|(name, usual)| {
            Some(noted(&notes, name, &home).unwrap_or_else(|| home.join(usual)))
        })
    }

    pub fn local() -> Option<PathBuf> {
        let home = PathBuf::from(std::env::var_os("HOME")?);
        if cfg!(target_os = "macos") {
            return Some(home.join("Library/Application Support"));
        }
        let chosen = std::env::var_os("XDG_DATA_HOME").filter(|folder| !folder.is_empty());
        Some(chosen.map_or_else(|| home.join(".local/share"), PathBuf::from))
    }

    /// There it is all in one place.
    pub fn state() -> Option<PathBuf> {
        None
    }

    pub fn cache() -> Option<PathBuf> {
        None
    }

    pub fn shared() -> Option<PathBuf> {
        None
    }

    /// Reads a line such as `XDG_MUSIC_DIR="$HOME/Music"`.
    fn noted(notes: &str, name: &str, home: &Path) -> Option<PathBuf> {
        let key = format!("XDG_{name}_DIR=");
        let path = notes
            .lines()
            .find_map(|line| line.trim().strip_prefix(&key))?;
        let path = path.trim().trim_matches('"');
        Some(match path.strip_prefix("$HOME") {
            Some(rest) => home.join(rest.trim_start_matches('/')),
            None => PathBuf::from(path),
        })
    }

    #[cfg(test)]
    mod tests {
        use super::*;

        #[test]
        fn a_moved_folder_is_found() {
            let notes = "# notes\nXDG_MUSIC_DIR=\"$HOME/Musik\"\nXDG_VIDEOS_DIR=\"/mnt/films\"\n";
            let home = Path::new("/home/a");
            let at = |name| noted(notes, name, home);
            assert_eq!(at("MUSIC"), Some("/home/a/Musik".into()));
            assert_eq!(at("VIDEOS"), Some("/mnt/films".into()));
            assert_eq!(at("PICTURES"), None);
        }
    }
}

#[cfg(test)]
mod app_tests {
    use super::*;

    #[test]
    fn the_app_has_folders_of_its_own() {
        assert!(local().is_absolute() && data().starts_with(local()));
        assert!(data().ends_with(APP) && passing().ends_with(APP));
        // The tests are not an installed app.
        assert_eq!(state(), data());
    }
}
