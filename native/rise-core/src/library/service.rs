//! The library as an app keeps it: the index, and the folders it is made from, which are read
//! again when something in them changes.

use std::collections::HashSet;
use std::fmt;
use std::path::Path;
use std::sync::mpsc::{channel, Receiver, RecvTimeoutError};
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
use std::time::Duration;

use notify::event::{EventKind, ModifyKind};
use notify::{RecommendedWatcher, RecursiveMode, Watcher};

use super::{IndexedItem, ItemPage, LibraryIndex, ScanSummary};
use crate::error::{CoreError, CoreResult};
use crate::text::case_key;

/// Copying an album makes many changes, so the folders are read once they have been still this long.
const SETTLED: Duration = Duration::from_secs(2);

/// What the library is doing. Whichever way a scan was started, it tells of `Started`, `Scanned`
/// if it worked, and `Finished`.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum LibraryEvent {
    Started,
    /// The index is up to date, and this says whether it is any different.
    Scanned {
        changed: bool,
    },
    Finished,
    /// A scan that a change in the folders set off did not work. The index is as it was.
    Failed(String),
}

type Listener = Box<dyn Fn(LibraryEvent) + Send>;

/// The index has two connections, so that a page never waits for a scan.
struct Inner {
    reader: Mutex<LibraryIndex>,
    writer: Mutex<LibraryIndex>,
    listener: Mutex<Option<Listener>>,
}

pub struct Library {
    inner: Arc<Inner>,
    /// Dropping it stops the watching, and forgets changes that were not acted on yet.
    watching: Mutex<Option<RecommendedWatcher>>,
}

impl fmt::Debug for Library {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.debug_struct("Library").finish_non_exhaustive()
    }
}

fn lock<T>(mutex: &Mutex<T>) -> MutexGuard<'_, T> {
    mutex.lock().unwrap_or_else(PoisonError::into_inner)
}

impl Library {
    pub fn open(path: &Path) -> CoreResult<Self> {
        // The writer opens first: it is the one that may make the file, or bring it up to date.
        let writer = LibraryIndex::open(path)?;
        let reader = LibraryIndex::open(path)?;
        Ok(Self {
            inner: Arc::new(Inner {
                reader: Mutex::new(reader),
                writer: Mutex::new(writer),
                listener: Mutex::new(None),
            }),
            watching: Mutex::new(None),
        })
    }

    /// Tells `listener` of every scan, on the thread that scans. It must not call this again.
    /// `None` stops that, and once this returns no call is still going on.
    pub fn listen(&self, listener: Option<Listener>) {
        *lock(&self.inner.listener) = listener;
    }

    /// Every item. This and the other reads can be used during a scan.
    pub fn all_items(&self) -> CoreResult<Vec<IndexedItem>> {
        Ok(self.query(0, 0, None)?.items)
    }

    pub fn query(&self, offset: usize, limit: usize, search: Option<&str>) -> CoreResult<ItemPage> {
        lock(&self.inner.reader).query(offset, limit, search)
    }

    pub fn last_indexed_ms(&self) -> CoreResult<Option<i64>> {
        lock(&self.inner.reader).last_indexed_ms()
    }

    /// Brings the index in line with the folders. A scan waits for another to end.
    pub fn scan(&self, folders: &[String], extensions: &[String]) -> CoreResult<ScanSummary> {
        self.inner.scan(folders, extensions)
    }

    /// Reads files again that the app has just edited, so that its pages need not wait for the folders
    /// to be scanned. Only tells of `Scanned`, and only when something is different.
    pub fn refresh(&self, paths: &[String]) -> CoreResult<ScanSummary> {
        let mut index = lock(&self.inner.writer);
        let summary = index.refresh(paths)?;
        if summary.changed() {
            self.inner.tell(LibraryEvent::Scanned { changed: true });
        }
        Ok(summary)
    }

    /// Scans the folders again whenever something in them changes, instead of the folders watched
    /// before. One that is not there is passed over.
    pub fn watch(&self, folders: &[String], extensions: Vec<String>) -> CoreResult<()> {
        self.stop_watching();
        let (changed, changes) = channel();
        let mut watcher = notify::recommended_watcher(move |event: notify::Result<_>| {
            // After an error, changes may have been missed.
            if event.map_or(true, |event| is_change(&event)) {
                let _ = changed.send(());
            }
        })
        .map_err(|e| not_watched(&e))?;

        let mut seen = std::collections::HashSet::new();
        let mut problem = None;
        for folder in folders {
            if !seen.insert(case_key(folder)) || !Path::new(folder).is_dir() {
                continue;
            }
            // The others are still worth watching when one cannot be.
            if let Err(error) = watcher.watch(Path::new(folder), RecursiveMode::Recursive) {
                problem.get_or_insert(not_watched(&error));
            }
        }
        let folders = folders.to_vec();
        let inner = Arc::clone(&self.inner);
        std::thread::Builder::new()
            .name("library".into())
            .spawn(move || inner.follow(&changes, &folders, &extensions))
            .map_err(|e| CoreError::io("library", e))?;
        *lock(&self.watching) = Some(watcher);
        problem.map_or(Ok(()), Err)
    }

    pub fn stop_watching(&self) {
        drop(lock(&self.watching).take());
    }
}

impl Drop for Library {
    fn drop(&mut self) {
        self.stop_watching();
        self.listen(None);
    }
}

impl Inner {
    fn tell(&self, event: LibraryEvent) {
        if let Some(listener) = &*lock(&self.listener) {
            listener(event);
        }
    }

    fn scan(&self, folders: &[String], extensions: &[String]) -> CoreResult<ScanSummary> {
        let mut index = lock(&self.writer);
        self.tell(LibraryEvent::Started);
        let scanned = index.scan(folders, extensions);
        if let Ok(summary) = &scanned {
            let changed = summary.changed();
            self.tell(LibraryEvent::Scanned { changed });
        }
        self.tell(LibraryEvent::Finished);
        scanned
    }

    /// Runs until the watcher, which holds the other end of `changes`, is gone.
    fn follow(&self, changes: &Receiver<()>, folders: &[String], extensions: &[String]) {
        while changes.recv().is_ok() {
            loop {
                match changes.recv_timeout(SETTLED) {
                    Ok(()) => {}
                    Err(RecvTimeoutError::Timeout) => break,
                    Err(RecvTimeoutError::Disconnected) => return,
                }
            }
            if let Err(error) = self.scan(folders, extensions) {
                self.tell(LibraryEvent::Failed(error.to_string()));
            }
        }
    }
}

/// Reading a file is no change to it. Were it one, each scan would set off another. A folder is said
/// to change along with what is in it, and Windows can say so after the scan.
fn is_change(event: &notify::Event) -> bool {
    if event.need_rescan() {
        return true;
    }
    match event.kind {
        EventKind::Access(_) | EventKind::Modify(ModifyKind::Metadata(_)) => false,
        EventKind::Modify(ModifyKind::Any | ModifyKind::Data(_)) => {
            !event.paths.iter().all(|path| path.is_dir())
        }
        _ => true,
    }
}

fn not_watched(error: &notify::Error) -> CoreError {
    let folder = error.paths.first().cloned().unwrap_or_default();
    CoreError::io(folder, std::io::Error::other(error.to_string()))
}

/// The folders of `picked` that can join a library with the folders `known`: those that exist and
/// are not in it yet, however they are written.
pub fn new_folders(known: &[String], picked: Vec<String>) -> Vec<String> {
    let mut seen: HashSet<String> = known.iter().map(|folder| case_key(folder)).collect();
    let picked = picked.into_iter();
    picked
        .filter(|folder| Path::new(folder).is_dir() && seen.insert(case_key(folder)))
        .collect()
}

#[cfg(test)]
mod tests {
    #[test]
    fn a_folder_joins_the_library_once() {
        let here = std::env::temp_dir().to_string_lossy().into_owned();
        let picked = vec![
            here.clone(),
            String::new(),
            here.to_uppercase(),
            "Z:/no".into(),
        ];
        assert_eq!(super::new_folders(&[], picked.clone()), [here.clone()]);
        assert!(super::new_folders(&[here.to_lowercase()], picked).is_empty());
    }

    use super::*;
    use std::path::PathBuf;
    use std::sync::mpsc::Sender;

    struct Place {
        root: PathBuf,
        music: PathBuf,
    }

    impl Place {
        fn new(name: &str) -> Self {
            let root = std::env::temp_dir().join(format!("rise-lib-{name}-{}", std::process::id()));
            let _ = std::fs::remove_dir_all(&root);
            let music = root.join("music");
            std::fs::create_dir_all(music.join("album")).expect("folder");
            Self { root, music }
        }

        fn library(&self, events: Sender<LibraryEvent>) -> Library {
            let library = Library::open(&self.root.join("index.db")).expect("open");
            library.listen(Some(Box::new(move |event| {
                let _ = events.send(event);
            })));
            library
        }

        fn folders(&self) -> Vec<String> {
            vec![self.music.to_string_lossy().into_owned()]
        }

        fn add_song(&self, name: &str) {
            // Repeated silent MPEG-1 Layer III frames.
            let mut frame = vec![0; 417];
            frame[..3].copy_from_slice(&[0xFF, 0xFB, 0x90]);
            std::fs::write(self.music.join(name), frame.repeat(20)).expect("song");
        }
    }

    impl Drop for Place {
        fn drop(&mut self) {
            let _ = std::fs::remove_dir_all(&self.root);
        }
    }

    const PATIENCE: Duration = Duration::from_secs(15);

    fn next(events: &Receiver<LibraryEvent>) -> LibraryEvent {
        events.recv_timeout(PATIENCE).expect("an event")
    }

    #[test]
    fn a_scan_tells_how_it_goes() {
        let place = Place::new("scan");
        place.add_song("a.mp3");
        let (sender, events) = channel();
        let library = place.library(sender);
        for changed in [true, false] {
            library
                .scan(&place.folders(), &[".mp3".into()])
                .expect("scan");
            assert_eq!(next(&events), LibraryEvent::Started);
            assert_eq!(next(&events), LibraryEvent::Scanned { changed });
            assert_eq!(next(&events), LibraryEvent::Finished);
        }
        library.listen(None);
        library
            .scan(&place.folders(), &[".mp3".into()])
            .expect("scan");
        assert!(events.try_recv().is_err());
    }

    #[test]
    fn an_edited_file_is_read_again_at_once() {
        let place = Place::new("refresh");
        place.add_song("a.mp3");
        let (sender, events) = channel();
        let library = place.library(sender);
        let path = place.music.join("a.mp3").to_string_lossy().into_owned();
        // Not in the index yet, which only a scan adds to.
        library
            .refresh(std::slice::from_ref(&path))
            .expect("refresh");
        assert!(events.try_recv().is_err());
        library
            .scan(&place.folders(), &[".mp3".into()])
            .expect("scan");
        while events.try_recv().is_ok() {}

        let mut song = b"ID3\x03\0\0\0\0\0\x10TIT2\0\0\0\x06\0\0\0After".to_vec();
        song.extend(std::fs::read(&path).expect("song"));
        std::fs::write(&path, song).expect("edit");
        let summary = library.refresh(&[path.clone(), "missing.mp3".into()]);
        assert_eq!(summary.expect("refresh").updated, 1);
        assert_eq!(next(&events), LibraryEvent::Scanned { changed: true });
        assert!(events.try_recv().is_err());
        let items = library.all_items().expect("items");
        assert_eq!(items[0].title.as_deref(), Some("After"));
        // The scan the edit sets off finds nothing left to do.
        let scanned = library.scan(&place.folders(), &[".mp3".into()]);
        assert!(!scanned.expect("scan").changed());
    }

    #[test]
    fn changes_in_the_folders_are_noticed_once_and_then_it_is_quiet() {
        let place = Place::new("watch");
        let (sender, events) = channel();
        let library = place.library(sender);
        let mut folders = place.folders();
        folders.push(place.root.join("missing").to_string_lossy().into_owned());
        library.watch(&folders, vec![".mp3".into()]).expect("watch");

        for name in ["a.mp3", "b.mp3", "album/c.mp3"] {
            place.add_song(name);
        }
        assert_eq!(next(&events), LibraryEvent::Started);
        assert_eq!(next(&events), LibraryEvent::Scanned { changed: true });
        assert_eq!(next(&events), LibraryEvent::Finished);
        assert_eq!(library.all_items().expect("items").len(), 3);
        // The scan read the files, which must not look like another change.
        let quiet = events.recv_timeout(SETTLED + Duration::from_millis(1500));
        assert!(quiet.is_err(), "{quiet:?}");

        library.stop_watching();
        place.add_song("d.mp3");
        let quiet = events.recv_timeout(SETTLED + Duration::from_millis(1500));
        assert!(quiet.is_err(), "{quiet:?}");
    }
}
