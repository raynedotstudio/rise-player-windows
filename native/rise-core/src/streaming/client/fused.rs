//! The fused library: the songs saved in the listener's library on the service they are signed in
//! to, which the app adds to its own. It is read in the background and kept on disk, so that it is
//! there at once on the next start, even offline.

use std::collections::HashMap;
use std::path::PathBuf;
use std::sync::Arc;

use serde::Serialize;

use super::details::TrackDetails;
use super::saved_library::LibraryProgress;
use super::{Answer, Client};
use crate::streaming::model::{LibrarySong, Provider};
use crate::tasks::{lock, Task};

/// What the fused library is doing, for the shell to show.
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

#[derive(Debug, Default)]
pub(super) struct Fused {
    is_on: bool,
    is_started: bool,
    /// Where pictures go whose links would stop working.
    covers: PathBuf,
    songs: Option<Arc<FusedSongs>>,
    /// The songs there were last. The queue may still have some after a sign-out.
    known: Option<Arc<FusedSongs>>,
    reading: Option<Reading>,
    reads: u64,
    /// Counts the sign-outs, so that nothing from before one comes back after it.
    sign_outs: u64,
    status: LibraryStatus,
}

impl Client {
    /// Turns the fused library on or off, and says where to keep the covers that would be lost
    /// otherwise. The first call reads the library that was saved, so it belongs on a thread that
    /// can wait. Turning it on reads the library from the service again.
    pub fn fuse_library(self: &Arc<Self>, is_on: bool, covers: PathBuf) {
        let (is_first, has_changed, sign_outs) = {
            let mut fused = lock(&self.fused);
            fused.covers = covers;
            let has_changed = std::mem::replace(&mut fused.is_on, is_on) != is_on;
            let is_first = !std::mem::replace(&mut fused.is_started, true);
            (is_first, has_changed, fused.sign_outs)
        };
        if is_first {
            self.load_fused(sign_outs);
        } else if has_changed {
            if !is_on {
                self.stop_reading();
            }
            self.shell().library_changed();
            self.settle();
            self.read_if_wanted();
        }
    }

    fn load_fused(self: &Arc<Self>, sign_outs: u64) {
        let saved = self.saved_library();
        let is_outdated = saved.as_ref().map_or(true, |saved| saved.is_outdated);
        let songs = saved.map(|saved| FusedSongs::new(saved.provider, saved.songs));
        let is_reading = {
            let mut fused = lock(&self.fused);
            // It may have been read, or signed out of, meanwhile.
            if fused.songs.is_none() && fused.sign_outs == sign_outs {
                fused.known.clone_from(&songs);
                fused.songs = songs;
            }
            fused.reading.is_some()
        };
        self.shell().library_changed();
        if !is_reading {
            self.settle();
            if is_outdated {
                self.read_if_wanted();
            }
        }
    }

    /// The songs to add to the library: `None` unless the fused library is on and the service they
    /// are from is signed in to.
    pub fn fused_songs(&self) -> Option<Arc<FusedSongs>> {
        let provider = self.signed_in_provider()?;
        let fused = lock(&self.fused);
        let songs = fused.songs.as_ref().filter(|_| fused.is_on)?;
        (songs.provider == provider).then(|| Arc::clone(songs))
    }

    pub fn library_status(&self) -> LibraryStatus {
        lock(&self.fused).status.clone()
    }

    /// The service whose songs are in the library now.
    pub fn fused_provider(&self) -> Option<Provider> {
        self.fused_songs()
            .filter(|fused| !fused.songs.is_empty())
            .map(|fused| fused.provider)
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
        fused.known.as_ref()?.song(path).map(read)
    }

    /// Somebody signed in to a service, or out of it.
    pub(super) fn library_follows(self: &Arc<Self>, provider: Provider) {
        if self.has_signed_in(provider) {
            self.read_if_wanted();
            return;
        }
        self.stop_reading();
        self.forget_library(provider);
        let had_songs = {
            let mut fused = lock(&self.fused);
            fused.sign_outs += 1;
            let is_its = |songs: &mut Arc<FusedSongs>| songs.provider == provider;
            fused.songs.take_if(is_its).is_some()
        };
        if had_songs {
            self.shell().library_changed();
        }
        self.settle();
        // The read that was stopped may have been the other service's.
        self.read_if_wanted();
    }

    /// Ends what runs in the background, before the client is let go of.
    pub fn close(&self) {
        self.stop_reading();
        self.close_players();
    }

    fn stop_reading(&self) {
        let reading = lock(&self.fused).reading.take();
        if let Some(task) = reading.and_then(|reading| reading.task) {
            task.cancel();
        }
    }

    fn read_if_wanted(self: &Arc<Self>) {
        let Some(provider) = self.signed_in_provider() else {
            return;
        };
        let (id, covers, before) = {
            let mut fused = lock(&self.fused);
            if !fused.is_on {
                return;
            }
            fused.reads += 1;
            let id = fused.reads;
            let before = fused.reading.replace(Reading { id, task: None });
            fused.status = LibraryStatus {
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
                LibraryProgress::Read { count, total } => told.tell_progress(id, count, total),
                LibraryProgress::Songs { songs } => told.keep_read(id, provider, songs.to_vec()),
            };
            let answer = client.refresh_library(provider, covers, progress).await;
            client.end_reading(id, provider, answer);
        });
        let is_running = {
            let mut fused = lock(&self.fused);
            let reading = fused.reading.as_mut().filter(|reading| reading.id == id);
            reading
                .map(|reading| reading.task = Some(Arc::clone(&task)))
                .is_some()
        };
        // It may be over already, or have been stopped on another thread meanwhile.
        if !is_running {
            task.cancel();
        }
    }

    fn tell_progress(&self, id: u64, count: usize, total: usize) {
        {
            let mut fused = lock(&self.fused);
            if !fused.reading.as_ref().is_some_and(|now| now.id == id) {
                return;
            }
            fused.status.song_count = count;
            fused.status.total = total;
        }
        self.shell().library_status_changed();
    }

    /// Makes the songs of a read the current ones, unless it was stopped. Pages are only told of
    /// songs that differ from the ones they have.
    fn keep_read(&self, id: u64, provider: Provider, songs: Vec<LibrarySong>) {
        let read = FusedSongs::new(provider, songs);
        let has_changed = {
            let mut fused = lock(&self.fused);
            if !fused.reading.as_ref().is_some_and(|now| now.id == id) {
                return;
            }
            let is_same = fused
                .songs
                .as_ref()
                .is_some_and(|now| now.provider == provider && now.songs == read.songs);
            if !is_same {
                fused.known = Some(Arc::clone(&read));
                fused.songs = Some(read);
            }
            !is_same
        };
        if has_changed {
            self.shell().library_changed();
        }
        self.settle();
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
            fused.reading.take_if(|now| now.id == id).is_some()
        };
        let Some(problem) = problem.filter(|_| is_current) else {
            return;
        };
        self.net.log(format!(
            "The {provider:?} library could not be read, so the saved one stays: {problem}"
        ));
        let song_count = self.fused_songs().map_or(0, |fused| fused.songs.len());
        lock(&self.fused).status = LibraryStatus {
            provider: Some(provider),
            song_count,
            read_failed: true,
            ..LibraryStatus::default()
        };
        self.shell().library_status_changed();
    }

    /// Shows what there is, once nothing is being read.
    fn settle(&self) {
        let status = self
            .fused_songs()
            .map_or_else(LibraryStatus::default, |f| LibraryStatus {
                provider: Some(f.provider),
                song_count: f.songs.len(),
                ..LibraryStatus::default()
            });
        lock(&self.fused).status = status;
        self.shell().library_status_changed();
    }
}
