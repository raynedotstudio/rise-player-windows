//! The listener's library on a service, kept on disk, so the app shows it at once on the next start
//! and even offline.

use std::collections::{BTreeMap, HashMap, HashSet};
use std::fs;
use std::path::{Path, PathBuf};
use std::sync::Arc;

use serde::{Deserialize, Serialize};
use url::Url;

use super::net::Priority;
use super::{now_ms, Answer, Client};
use crate::files;
use crate::streaming::covers::{self, CoverSource};
use crate::streaming::model::{LibrarySong, Provider};
use crate::tasks::lock;
use crate::text::{format_time, time_ms};

/// 1: Apple Music songs carry their catalogue song's year and genre. 2: covers that expire are
/// replaced. One saved in an older form is read again.
const FORM: i32 = 2;
const HOUR_MS: i64 = 60 * 60 * 1000;
const RECENT_MS: i64 = 6 * HOUR_MS;
const LOOK_AGAIN_FOR_COVERS_MS: i64 = 14 * 24 * HOUR_MS;
/// Covers are looked up behind everything else, with a rest between them, so that the pages being
/// used come first.
const COVER_PAUSE_MS: u64 = 120;

/// The library as the file has it. Released versions read and write these names, and the provider
/// as a number.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Stored {
    provider: u8,
    fetched_at: String,
    songs: Vec<StoredSong>,
    #[serde(default)]
    format: i32,
    /// The albums no cover could be found for, which are not looked up again until
    /// `coverless_until`.
    #[serde(default)]
    coverless: Option<Vec<String>>,
    #[serde(default)]
    coverless_until: String,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase", remote = "LibrarySong")]
struct SongAsStored {
    path: String,
    title: String,
    album: String,
    artist: String,
    genre: String,
    year: u32,
    track_number: u32,
    duration_ms: i64,
    added_ms: i64,
    #[serde(default)]
    artwork_url: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
struct StoredSong(#[serde(with = "SongAsStored")] LibrarySong);

fn number_of(provider: Provider) -> u8 {
    match provider {
        Provider::AppleMusic => 0,
        Provider::Spotify => 1,
    }
}

/// The library that was saved.
#[derive(Debug, Clone, PartialEq, Eq)]
pub(super) struct SavedLibrary {
    pub songs: Vec<LibrarySong>,
    /// Whether it should be read from the service again: it is a while old, say.
    pub is_outdated: bool,
}

/// How far reading a library has come.
#[derive(Debug, Clone, PartialEq, Eq)]
pub(super) enum LibraryProgress<'a> {
    /// `total` is 0 while it is not known.
    Read { count: usize, total: usize },
    /// It is all here, but for some covers, which can take minutes to find.
    Songs { songs: &'a [LibrarySong] },
}

struct Library {
    provider: Provider,
    fetched_at: i64,
    songs: Vec<LibrarySong>,
    coverless: HashSet<String>,
    coverless_until: i64,
}

fn sources(songs: &[LibrarySong]) -> Vec<CoverSource> {
    let source = |song: &LibrarySong| CoverSource {
        album: song.album.clone(),
        artist: song.artist.clone(),
        artwork_url: song.artwork_url.clone(),
    };
    songs.iter().map(source).collect()
}

fn fill(songs: &mut [LibrarySong], known: &HashMap<String, String>) {
    let covers = covers::fill(&sources(songs), known);
    for (song, cover) in songs.iter_mut().zip(covers) {
        if cover.is_some() {
            song.artwork_url = cover;
        }
    }
}

impl Library {
    fn into_stored(self) -> Stored {
        Stored {
            provider: number_of(self.provider),
            fetched_at: format_time(self.fetched_at),
            songs: self.songs.into_iter().map(StoredSong).collect(),
            format: FORM,
            coverless: Some(self.coverless.into_iter().collect()),
            coverless_until: format_time(self.coverless_until),
        }
    }
}

impl Client {
    fn library_file(&self, provider: Provider) -> PathBuf {
        self.folder.join(match provider {
            Provider::AppleMusic => "apple-music-library.json",
            Provider::Spotify => "spotify-library.json",
        })
    }

    /// Where the library was kept while there could only be one.
    fn only_library_file(&self) -> PathBuf {
        self.folder.join("streaming-library.json")
    }

    fn load_library(&self, provider: Provider) -> Option<Stored> {
        let library = self.load_from(&self.library_file(provider));
        library
            .or_else(|| self.load_from(&self.only_library_file()))
            .filter(|stored| stored.provider == number_of(provider))
    }

    fn load_from(&self, file: &Path) -> Option<Stored> {
        let json = fs::read(file).ok()?;
        serde_json::from_slice(&json)
            .map_err(|error| {
                self.net
                    .log(format!("The saved library could not be read: {error}"));
            })
            .ok()
    }

    fn delete_library(&self, file: &Path) {
        match fs::remove_file(file) {
            Err(error) if error.kind() != std::io::ErrorKind::NotFound => self
                .net
                .log(format!("The saved library could not be deleted: {error}")),
            _ => {}
        }
    }

    /// Deletes the file that could hold only one library, if it is this service's.
    fn delete_only_library(&self, provider: Provider) {
        let file = self.only_library_file();
        if file.exists()
            && self
                .load_from(&file)
                .is_some_and(|stored| stored.provider == number_of(provider))
        {
            self.delete_library(&file);
        }
    }

    /// The library of a service that was saved last.
    pub(super) fn saved_library(&self, provider: Provider) -> Option<SavedLibrary> {
        let stored = {
            let _held = lock(&self.library_reads);
            self.load_library(provider)?
        };
        let mut songs: Vec<_> = stored.songs.into_iter().map(|song| song.0).collect();
        // Covers kept as files go when the listener clears saved artwork.
        let mut lost: HashMap<String, bool> = HashMap::new();
        for song in &mut songs {
            let Some(url) = song
                .artwork_url
                .as_ref()
                .filter(|url| url.starts_with("file:"))
            else {
                continue;
            };
            let is_lost = *lost.entry(url.clone()).or_insert_with(|| {
                let file = Url::parse(url).ok().and_then(|url| url.to_file_path().ok());
                !file.is_some_and(|file| file.is_file())
            });
            if is_lost {
                song.artwork_url = None;
            }
        }
        Some(SavedLibrary {
            songs,
            is_outdated: lost.into_values().any(|is_lost| is_lost)
                || stored.format != FORM
                || now_ms() - time_ms(&stored.fetched_at) > RECENT_MS,
        })
    }

    /// Deletes a service's saved library. One that is being read is not saved after this.
    pub(super) fn forget_library(&self, provider: Provider) {
        let mut reads = lock(&self.library_reads);
        reads[provider as usize] += 1;
        self.delete_library(&self.library_file(provider));
        self.delete_only_library(provider);
    }

    /// Saves a library that was read as the `read`th; `false` when that was stopped meanwhile.
    fn keep_library(&self, read: u64, library: Library) -> bool {
        let provider = library.provider;
        let reads = lock(&self.library_reads);
        if reads[provider as usize] != read {
            return false;
        }
        let json = serde_json::to_vec(&library.into_stored()).unwrap_or_default();
        match files::write_whole(&self.library_file(provider), &json) {
            Ok(()) => self.delete_only_library(provider),
            Err(error) => self
                .net
                .log(format!("The library could not be saved: {error}")),
        }
        true
    }

    /// Reads the listener's library on a service and saves it, with a cover that lasts for as many
    /// albums as can be. Pictures that would stop working are kept in `covers`. `None` when the
    /// service could not be read; the library saved before then stays.
    pub(super) async fn refresh_library(
        self: &Arc<Self>,
        provider: Provider,
        covers: PathBuf,
        progress: impl Fn(LibraryProgress<'_>) + Send + Sync,
    ) -> Answer<Vec<LibrarySong>> {
        let read = {
            let mut reads = lock(&self.library_reads);
            reads[provider as usize] += 1;
            reads[provider as usize]
        };
        let songs = self
            .library(provider, |count, total| {
                progress(LibraryProgress::Read { count, total });
            })
            .await?;
        let Some(songs) = songs else {
            return Ok(None);
        };
        self.net.log(format!("Read {} library songs.", songs.len()));

        let before = {
            let _held = lock(&self.library_reads);
            self.load_library(provider)
        };
        let mut library = Library {
            provider,
            fetched_at: now_ms(),
            songs,
            coverless: HashSet::new(),
            coverless_until: 0,
        };
        if let Some(before) = before {
            let songs: Vec<_> = before.songs.into_iter().map(|song| song.0).collect();
            let known: BTreeMap<_, _> = covers::covers_by_album(&sources(&songs));
            library.coverless = before.coverless.into_iter().flatten().collect();
            library.coverless_until = time_ms(&before.coverless_until);
            fill(&mut library.songs, &known.into_iter().collect());
        }
        progress(LibraryProgress::Songs {
            songs: &library.songs,
        });
        let mut songs = library.songs.clone();
        let (mut coverless, mut coverless_until) =
            (library.coverless.clone(), library.coverless_until);
        let fetched_at = library.fetched_at;
        if !self.keep_library(read, library) {
            return Ok(Some(songs));
        }

        let look_again = now_ms() > coverless_until;
        if look_again {
            coverless.clear();
            coverless_until = now_ms() + LOOK_AGAIN_FOR_COVERS_MS;
        }
        let albums: Vec<CoverSource> = {
            let all = sources(&songs);
            let places = covers::albums_without_covers(&all);
            places
                .into_iter()
                .map(|place| all[place].clone())
                .filter(|song| {
                    let has_link = song.artwork_url.as_ref().is_some_and(|url| !url.is_empty());
                    has_link || !coverless.contains(&covers::album_key(&song.album, &song.artist))
                })
                .collect()
        };
        if albums.is_empty() {
            return Ok(Some(songs));
        }
        let mut found = HashMap::new();
        for album in &albums {
            let key = covers::album_key(&album.album, &album.artist);
            if let Some(file) = self.keep_cover(album, &key, &covers).await {
                found.insert(key, file);
            } else if provider == Provider::AppleMusic {
                let answer = self.album_cover(&album.album, &album.artist).await;
                if let Some(cover) = answer.cover {
                    found.insert(key, cover);
                } else if answer.answered {
                    coverless.insert(key);
                }
            }
            self.net.pause(COVER_PAUSE_MS).await;
        }
        self.net.log(format!(
            "Found covers for {} of {} library albums without one.",
            found.len(),
            albums.len()
        ));
        fill(&mut songs, &found);
        self.keep_library(
            read,
            Library {
                provider,
                fetched_at,
                songs: songs.clone(),
                coverless,
                coverless_until,
            },
        );
        Ok(Some(songs))
    }

    /// Keeps a picture as a file while its link works, and gives the file's address.
    async fn keep_cover(&self, album: &CoverSource, key: &str, folder: &Path) -> Option<String> {
        let url = album.artwork_url.as_deref()?;
        if Url::parse(url).ok()?.scheme() == "file" {
            return None;
        }
        let name = files::name_for(&format!("library-cover:{key}"));
        let file = folder.join(format!("{name}.img"));
        let file = self.keep_picture(url, Priority::List, file).await?;
        Url::from_file_path(file).ok().map(String::from)
    }
}
