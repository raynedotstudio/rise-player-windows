//! What the properties window shows of a file and saves to it, beyond what is in its tags.

use std::collections::BTreeSet;
use std::fs::{self, FileTimes, Metadata};
use std::io;
use std::path::{Path, PathBuf};
use std::time::{Duration, SystemTime, UNIX_EPOCH};

use serde::{Deserialize, Serialize};

use super::subtitles::{self, New};
use super::{details_of, open, write, Details, Edit};
use crate::error::{CoreError, CoreResult};

/// The sound files whose tags can hold lyrics.
const WITH_LYRICS: [&str; 16] = [
    "mp3", "flac", "ogg", "oga", "opus", "spx", "m4a", "aac", "wma", "wav", "aif", "aiff", "ape",
    "wv", "mpc", "tak",
];

/// What the player knows of an item. It stands in for what the file does not say.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct Playing {
    pub path: String,
    pub title: String,
    pub artist: String,
    pub album: String,
    pub lyrics: String,
    pub is_video: bool,
    pub is_stream: bool,
    /// Whether it has a cover, so that the file's is not needed.
    pub has_artwork: bool,
}

#[derive(Debug, Clone, Default, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Shown {
    pub details: Details,
    /// Whether it is a file that can be edited.
    pub is_local: bool,
    pub holds_lyrics: bool,
    pub file_name: String,
    /// `FLAC`. Blank for a stream, and for a name without an ending.
    pub kind: String,
    pub folder: String,
    #[serde(flatten)]
    pub facts: Facts,
}

/// None is not known.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Facts {
    pub bytes: Option<u64>,
    /// Unix milliseconds.
    pub created_ms: Option<i64>,
    pub modified_ms: Option<i64>,
}

fn unix_ms(time: io::Result<SystemTime>) -> Option<i64> {
    let time = time.ok()?;
    match time.duration_since(UNIX_EPOCH) {
        Ok(since) => i64::try_from(since.as_millis()).ok(),
        Err(before) => i64::try_from(before.duration().as_millis())
            .ok()
            .map(|ms| -ms),
    }
}

impl From<Metadata> for Facts {
    fn from(file: Metadata) -> Self {
        Self {
            bytes: Some(file.len()),
            created_ms: unix_ms(file.created()),
            modified_ms: unix_ms(file.modified()),
        }
    }
}

fn kind_of(path: &Path) -> String {
    let ending = path.extension().unwrap_or_default();
    ending.to_string_lossy().to_uppercase()
}

fn folder_of(path: &Path) -> PathBuf {
    path.parent().unwrap_or(path).to_path_buf()
}

impl Playing {
    /// Never fails: a file that is gone, or in use, shows what the player knows.
    pub fn shown(&self) -> Shown {
        let path = Path::new(&self.path);
        let is_local = !self.is_stream && path.is_file();
        let kind = if self.is_stream {
            String::new()
        } else {
            kind_of(path)
        };
        let mut details = if is_local {
            details_of(path, !self.has_artwork).unwrap_or_default()
        } else {
            Details::default()
        };
        for (own, known) in [
            (&mut details.title, &self.title),
            (&mut details.artist, &self.artist),
            (&mut details.album, &self.album),
            (&mut details.lyrics, &self.lyrics),
        ] {
            if own.trim().is_empty() {
                own.clone_from(known);
            }
        }
        let name = path.file_name().filter(|_| !self.is_stream);
        let folder = if self.is_stream {
            self.path.clone()
        } else {
            folder_of(path).display().to_string()
        };
        Shown {
            details,
            is_local,
            holds_lyrics: is_local
                && !self.is_video
                && WITH_LYRICS.contains(&kind.to_lowercase().as_str()),
            file_name: name.map_or_else(|| self.path.clone(), |n| n.to_string_lossy().into_owned()),
            kind,
            folder,
            facts: fs::metadata(path)
                .ok()
                .filter(|_| is_local)
                .map(Facts::from)
                .unwrap_or_default(),
        }
    }
}

/// What the user changed in the window.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct Save {
    pub path: String,
    pub is_video: bool,
    pub edit: Edit,
    pub subtitles: Option<SubtitleEdit>,
    /// Unix milliseconds.
    pub created_ms: Option<i64>,
    pub modified_ms: Option<i64>,
}

#[derive(Debug, Clone, Default, Deserialize)]
#[serde(default)]
pub struct SubtitleEdit {
    pub remove: Vec<u64>,
    pub add: Vec<New>,
}

/// The window of a video does not show these, so they stay as they are.
fn for_video(edit: Edit) -> Edit {
    Edit {
        album: None,
        album_artist: None,
        conductor: None,
        grouping: None,
        lyrics: None,
        track: None,
        track_count: None,
        disc: None,
        disc_count: None,
        beats_per_minute: None,
        ..edit
    }
}

impl Save {
    /// False, with the file as it was, when its tags are not known here.
    pub fn run(self) -> CoreResult<bool> {
        let path = Path::new(&self.path);
        let edit = if self.is_video {
            for_video(self.edit)
        } else {
            self.edit
        };
        match write(path, &edit) {
            Err(CoreError::Unsupported(_)) => return Ok(false),
            written => written?,
        }
        // Last, so that trying again after a failure does not put them in twice.
        if let Some(edit) = &self.subtitles {
            subtitles::edit(path, &edit.remove, &edit.add)?;
        }
        if self.created_ms.is_some() || self.modified_ms.is_some() {
            set_dates(path, self.created_ms, self.modified_ms)?;
        }
        Ok(true)
    }
}

fn time_at(unix_ms: i64) -> SystemTime {
    let ms = Duration::from_millis(unix_ms.unsigned_abs());
    if unix_ms < 0 {
        UNIX_EPOCH - ms
    } else {
        UNIX_EPOCH + ms
    }
}

/// Linux keeps when a file was made to itself, so there only the other date is set.
fn set_dates(path: &Path, created_ms: Option<i64>, modified_ms: Option<i64>) -> CoreResult<()> {
    let mut times = FileTimes::new();
    if let Some(ms) = created_ms {
        times = with_created(times, time_at(ms));
    }
    if let Some(ms) = modified_ms {
        times = times.set_modified(time_at(ms));
    }
    let set = open(path, true)?.set_times(times);
    set.map_err(|e| CoreError::io(path, e))
}

#[cfg(windows)]
fn with_created(times: FileTimes, at: SystemTime) -> FileTimes {
    std::os::windows::fs::FileTimesExt::set_created(times, at)
}

#[cfg(target_os = "macos")]
fn with_created(times: FileTimes, at: SystemTime) -> FileTimes {
    std::os::macos::fs::FileTimesExt::set_created(times, at)
}

#[cfg(not(any(windows, target_os = "macos")))]
fn with_created(times: FileTimes, _: SystemTime) -> FileTimes {
    times
}

impl Edit {
    /// What is not as it was `before`. Another window that is open for the same song then does not
    /// lose what it saved.
    #[must_use]
    pub fn since(mut self, before: &Self) -> Self {
        for (now, was) in self.texts_mut().into_iter().zip(before.clone().texts_mut()) {
            if now.as_deref().unwrap_or_default() == was.as_deref().unwrap_or_default() {
                *now = None;
            }
        }
        if self.rating == before.rating {
            self.rating = None;
        }
        self
    }

    /// All but the artwork, which is only there when it has changed.
    fn texts_mut(&mut self) -> [&mut Option<String>; 30] {
        [
            &mut self.title,
            &mut self.subtitle,
            &mut self.artist,
            &mut self.album,
            &mut self.album_artist,
            &mut self.composers,
            &mut self.conductor,
            &mut self.genres,
            &mut self.grouping,
            &mut self.copyright,
            &mut self.comment,
            &mut self.lyrics,
            &mut self.description,
            &mut self.directors,
            &mut self.producers,
            &mut self.writers,
            &mut self.publisher,
            &mut self.encoded_by,
            &mut self.age_rating,
            &mut self.keywords,
            &mut self.show,
            &mut self.network,
            &mut self.season,
            &mut self.episode,
            &mut self.year,
            &mut self.track,
            &mut self.track_count,
            &mut self.disc,
            &mut self.disc_count,
            &mut self.beats_per_minute,
        ]
    }
}

/// What the files of an album are like together.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Together {
    /// The folder that holds them all, also when each disc has its own. None when there is none.
    pub folder: Option<String>,
    /// `FLAC`, `MP3`.
    pub kinds: Vec<String>,
    /// How many of them are there, and what those take up together.
    pub found: usize,
    /// The first date of any, and the last.
    #[serde(flatten)]
    pub facts: Facts,
}

pub(super) fn together(paths: &[String]) -> Together {
    let paths: Vec<&Path> = paths.iter().map(Path::new).collect();
    let kinds: BTreeSet<String> = paths.iter().map(|path| kind_of(path)).collect();
    let files = paths.iter().filter(|path| path.is_file());
    let facts: Vec<Facts> = files
        .filter_map(|path| fs::metadata(path).ok())
        .map(Facts::from)
        .collect();
    let folders = paths.iter().map(|path| folder_of(path));
    let folder = folders.reduce(|all, one| shared_folder(&all, &one));
    let folder = folder.map(|folder| folder.display().to_string());
    Together {
        folder: folder.filter(|folder| !folder.is_empty()),
        kinds: kinds.into_iter().collect(),
        found: facts.len(),
        facts: Facts {
            bytes: (!facts.is_empty()).then(|| facts.iter().filter_map(|f| f.bytes).sum()),
            created_ms: facts.iter().filter_map(|f| f.created_ms).min(),
            modified_ms: facts.iter().filter_map(|f| f.modified_ms).max(),
        },
    }
}

fn shared_folder(first: &Path, second: &Path) -> PathBuf {
    let is_same = |a: &std::ffi::OsStr, b: &std::ffi::OsStr| {
        // Windows does not tell capitals apart in names.
        a == b
            || (cfg!(windows)
                && a.to_string_lossy().to_lowercase() == b.to_string_lossy().to_lowercase())
    };
    let parts = first.components().zip(second.components());
    parts
        .take_while(|(a, b)| is_same(a.as_os_str(), b.as_os_str()))
        .map(|(a, _)| a)
        .collect()
}

#[cfg(test)]
mod tests {
    use super::super::tests::{full, mp3, Folder};
    use super::*;

    #[test]
    fn the_player_fills_in_what_the_file_does_not_say() {
        let folder = Folder::new("window_shown");
        let path = folder.file("Song.mp3", &mp3());
        let playing = Playing {
            path: path.display().to_string(),
            title: "Known".into(),
            album: "Also known".into(),
            ..Playing::default()
        };
        let shown = playing.shown();
        assert_eq!(shown.details.title, "Known");
        assert!(shown.is_local && shown.holds_lyrics);
        assert_eq!(
            (shown.file_name.as_str(), shown.kind.as_str()),
            ("Song.mp3", "MP3")
        );
        assert_eq!(Path::new(&shown.folder), path.parent().expect("a folder"));
        assert_eq!(shown.facts.bytes, Some(mp3().len() as u64));

        write(&path, &full()).expect("written");
        assert_eq!(playing.shown().details.title, "Title");
        let film = Playing {
            is_video: true,
            ..playing
        };
        assert!(!film.shown().holds_lyrics);
    }

    #[test]
    fn a_stream_is_not_a_file() {
        let playing = Playing {
            path: "https://radio.test/live.mp3".into(),
            title: "Radio".into(),
            is_stream: true,
            ..Playing::default()
        };
        let shown = playing.shown();
        assert!(!shown.is_local && !shown.holds_lyrics);
        assert_eq!(shown.details.title, "Radio");
        assert_eq!(
            (shown.file_name, shown.folder),
            (playing.path.clone(), playing.path)
        );
        assert_eq!((shown.kind.as_str(), shown.facts), ("", Facts::default()));
    }

    #[test]
    fn saving_sets_the_dates_and_leaves_what_a_video_does_not_show() {
        let folder = Folder::new("window_save");
        let path = folder.file("Song.mp3", &mp3());
        let save = Save {
            path: path.display().to_string(),
            is_video: true,
            edit: full(),
            created_ms: Some(1_000_000_000_000),
            modified_ms: Some(1_100_000_000_000),
            ..Save::default()
        };
        assert!(save.run().expect("saved"));
        let shown = Playing {
            path: path.display().to_string(),
            ..Playing::default()
        }
        .shown();
        assert_eq!(shown.details.title, "Title");
        assert_eq!((shown.details.album.as_str(), shown.details.track), ("", 0));
        assert_eq!(shown.facts.modified_ms, Some(1_100_000_000_000));
        if cfg!(any(windows, target_os = "macos")) {
            assert_eq!(shown.facts.created_ms, Some(1_000_000_000_000));
        }
        let text = Save {
            path: folder.file("notes.txt", b"text").display().to_string(),
            ..Save::default()
        };
        assert!(!text.run().expect("left alone"));
    }

    #[test]
    fn only_what_changed_is_in_an_edit() {
        let before = Edit {
            title: Some("One".into()),
            album: None,
            year: Some("1999".into()),
            rating: Some(3.0),
            ..Edit::default()
        };
        let now = Edit {
            title: Some("Two".into()),
            album: Some(String::new()),
            year: Some(String::new()),
            ..before.clone()
        };
        let edit = now.since(&before);
        assert_eq!(edit.title.as_deref(), Some("Two"));
        assert_eq!((edit.album, edit.year), (None, Some(String::new())));
        assert_eq!(edit.rating, None);
    }

    #[test]
    fn discs_share_the_folder_above_them() {
        let folder = Folder::new("window_together");
        let first = folder.file("1.mp3", b"12");
        let root = first.parent().expect("a folder").to_path_buf();
        for disc in ["Disc 1", "Disc 2"] {
            fs::create_dir_all(root.join(disc)).expect("made");
        }
        let paths = [root.join("Disc 1/a.mp3"), root.join("Disc 2/b.flac")];
        for path in &paths {
            fs::write(path, b"123").expect("written");
        }
        let mut paths: Vec<String> = paths.iter().map(|p| p.display().to_string()).collect();
        paths.push(root.join("Disc 2").join("gone.flac").display().to_string());
        let all = together(&paths);
        assert_eq!(all.folder.map(PathBuf::from), Some(root));
        assert_eq!(all.kinds, ["FLAC", "MP3"]);
        assert_eq!((all.found, all.facts.bytes), (2, Some(6)));
        assert_eq!(together(&["a/1.mp3".into(), "b/2.mp3".into()]).folder, None);
    }
}
