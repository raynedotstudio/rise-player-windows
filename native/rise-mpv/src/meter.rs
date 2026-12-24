//! Measures how loud local songs are, for smart volume.

use std::collections::HashSet;
use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
use std::time::{Duration, Instant};

use rise_core::playback::loudness::{FileStamp, Loudness, LoudnessLog};

use crate::{Event, Mpv};

// Audiobooks and long mixes are left as they are: measuring one would keep a processor core busy
// for a while.
const MAX_SECONDS: f64 = 30.0 * 60.0;
const TIME_LIMIT: Duration = Duration::from_secs(60);

/// Decodes a song once, by a second engine that plays nothing and is closed again, which takes a
/// fraction of a second. The result is kept, so it never happens twice.
#[derive(Debug)]
pub struct LoudnessMeter {
    library: PathBuf,
    log_file: PathBuf,
    // Read when it is first needed.
    log: Mutex<Option<LoudnessLog>>,
    pending: Mutex<HashSet<String>>,
    one_at_a_time: Mutex<()>,
}

impl LoudnessMeter {
    /// `library` is libmpv; `log_file` keeps the measurements between runs.
    pub fn new(library: &Path, log_file: &Path) -> Self {
        Self {
            library: library.to_path_buf(),
            log_file: log_file.to_path_buf(),
            log: Mutex::new(None),
            pending: Mutex::new(HashSet::new()),
            one_at_a_time: Mutex::new(()),
        }
    }

    /// The gain for a song in decibels, or `None` when it has not been measured since it changed.
    pub fn known_gain(&self, path: &str) -> Option<f64> {
        self.with_log(|log| log.gain_of(path))
    }

    /// Measures a song in the background if it has not been. It is given up as soon as `is_wanted`
    /// says no, as when the listener skips on. `measured` is called on a background thread.
    pub fn measure(
        self: &Arc<Self>,
        path: &str,
        is_wanted: impl Fn() -> bool + Send + 'static,
        measured: impl FnOnce(f64) + Send + 'static,
    ) {
        if !lock(&self.pending).insert(path.to_owned()) {
            return;
        }
        let (meter, path) = (Arc::clone(self), path.to_owned());
        let started = std::thread::Builder::new()
            .name("Rise loudness".to_owned())
            .spawn(move || {
                let gain = {
                    let _turn = lock(&meter.one_at_a_time);
                    (is_wanted() && meter.known_gain(&path).is_none())
                        .then(|| meter.scan_and_keep(&path, &is_wanted))
                        .flatten()
                };
                lock(&meter.pending).remove(&path);
                if let Some(gain) = gain {
                    measured(gain);
                }
            });
        // Without a thread the song simply plays at its own level.
        drop(started);
    }

    fn scan_and_keep(&self, path: &str, is_wanted: &dyn Fn() -> bool) -> Option<f64> {
        let stamp = FileStamp::of(Path::new(path))?;
        let loudness = self.scan(path, is_wanted)?;
        self.with_log(|log| log.keep(path, stamp, loudness));
        Some(loudness.gain_db())
    }

    fn scan(&self, path: &str, is_wanted: &dyn Fn() -> bool) -> Option<Loudness> {
        // The sound goes nowhere as fast as it can be decoded. The file is kept open at its end,
        // because the measurement is read from the filter while it still exists.
        let nowhere = if cfg!(windows) { "NUL" } else { "/dev/null" };
        let options = [
            ("config", "no"),
            ("terminal", "no"),
            ("video", "no"),
            ("sid", "no"),
            ("ao", "pcm"),
            ("ao-pcm-file", nowhere),
            ("ao-pcm-waveheader", "no"),
            ("replaygain", "no"),
            ("keep-open", "yes"),
            ("demuxer-max-bytes", "4MiB"),
            ("af", "@loudness:lavfi=[ebur128=metadata=1:peak=sample]"),
        ];
        let optional = [("ytdl", "no"), ("osc", "no"), ("load-scripts", "no")];
        let mpv = Mpv::new(&self.library, &options, &optional).ok()?;
        mpv.command(&["loadfile", path]).ok()?;

        let started = Instant::now();
        while started.elapsed() < TIME_LIMIT && is_wanted() {
            if matches!(mpv.wait_event(0.05), Event::Ended(_) | Event::Broken(..)) {
                return None;
            }
            if mpv.number("duration").is_some_and(|s| s > MAX_SECONDS) {
                return None;
            }
            if mpv.is_set("eof-reached") {
                return Some(Loudness {
                    lufs: mpv.number("af-metadata/loudness/lavfi.r128.I")?,
                    peak: mpv.number("af-metadata/loudness/lavfi.r128.sample_peak")?,
                });
            }
        }
        None
    }

    fn with_log<T>(&self, read: impl FnOnce(&mut LoudnessLog) -> T) -> T {
        let mut log = lock(&self.log);
        read(log.get_or_insert_with(|| LoudnessLog::open(&self.log_file)))
    }
}

pub(crate) fn lock<T>(mutex: &Mutex<T>) -> MutexGuard<'_, T> {
    mutex.lock().unwrap_or_else(PoisonError::into_inner)
}
