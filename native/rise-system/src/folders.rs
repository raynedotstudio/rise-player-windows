//! The folders the computer itself keeps music and videos in.

use std::path::PathBuf;

/// Those there are, music first.
pub fn media() -> Vec<PathBuf> {
    let folders = sys::media().into_iter().flatten();
    folders.filter(|folder| folder.is_absolute()).collect()
}

#[cfg(windows)]
mod sys {
    use std::path::PathBuf;

    use windows::core::GUID;
    use windows::Win32::System::Com::CoTaskMemFree;
    use windows::Win32::UI::Shell::{
        FOLDERID_Music, FOLDERID_Videos, SHGetKnownFolderPath, KF_FLAG_DEFAULT,
    };

    pub fn media() -> [Option<PathBuf>; 2] {
        [&FOLDERID_Music, &FOLDERID_Videos].map(known)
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
