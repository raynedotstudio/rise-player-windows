//! How loud a music file is, the gain that brings it level with the others, and the log that keeps
//! what was measured. The measuring itself needs an engine, and lives in `rise-mpv`.

use std::collections::HashMap;
use std::fs;
use std::io::Write as _;
use std::path::{Path, PathBuf};
use std::time::{SystemTime, UNIX_EPOCH};

/// The loudness every song is brought to; the level the large streaming services use.
pub const TARGET_LUFS: f64 = -14.0;
/// What a file's own `ReplayGain` tags are raised by. They aim at -18 LUFS.
pub const REPLAY_GAIN_PREAMP: f64 = TARGET_LUFS + 18.0;

// Below this there is only silence, which must not be turned up.
const SILENCE_LUFS: f64 = -50.0;
const LARGEST_BOOST: f64 = 9.0;
const LARGEST_CUT: f64 = -15.0;
const MAX_KEPT: usize = 5000;
// 100-nanosecond steps from the year 1 to 1970, as the log counts time.
const UNIX_EPOCH_TICKS: i64 = 621_355_968_000_000_000;

/// The size of a file and when it was last written, which tell whether it has changed since.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct FileStamp {
    pub size: u64,
    pub modified_ticks: i64,
}

impl FileStamp {
    /// `None` when there is no such file, or it cannot be read.
    pub fn of(path: &Path) -> Option<Self> {
        let data = fs::metadata(path).ok().filter(fs::Metadata::is_file)?;
        Some(Self {
            size: data.len(),
            modified_ticks: ticks(data.modified().ok()?),
        })
    }
}

fn ticks(time: SystemTime) -> i64 {
    let hundred_ns = |d: std::time::Duration| (d.as_nanos() / 100) as i64;
    match time.duration_since(UNIX_EPOCH) {
        Ok(after) => UNIX_EPOCH_TICKS + hundred_ns(after),
        Err(before) => UNIX_EPOCH_TICKS - hundred_ns(before.duration()),
    }
}

/// An integrated loudness in LUFS (EBU R 128) and a highest sample (1 is full scale).
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Loudness {
    pub lufs: f64,
    pub peak: f64,
}

impl Loudness {
    /// The gain in decibels that brings the song to the target. A boost never pushes its peak past
    /// full scale.
    pub fn gain_db(self) -> f64 {
        if !self.lufs.is_finite() || self.lufs < SILENCE_LUFS {
            return 0.0;
        }
        let gain = (TARGET_LUFS - self.lufs).clamp(LARGEST_CUT, LARGEST_BOOST);
        if gain <= 0.0 {
            return gain;
        }
        let headroom = if self.peak > 0.0 {
            (-20.0 * self.peak.log10()).max(0.0)
        } else {
            0.0
        };
        gain.min(headroom)
    }
}

/// The measurements kept between runs: one line for each, the newest last.
#[derive(Debug)]
pub struct LoudnessLog {
    file: PathBuf,
    known: HashMap<String, (FileStamp, Loudness)>,
}

impl LoudnessLog {
    /// Reads the log. One that is missing or damaged only means measuring again.
    pub fn open(file: &Path) -> Self {
        let text = fs::read(file).unwrap_or_default();
        let text = String::from_utf8_lossy(&text);
        let lines: Vec<&str> = text.lines().collect();
        let mut log = Self {
            file: file.to_path_buf(),
            known: HashMap::new(),
        };
        let mut kept = Vec::new();
        for line in &lines[lines.len().saturating_sub(MAX_KEPT)..] {
            if let Some((path, stamp, loudness)) = parse_line(line) {
                log.known.insert(key(path), (stamp, loudness));
                kept.push(*line);
            }
        }
        // It only grows while the app runs, so it is cut back here.
        if lines.len() > MAX_KEPT {
            let _ = fs::write(file, kept.join("\n") + "\n");
        }
        log
    }

    /// The gain for a song, or `None` when it has not been measured since it last changed.
    pub fn gain_of(&self, path: &str) -> Option<f64> {
        let (stamp, loudness) = self.known.get(&key(path))?;
        (FileStamp::of(Path::new(path))? == *stamp).then(|| loudness.gain_db())
    }

    pub fn keep(&mut self, path: &str, stamp: FileStamp, loudness: Loudness) {
        self.known.insert(key(path), (stamp, loudness));
        // One that cannot be written is measured again next time.
        let _ = fs::OpenOptions::new()
            .create(true)
            .append(true)
            .open(&self.file)
            .and_then(|mut file| writeln!(file, "{}", format_line(path, stamp, loudness)));
    }
}

fn key(path: &str) -> String {
    if cfg!(windows) {
        path.to_lowercase()
    } else {
        path.to_owned()
    }
}

// The path comes last, as it may hold almost any character.
fn format_line(path: &str, stamp: FileStamp, loudness: Loudness) -> String {
    format!(
        "{}\t{}\t{}\t{}\t{path}",
        stamp.size,
        stamp.modified_ticks,
        (loudness.lufs * 1e3).round() / 1e3,
        (loudness.peak * 1e4).round() / 1e4,
    )
}

fn parse_line(line: &str) -> Option<(&str, FileStamp, Loudness)> {
    let mut parts = line.split('\t');
    let mut next = || parts.next();
    let (size, modified, lufs, peak, path) = (next()?, next()?, next()?, next()?, next()?);
    if path.is_empty() || parts.next().is_some() {
        return None;
    }
    let stamp = FileStamp {
        size: size.parse().ok()?,
        modified_ticks: modified.parse().ok()?,
    };
    let loudness = Loudness {
        lufs: lufs.parse().ok()?,
        peak: peak.parse().ok()?,
    };
    Some((path, stamp, loudness))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn songs_are_brought_to_the_target_without_clipping() {
        for (lufs, peak, expected) in [
            (-8.0, 1.0, -6.0),
            (-14.0, 0.9, 0.0),
            (-20.0, 0.1, 6.0),
            // Quiet, but its peak only leaves 3 dB.
            (-20.0, 0.7079, 3.0),
            (-20.0, 1.2, 0.0),
            (-40.0, 0.01, 9.0),
            // Silence.
            (-70.0, 0.001, 0.0),
            (f64::NEG_INFINITY, 0.0, 0.0),
        ] {
            let gain = Loudness { lufs, peak }.gain_db();
            assert!((gain - expected).abs() < 0.01, "{lufs} {peak}: {gain}");
        }
    }

    #[test]
    fn a_line_reads_back_and_a_damaged_one_does_not() {
        let stamp = FileStamp {
            size: 123,
            modified_ticks: 456,
        };
        let loudness = Loudness {
            lufs: -9.25,
            peak: 0.9876,
        };
        let line = format_line(r"C:\Música\a, b.flac", stamp, loudness);
        assert_eq!(line, "123\t456\t-9.25\t0.9876\tC:\\Música\\a, b.flac");
        assert_eq!(
            parse_line(&line),
            Some((r"C:\Música\a, b.flac", stamp, loudness))
        );
        for damaged in [
            "",
            "1\t2\t-9",
            "1\t2\tx\t1\tC:\\a.flac",
            "1\t2\t-9\t1\t",
            "1\t2\t3\t4\t5\t6",
        ] {
            assert_eq!(parse_line(damaged), None, "{damaged:?}");
        }
    }

    #[test]
    fn a_changed_file_is_unknown_again() {
        let folder = std::env::temp_dir().join(format!("rise-loudness-{}", std::process::id()));
        fs::create_dir_all(&folder).expect("folder");
        let (song, log) = (folder.join("song.flac"), folder.join("loudness.txt"));
        fs::write(&song, b"one").expect("song");
        let path = song.to_str().expect("UTF-8");
        let stamp = FileStamp::of(&song).expect("stamp");
        let quiet = Loudness {
            lufs: -20.0,
            peak: 0.1,
        };
        LoudnessLog::open(&log).keep(path, stamp, quiet);

        let gain = LoudnessLog::open(&log).gain_of(path).expect("kept");
        assert!((gain - 6.0).abs() < 0.01);
        fs::write(&song, b"longer").expect("song");
        assert_eq!(LoudnessLog::open(&log).gain_of(path), None);
        let _ = fs::remove_dir_all(folder);
    }

    #[test]
    fn time_counts_as_dotnet_counts_it() {
        let day = std::time::Duration::from_secs(86_400);
        assert_eq!(ticks(UNIX_EPOCH + day), 621_356_832_000_000_000);
    }
}
