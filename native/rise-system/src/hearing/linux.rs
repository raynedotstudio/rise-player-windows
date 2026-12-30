//! `PipeWire` and `PulseAudio` both let one listen to a single app, with the tools that come with them.

use std::io::Read;
use std::process::{Child, Command, Stdio};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex, PoisonError};
use std::time::Duration;

use serde_json::Value;

use super::{Memory, SAMPLE_RATE};
use crate::unix::run;

/// Between two looks for the app's sound while it makes none.
const PAUSE: Duration = Duration::from_millis(500);
const FRAME: usize = 4;

#[derive(Debug, Default)]
struct Shared {
    is_over: AtomicBool,
    recorder: Mutex<Option<Child>>,
}

impl Shared {
    fn stop_recorder(&self) {
        let mut recorder = self.recorder.lock().unwrap_or_else(PoisonError::into_inner);
        if let Some(mut child) = recorder.take() {
            let _ = child.kill();
            let _ = child.wait();
        }
    }
}

#[derive(Debug)]
pub(super) struct Listening(Arc<Shared>);

impl Listening {
    pub fn start(process: u32, memory: Memory) -> Option<Self> {
        // Without a sound server there is nothing to ask.
        run("pactl", &["info"])?;
        let shared = Arc::new(Shared::default());
        let listener = Arc::clone(&shared);
        let listen = move || {
            while !listener.is_over.load(Ordering::Relaxed) {
                // A stream ends with its song, and the next one has another number.
                let heard =
                    stream_of(process).and_then(|stream| record(stream, &listener, &memory));
                if heard.is_none() {
                    std::thread::sleep(PAUSE);
                }
            }
        };
        let thread = std::thread::Builder::new()
            .name("Rise hearing".into())
            .spawn(listen);
        thread.is_ok().then_some(Self(shared))
    }
}

impl Drop for Listening {
    fn drop(&mut self) {
        self.0.is_over.store(true, Ordering::Relaxed);
        self.0.stop_recorder();
    }
}

/// Remembers what a stream plays until it ends.
fn record(stream: u64, shared: &Shared, memory: &Memory) -> Option<()> {
    let mut recorder = Command::new("parec")
        .args([
            "--raw",
            "--format=s16le",
            "--channels=2",
            "--latency-msec=20",
        ])
        .arg(format!("--rate={SAMPLE_RATE}"))
        .arg(format!("--monitor-stream={stream}"))
        .stdin(Stdio::null())
        .stdout(Stdio::piped())
        .stderr(Stdio::null())
        .spawn()
        .ok()?;
    let mut sound = recorder.stdout.take()?;
    *shared
        .recorder
        .lock()
        .unwrap_or_else(PoisonError::into_inner) = Some(recorder);
    let mut bytes = [0_u8; 4096];
    let mut kept = 0;
    // What stops this also ends the recorder, and with it the sound.
    while !shared.is_over.load(Ordering::Relaxed) {
        let read = sound.read(&mut bytes[kept..]).unwrap_or(0);
        if read == 0 {
            break;
        }
        let count = kept + read;
        let whole = count - count % FRAME;
        let samples = bytes[..whole].chunks_exact(2);
        let samples = samples.map(|sample| i16::from_le_bytes([sample[0], sample[1]]));
        memory
            .lock()
            .unwrap_or_else(PoisonError::into_inner)
            .add(samples);
        // A read can end in the middle of a sample.
        bytes.copy_within(whole..count, 0);
        kept = count - whole;
    }
    shared.stop_recorder();
    Some(())
}

/// The newest stream of a process, or of one that it started.
fn stream_of(process: u32) -> Option<u64> {
    let streams = run("pactl", &["--format=json", "list", "sink-inputs"])?;
    newest_stream(&streams, |id| is_of(id, process))
}

fn newest_stream(list: &[u8], is_ours: impl Fn(u32) -> bool) -> Option<u64> {
    let streams: Vec<Value> = serde_json::from_slice(list).ok()?;
    let ours = streams.iter().filter(|stream| {
        let id = stream["properties"]["application.process.id"].as_str();
        id.and_then(|id| id.parse().ok()).is_some_and(&is_ours)
    });
    ours.filter_map(|stream| stream["index"].as_u64()).max()
}

fn is_of(mut id: u32, process: u32) -> bool {
    const GENERATIONS: u32 = 8;
    for _ in 0..GENERATIONS {
        if id == process {
            return true;
        }
        let Some(parent) = parent_of(id) else {
            return false;
        };
        id = parent;
    }
    false
}

fn parent_of(process: u32) -> Option<u32> {
    let about = std::fs::read_to_string(format!("/proc/{process}/status")).ok()?;
    let parent = about.lines().find_map(|line| line.strip_prefix("PPid:"))?;
    parent.trim().parse().ok().filter(|parent| *parent > 1)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_newest_stream_of_the_app_is_listened_to() {
        let list = br#"[
            { "index": 7, "properties": { "application.process.id": "20" } },
            { "index": 9, "properties": { "application.process.id": "21" } },
            { "index": 12, "properties": { "application.process.id": "99" } },
            { "index": 15, "properties": {} }
        ]"#;
        assert_eq!(newest_stream(list, |id| id < 30), Some(9));
        assert_eq!(newest_stream(b"[]", |_| true), None);
        assert_eq!(newest_stream(b"no list", |_| true), None);
    }

    #[test]
    #[ignore = "needs a sound server, and this process to play something"]
    fn what_this_process_plays_is_heard() {
        use crate::hearing::{Hearing, REMEMBERED};
        let hearing = Hearing::of_process(std::process::id()).expect("a sound server");
        let mut samples = [[0.0; REMEMBERED]; 2];
        for _ in 0..50 {
            std::thread::sleep(PAUSE / 10);
            if hearing.newest(&mut samples) > REMEMBERED as u64 {
                break;
            }
        }
        assert!(samples.iter().flatten().any(|sample| *sample != 0.0));
        // Letting go of it also ends the tool that records.
        drop(hearing);
    }

    #[test]
    fn a_process_belongs_to_the_one_that_started_it() {
        let mut child = Command::new("sleep").arg("5").spawn().expect("started");
        let this = std::process::id();
        assert!(is_of(this, this));
        assert!(is_of(child.id(), this));
        assert!(!is_of(this, child.id()));
        let _ = child.kill();
        let _ = child.wait();
    }
}
