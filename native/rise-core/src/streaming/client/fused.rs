//! The fused library: the songs saved in the listener's libraries on the services they are signed in
//! to, which the app adds to its own. They are read in the background and kept on disk, so that they
//! are there at once on the next start, even offline.

use std::collections::HashMap;
use std::path::PathBuf;
use std::sync::Arc;

use serde::Serialize;

use super::details::TrackDetails;
use super::saved_library::LibraryProgress;
use super::{Answer, Client};
use crate::streaming::model::{LibrarySong, Provider};
use crate::tasks::{lock, Task};

/// What a service's part of the fused library is doing, for the shell to show.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct LibraryStatus {
    /// Whose library it is; `None` while it adds nothing.
    pub provider: Option<Provider>,
    /// How many songs there are, or have been read so far.
    pub song_count: usize,
    pub is_reading: bool,
    /// The last read failed. The songs of the one before it stay.
    pub read_failed: bool,
    /// How many songs a read will bring, or 0 while that is not known.
    pub total: usize,
}

/// A service's library, with its songs by path.
#[derive(Debug)]
pub struct FusedSongs {
    pub provider: Provider,
    pub songs: Vec<LibrarySong>,
    places: HashMap<String, usize>,
}

impl FusedSongs {
    fn new(provider: Provider, songs: Vec<LibrarySong>) -> Arc<Self> {
        let places = songs.iter().enumerate();
        let places = places.map(|(at, song)| (song.path.clone(), at)).collect();
        Arc::new(Self {
            provider,
            songs,
            places,
        })
    }

    pub fn song(&self, path: &str) -> Option<&LibrarySong> {
        self.places.get(path).map(|at| &self.songs[*at])
    }
}

/// A read that is running. It has no task until it first has to wait.
#[derive(Debug)]
struct Reading {
    id: u64,
    task: Option<Arc<Task>>,
}

/// One service's part.
#[derive(Debug, Default)]
struct Part {
    songs: Option<Arc<FusedSongs>>,
    /// The songs there were last. The queue may still have some after a sign-out.
    known: Option<Arc<FusedSongs>>,
    reading: Option<Reading>,
    /// Counts the sign-outs, so that nothing from before one comes back after it.
    sign_outs: u64,
    status: LibraryStatus,
}

#[derive(Debug, Default)]
pub(super) struct Fused {
    is_on: bool,
    is_started: bool,
    /// Where pictures go whose links would stop working.
    covers: PathBuf,
    parts: [Part; 2],
    reads: u64,
}

impl Fused {
    fn part(&mut self, provider: Provider) -> &mut Part {
        &mut self.parts[provider as usize]
    }
}

impl Client {
    /// Turns the fused library on or off, and says where to keep the covers that would be lost
    /// otherwise. The first call reads the library that was saved, so it belongs on a thread that
    /// can wait. Turning it on reads the library from the service again.
    pub fn fuse_library(self: &Arc<Self>, is_on: bool, covers: PathBuf) {
        let (is_first, has_changed) = {
            let mut fused = lock(&self.fused);
            fused.covers = covers;
            let has_changed = std::mem::replace(&mut fused.is_on, is_on) != is_on;
            (!std::mem::replace(&mut fused.is_started, true), has_changed)
        };
        let providers = self.signed_in_providers();
        if is_first {
            self.load_fused(&providers);
        } else if has_changed {
            if !is_on {
                self.stop_reading();
            }
            self.shell().library_changed();
            for provider in providers {
                self.settle(provider);
                self.read_if_wanted(provider);
            }
        }
    }

    fn load_fused(self: &Arc<Self>, providers: &[Provider]) {
        let mut outdated = Vec::new();
        for &provider in providers {
            let sign_outs = lock(&self.fused).part(provider).sign_outs;
            let saved = self.saved_library(provider);
            if saved.as_ref().map_or(true, |saved| saved.is_outdated) {
                outdated.push(provider);
            }
            let songs = saved.map(|saved| FusedSongs::new(provider, saved.songs));
            let mut fused = lock(&self.fused);
            let part = fused.part(provider);
            // It may have been read, or signed out of, meanwhile.
            if part.songs.is_none() && part.sign_outs == sign_outs {
                part.known.clone_from(&songs);
                part.songs = songs;
            }
        }
        self.shell().library_changed();
        for &provider in providers {
            if lock(&self.fused).part(provider).reading.is_some() {
                continue;
            }
            self.settle(provider);
            if outdated.contains(&provider) {
                self.read_if_wanted(provider);
            }
        }
    }

    /// The songs to add to the library, a list for each service that is signed in to. The service
    /// that the listener wants first is first. None while the fused library is off.
    pub fn fused_songs(&self) -> Vec<Arc<FusedSongs>> {
        let providers = self.signed_in_providers();
        let mut fused = lock(&self.fused);
        if !fused.is_on {
            return Vec::new();
        }
        providers
            .into_iter()
            .filter_map(|provider| fused.part(provider).songs.clone())
            .collect()
    }

    pub(super) fn fused_songs_of(&self, provider: Provider) -> Option<Arc<FusedSongs>> {
        let mut all = self.fused_songs().into_iter();
        all.find(|songs| songs.provider == provider)
    }

    /// What each service's part is doing, for those that are signed in to.
    pub fn library_statuses(&self) -> Vec<LibraryStatus> {
        let providers = self.signed_in_providers();
        let mut fused = lock(&self.fused);
        let statuses = providers.into_iter().map(|p| fused.part(p).status.clone());
        statuses
            .filter(|status| status.provider.is_some())
            .collect()
    }

    /// The one to show where there is room for one: what is being read, or else the first.
    pub fn library_status(&self) -> LibraryStatus {
        let mut all = self.library_statuses();
        let shown = all.iter().position(|status| status.is_reading).unwrap_or(0);
        if all.is_empty() {
            return LibraryStatus::default();
        }
        all.swap_remove(shown)
    }

    /// The services whose songs are in the library now.
    pub fn fused_providers(&self) -> Vec<Provider> {
        let all = self.fused_songs().into_iter();
        all.filter(|fused| !fused.songs.is_empty())
            .map(|fused| fused.provider)
            .collect()
    }

    /// The cover of a song that is or was in the fused library.
    pub fn library_cover(&self, path: &str) -> Option<String> {
        self.fused_song(path, |song| song.artwork_url.clone())?
            .filter(|url| !url.trim().is_empty())
    }

    pub(super) fn fused_details(&self, path: &str) -> Option<TrackDetails> {
        self.fused_song(path, |song| TrackDetails {
            title: song.title.clone(),
            artist: song.artist.clone(),
            album: song.album.clone(),
            artwork_url: song.artwork_url.clone(),
            ..TrackDetails::default()
        })
    }

    fn fused_song<T>(&self, path: &str, read: impl FnOnce(&LibrarySong) -> T) -> Option<T> {
        let fused = lock(&self.fused);
        let mut known = fused.parts.iter().filter_map(|part| part.known.as_ref());
        known.find_map(|songs| songs.song(path)).map(read)
    }

    /// Somebody signed in to a service, or out of it.
    pub(super) fn library_follows(self: &Arc<Self>, provider: Provider) {
        if self.has_signed_in(provider) {
            self.read_if_wanted(provider);
            return;
        }
        self.stop_reading_of(provider);
        self.forget_library(provider);
        let had_songs = {
            let mut fused = lock(&self.fused);
            let part = fused.part(provider);
            part.sign_outs += 1;
            part.songs.take().is_some()
        };
        if had_songs {
            self.shell().library_changed();
        }
        self.settle(provider);
    }

    /// Ends what runs in the background, before the client is let go of.
    pub fn close(&self) {
        self.stop_reading();
        self.close_players();
    }

    fn stop_reading(&self) {
        self.stop_reading_of(Provider::AppleMusic);
        self.stop_reading_of(Provider::Spotify);
    }

    fn stop_reading_of(&self, provider: Provider) {
        let reading = lock(&self.fused).part(provider).reading.take();
        if let Some(task) = reading.and_then(|reading| reading.task) {
            task.cancel();
        }
    }

    fn read_if_wanted(self: &Arc<Self>, provider: Provider) {
        let (id, covers, before) = {
            let mut fused = lock(&self.fused);
            if !fused.is_on {
                return;
            }
            fused.reads += 1;
            let id = fused.reads;
            let part = fused.part(provider);
            let before = part.reading.replace(Reading { id, task: None });
            part.status = LibraryStatus {
                provider: Some(provider),
                is_reading: true,
                ..LibraryStatus::default()
            };
            (id, fused.covers.clone(), before)
        };
        if let Some(task) = before.and_then(|reading| reading.task) {
            task.cancel();
        }
        self.shell().library_status_changed();

        let client = Arc::clone(self);
        let task = Task::start(async move {
            let told = Arc::clone(&client);
            let progress = move |step: LibraryProgress<'_>| match step {
                LibraryProgress::Read { count, total } => {
                    told.tell_progress(id, provider, count, total);
                }
                LibraryProgress::Songs { songs } => told.keep_read(id, provider, songs.to_vec()),
            };
            let answer = client.refresh_library(provider, covers, progress).await;
            client.end_reading(id, provider, answer);
        });
        let is_running = {
            let mut fused = lock(&self.fused);
            let reading = fused.part(provider).reading.as_mut();
            let reading = reading.filter(|reading| reading.id == id);
            reading
                .map(|reading| reading.task = Some(Arc::clone(&task)))
                .is_some()
        };
        // It may be over already, or have been stopped on another thread meanwhile.
        if !is_running {
            task.cancel();
        }
    }

    fn tell_progress(&self, id: u64, provider: Provider, count: usize, total: usize) {
        {
            let mut fused = lock(&self.fused);
            let part = fused.part(provider);
            if !part.reading.as_ref().is_some_and(|now| now.id == id) {
                return;
            }
            part.status.song_count = count;
            part.status.total = total;
        }
        self.shell().library_status_changed();
    }

    /// Makes the songs of a read the current ones, unless it was stopped. Pages are only told of
    /// songs that differ from the ones they have.
    fn keep_read(&self, id: u64, provider: Provider, songs: Vec<LibrarySong>) {
        let read = FusedSongs::new(provider, songs);
        let has_changed = {
            let mut fused = lock(&self.fused);
            let part = fused.part(provider);
            if !part.reading.as_ref().is_some_and(|now| now.id == id) {
                return;
            }
            let now = part.songs.as_ref();
            let is_same = now.is_some_and(|now| now.songs == read.songs);
            if !is_same {
                part.known = Some(Arc::clone(&read));
                part.songs = Some(read);
            }
            !is_same
        };
        if has_changed {
            self.shell().library_changed();
        }
        self.settle(provider);
    }

    fn end_reading(&self, id: u64, provider: Provider, answer: Answer<Vec<LibrarySong>>) {
        let problem = match answer {
            Ok(Some(songs)) => {
                self.keep_read(id, provider, songs);
                None
            }
            Ok(None) => Some("it gave no answer".to_owned()),
            Err(error) => Some(error.to_string()),
        };
        let is_current = {
            let mut fused = lock(&self.fused);
            let part = fused.part(provider);
            part.reading.take_if(|now| now.id == id).is_some()
        };
        let Some(problem) = problem.filter(|_| is_current) else {
            return;
        };
        self.net.log(format!(
            "The {provider:?} library could not be read, so the saved one stays: {problem}"
        ));
        let songs = self.fused_songs_of(provider);
        let song_count = songs.map_or(0, |fused| fused.songs.len());
        lock(&self.fused).part(provider).status = LibraryStatus {
            provider: Some(provider),
            song_count,
            read_failed: true,
            ..LibraryStatus::default()
        };
        self.shell().library_status_changed();
    }

    /// Shows what there is of a service, once nothing is being read.
    fn settle(&self, provider: Provider) {
        let status = self
            .fused_songs_of(provider)
            .map_or_else(LibraryStatus::default, |f| LibraryStatus {
                provider: Some(f.provider),
                song_count: f.songs.len(),
                ..LibraryStatus::default()
            });
        lock(&self.fused).part(provider).status = status;
        self.shell().library_status_changed();
    }
}
