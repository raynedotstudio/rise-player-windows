//! The computer's speakers. What librespot decodes waits here for a moment, so that pausing, seeking
//! and the volume are heard at once rather than after what was decoded already.

use std::collections::VecDeque;
use std::sync::atomic::{AtomicU32, Ordering};
use std::sync::mpsc::{self, RecvTimeoutError};
use std::sync::{Arc, Condvar, Mutex, MutexGuard, PoisonError};
use std::thread;
use std::time::{Duration, Instant};

use cpal::traits::{DeviceTrait, HostTrait, StreamTrait};
use cpal::{BufferSize, ErrorKind, StreamConfig};
use librespot_playback::audio_backend::{Sink, SinkError, SinkResult};
use librespot_playback::convert::Converter;
use librespot_playback::decoder::AudioPacket;

const RATE: u32 = 44_100;
const CHANNELS: usize = 2;
/// A quarter of a second: enough for a busy computer.
const MOST_SAMPLES: usize = RATE as usize * CHANNELS / 4;
/// The speakers are let go when nothing has played for this long.
const IDLE: Duration = Duration::from_secs(3);
const RETRY: Duration = Duration::from_millis(500);
/// Without speakers for this long the song is paused.
const PATIENCE: Duration = Duration::from_secs(8);
/// The volume moves this much per sample at most, as a jump can be heard as a click.
const VOLUME_STEP: f32 = 0.002;

#[derive(Default)]
struct Waiting {
    samples: VecDeque<f32>,
    is_paused: bool,
    played_at: Option<Instant>,
}

#[derive(Default)]
struct Shared {
    waiting: Mutex<Waiting>,
    /// There is room again.
    room: Condvar,
    /// The bits of an `f32`.
    volume: AtomicU32,
}

enum Order {
    Open,
    Broken,
}

/// Ends once every copy is gone.
#[derive(Clone)]
pub struct Output {
    shared: Arc<Shared>,
    orders: mpsc::Sender<Order>,
}

fn lock(shared: &Shared) -> MutexGuard<'_, Waiting> {
    shared
        .waiting
        .lock()
        .unwrap_or_else(PoisonError::into_inner)
}

impl Output {
    pub fn new(volume: f32) -> Self {
        let shared = Arc::new(Shared::default());
        shared.volume.store(volume.to_bits(), Ordering::Relaxed);
        let (orders, inbox) = mpsc::channel();
        let output = Self {
            shared: Arc::clone(&shared),
            orders,
        };
        thread::spawn(move || run(&shared, &inbox));
        output
    }

    pub fn set_volume(&self, volume: f32) {
        self.shared
            .volume
            .store(volume.to_bits(), Ordering::Relaxed);
    }

    pub fn pause(&self, is_paused: bool) {
        lock(&self.shared).is_paused = is_paused;
        self.shared.room.notify_all();
    }

    /// Drops what has not been heard yet.
    pub fn clear(&self) {
        lock(&self.shared).samples.clear();
        self.shared.room.notify_all();
    }
}

impl Sink for Output {
    fn start(&mut self) -> SinkResult<()> {
        // The thread is gone only when it broke down, which `write` notices.
        let _ = self.orders.send(Order::Open);
        Ok(())
    }

    fn write(&mut self, packet: AudioPacket, _: &mut Converter) -> SinkResult<()> {
        let samples = packet
            .samples()
            .map_err(|error| SinkError::OnWrite(error.to_string()))?;
        let began = Instant::now();
        let mut waiting = lock(&self.shared);
        while waiting.samples.len() >= MOST_SAMPLES {
            if waiting.is_paused {
                // The order to pause is on its way to librespot too, so this is not for long.
                break;
            }
            if began.elapsed() > PATIENCE {
                waiting.samples.clear();
                return Err(SinkError::NotConnected("nothing plays the sound".into()));
            }
            waiting = self
                .shared
                .room
                .wait_timeout(waiting, Duration::from_millis(100))
                .unwrap_or_else(PoisonError::into_inner)
                .0;
        }
        let was_empty = waiting.samples.is_empty();
        #[allow(clippy::cast_possible_truncation)] // What the speakers take.
        waiting.samples.extend(samples.iter().map(|s| *s as f32));
        drop(waiting);
        if was_empty {
            // The speakers may have been let go meanwhile.
            let _ = self.orders.send(Order::Open);
        }
        Ok(())
    }
}

/// Copies what waits to the speakers, with silence where there is nothing.
fn fill(shared: &Shared, volume: &mut f32, out: &mut [f32]) {
    let aim = f32::from_bits(shared.volume.load(Ordering::Relaxed));
    let count = {
        let mut waiting = lock(shared);
        if waiting.is_paused {
            0
        } else {
            let count = waiting.samples.len().min(out.len());
            for (to, from) in out.iter_mut().zip(waiting.samples.drain(..count)) {
                *to = from;
            }
            if count > 0 {
                waiting.played_at = Some(Instant::now());
            }
            count
        }
    };
    shared.room.notify_all();
    for frame in out[..count].chunks_mut(CHANNELS) {
        *volume += (aim - *volume).clamp(-VOLUME_STEP, VOLUME_STEP);
        for sample in frame {
            *sample *= *volume;
        }
    }
    out[count..].fill(0.0);
}

fn open(shared: &Arc<Shared>, orders: &mpsc::Sender<Order>) -> Result<cpal::Stream, cpal::Error> {
    let device = cpal::default_host()
        .default_output_device()
        .ok_or_else(|| cpal::Error::from(ErrorKind::DeviceNotAvailable))?;
    #[allow(clippy::cast_possible_truncation)] // It is 2.
    let config = StreamConfig {
        channels: CHANNELS as u16,
        sample_rate: RATE,
        buffer_size: BufferSize::Default,
    };
    let (shared, orders) = (Arc::clone(shared), orders.clone());
    let mut volume = f32::from_bits(shared.volume.load(Ordering::Relaxed));
    let stream = device.build_output_stream(
        config,
        move |out: &mut [f32], _| fill(&shared, &mut volume, out),
        move |error| {
            // The others do not end the stream. Another default device is followed by itself.
            if matches!(
                error.kind(),
                ErrorKind::DeviceNotAvailable | ErrorKind::StreamInvalidated
            ) {
                let _ = orders.send(Order::Broken);
            }
        },
        None,
    )?;
    stream.play()?;
    Ok(stream)
}

fn run(shared: &Arc<Shared>, inbox: &mpsc::Receiver<Order>) {
    // The stream tells of its end here. It holds no `Output`, so that this ends with the last one.
    let (broken, breaks) = mpsc::channel();
    let mut stream = None;
    let mut is_wanted = false;
    loop {
        let wait = if is_wanted {
            RETRY
        } else {
            Duration::from_secs(3600)
        };
        match inbox.recv_timeout(wait) {
            Ok(_) => is_wanted = true,
            Err(RecvTimeoutError::Timeout) => {}
            Err(RecvTimeoutError::Disconnected) => return,
        }
        if breaks.try_iter().count() > 0 {
            stream = None;
        }
        let is_idle = {
            let waiting = lock(shared);
            (waiting.is_paused || waiting.samples.is_empty())
                && waiting.played_at.is_some_and(|at| at.elapsed() > IDLE)
        };
        if is_wanted && stream.is_none() {
            stream = open(shared, &broken).ok();
            if stream.is_some() {
                lock(shared).played_at = Some(Instant::now());
            }
        } else if is_idle && stream.is_some() {
            stream = None;
            is_wanted = false;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn shared(samples: &[f32], volume: f32) -> Shared {
        let shared = Shared::default();
        shared.volume.store(volume.to_bits(), Ordering::Relaxed);
        lock(&shared).samples.extend(samples);
        shared
    }

    #[test]
    fn what_is_missing_is_silence() {
        let shared = shared(&[1.0, 1.0], 0.5);
        let mut out = [9.0; 4];
        fill(&shared, &mut 0.5, &mut out);
        assert_eq!(out, [0.5, 0.5, 0.0, 0.0]);
    }

    #[test]
    fn pausing_keeps_what_was_not_heard() {
        let shared = shared(&[1.0, 1.0], 1.0);
        lock(&shared).is_paused = true;
        let mut out = [9.0; 2];
        fill(&shared, &mut 1.0, &mut out);
        assert_eq!(out, [0.0, 0.0]);
        lock(&shared).is_paused = false;
        fill(&shared, &mut 1.0, &mut out);
        assert_eq!(out, [1.0, 1.0]);
    }

    #[test]
    fn the_volume_glides() {
        let shared = shared(&[1.0; 8], 1.0);
        let mut volume = 0.0;
        let mut out = [0.0; 8];
        fill(&shared, &mut volume, &mut out);
        assert!(out.windows(2).all(|pair| pair[1] >= pair[0]));
        assert!(out[7] > 0.0 && out[7] < 0.01);
    }
}
