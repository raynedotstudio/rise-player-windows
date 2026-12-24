//! MIDI files as sound. They hold notes and no sound, so a synthesiser plays them here, with the
//! instruments of a sound font. What comes out is a WAV file, which any engine can play.

use std::sync::Arc;

use midly::{MetaMessage, MidiMessage, PitchBend, Smf, Timing, TrackEventKind};
pub use rustysynth::SoundFont;
use rustysynth::{Synthesizer, SynthesizerSettings};

use super::wav::{self, Format};
use crate::{CoreError, CoreResult};

const SAMPLE_RATE: u32 = 44_100;
const FORMAT: Format = Format::Float;
const FRAME_BYTES: usize = 8;
/// How long the last notes may ring on.
const RING_SECONDS: u64 = 3;
/// A damaged file can claim to last for years.
const LONGEST_SECONDS: u64 = 3 * 60 * 60;
/// How much is played at once.
const CHUNK_FRAMES: usize = 2048;
/// The channel for drums, which are over at once and not held.
const DRUMS: u8 = 9;
/// Leaves room for many loud notes at once.
const VOLUME: f32 = 0.5;

const NOTE_OFF: u8 = 0x80;
const NOTE_ON: u8 = 0x90;
const CONTROL: u8 = 0xB0;
const PROGRAM: u8 = 0xC0;
const BEND: u8 = 0xE0;

/// Reads a sound font (SF2).
pub fn read_sound_font(mut bytes: &[u8]) -> CoreResult<Arc<SoundFont>> {
    SoundFont::new(&mut bytes)
        .map(Arc::new)
        .map_err(|error| CoreError::parse("the sound font", &error))
}

/// Something that happens on one of the 16 channels.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
struct Event {
    /// When, in samples from the start.
    frame: u64,
    channel: u8,
    command: u8,
    data: (u8, u8),
}

/// What a MIDI file plays.
#[derive(Debug, PartialEq, Eq)]
struct Song {
    events: Vec<Event>,
    frames: u64,
}

impl Song {
    fn read(bytes: &[u8]) -> CoreResult<Self> {
        let file = Smf::parse(bytes).map_err(|error| CoreError::parse("the MIDI file", &error))?;
        // Every track counts its ticks from the start, and the tempo may be in any of them.
        let mut happenings = Vec::new();
        for track in &file.tracks {
            let mut tick = 0_u64;
            for event in track {
                tick += u64::from(event.delta.as_int());
                happenings.push((tick, event.kind));
            }
        }
        happenings.sort_by_key(|(tick, _)| *tick);

        let mut seconds_per_tick = seconds_per_tick(file.header.timing, 500_000);
        let (mut seconds, mut last_tick) = (0.0, 0);
        let mut events = Vec::new();
        for (tick, kind) in happenings {
            seconds += (tick - last_tick) as f64 * seconds_per_tick;
            last_tick = tick;
            if seconds > LONGEST_SECONDS as f64 {
                break;
            }
            match kind {
                TrackEventKind::Meta(MetaMessage::Tempo(tempo)) => {
                    seconds_per_tick = self::seconds_per_tick(file.header.timing, tempo.as_int());
                }
                TrackEventKind::Midi { channel, message } => {
                    let Some((command, data)) = command_of(message) else {
                        continue;
                    };
                    events.push(Event {
                        frame: (seconds * f64::from(SAMPLE_RATE)) as u64,
                        channel: channel.as_int(),
                        command,
                        data,
                    });
                }
                _ => {}
            }
        }
        let last = events.last().map(|event| event.frame);
        let last = last.ok_or_else(|| CoreError::parse("the MIDI file", &"it has no notes"))?;
        Ok(Self {
            events,
            frames: last + RING_SECONDS * u64::from(SAMPLE_RATE),
        })
    }

    /// The first event that is not over at a time.
    fn event_at(&self, frame: u64) -> usize {
        self.events.partition_point(|event| event.frame < frame)
    }
}

/// `tempo` is in microseconds for each beat. Files timed by film frames do not follow it.
fn seconds_per_tick(timing: Timing, tempo: u32) -> f64 {
    match timing {
        Timing::Metrical(ticks) => f64::from(tempo) / 1e6 / f64::from(ticks.as_int().max(1)),
        Timing::Timecode(fps, ticks) => 1.0 / f64::from(fps.as_f32()) / f64::from(ticks.max(1)),
    }
}

/// The parts the synthesiser takes; `None` for what it has no use for.
fn command_of(message: MidiMessage) -> Option<(u8, (u8, u8))> {
    Some(match message {
        MidiMessage::NoteOff { key, vel } => (NOTE_OFF, (key.as_int(), vel.as_int())),
        MidiMessage::NoteOn { key, vel } => (NOTE_ON, (key.as_int(), vel.as_int())),
        MidiMessage::Controller { controller, value } => {
            (CONTROL, (controller.as_int(), value.as_int()))
        }
        MidiMessage::ProgramChange { program } => (PROGRAM, (program.as_int(), 0)),
        MidiMessage::PitchBend {
            bend: PitchBend(bend),
        } => {
            let bend = bend.as_int();
            (BEND, ((bend & 0x7F) as u8, (bend >> 7) as u8))
        }
        MidiMessage::Aftertouch { .. } | MidiMessage::ChannelAftertouch { .. } => return None,
    })
}

/// A MIDI file as a WAV file that can be read from anywhere.
pub struct MidiStream {
    song: Song,
    synthesiser: Synthesizer,
    header: [u8; wav::HEADER_BYTES],
    position: u64,
    /// The next event to play, and the time the synthesiser is at.
    next_event: usize,
    frame: u64,
    /// What was played last, and the time it starts at.
    chunk: Vec<u8>,
    chunk_start: u64,
    left: Vec<f32>,
    right: Vec<f32>,
}

impl std::fmt::Debug for MidiStream {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("MidiStream")
            .field("frames", &self.song.frames)
            .field("position", &self.position)
            .finish_non_exhaustive()
    }
}

impl MidiStream {
    pub fn new(file: &[u8], instruments: &Arc<SoundFont>) -> CoreResult<Self> {
        let song = Song::read(file)?;
        let settings = SynthesizerSettings::new(SAMPLE_RATE as i32);
        let mut synthesiser = Synthesizer::new(instruments, &settings)
            .map_err(|error| CoreError::parse("the sound font", &error))?;
        synthesiser.set_master_volume(VOLUME);
        // Three hours of sound are well below the 4 GB that fit in a WAV file.
        let bytes = song.frames as u32 * FRAME_BYTES as u32;
        Ok(Self {
            song,
            synthesiser,
            header: wav::header(FORMAT, SAMPLE_RATE, bytes),
            position: 0,
            next_event: 0,
            frame: 0,
            chunk: Vec::with_capacity(CHUNK_FRAMES * FRAME_BYTES),
            chunk_start: 0,
            left: vec![0.0; CHUNK_FRAMES],
            right: vec![0.0; CHUNK_FRAMES],
        })
    }

    /// Goes to a time. The channels are set as the song would have set them by then, and the notes
    /// that are held then start anew.
    fn jump(&mut self, frame: u64) {
        self.synthesiser.reset();
        self.next_event = self.song.event_at(frame);
        self.frame = frame;
        let mut held = [[0_u8; 128]; 16];
        for event in &self.song.events[..self.next_event] {
            let (key, velocity) = event.data;
            let held = &mut held[usize::from(event.channel)][usize::from(key)];
            match event.command {
                NOTE_ON => *held = velocity,
                NOTE_OFF => *held = 0,
                _ => send(&mut self.synthesiser, event),
            }
        }
        for (channel, keys) in held.iter().enumerate() {
            for (key, velocity) in keys.iter().enumerate() {
                if *velocity > 0 && channel != usize::from(DRUMS) {
                    let (channel, key) = (channel as i32, key as i32);
                    self.synthesiser.note_on(channel, key, i32::from(*velocity));
                }
            }
        }
    }

    /// Plays the next bit into `chunk`.
    fn play(&mut self) {
        let left_over = self.song.frames - self.frame;
        let count = CHUNK_FRAMES.min(usize::try_from(left_over).unwrap_or(CHUNK_FRAMES));
        let end = self.frame + count as u64;
        self.chunk_start = self.frame;
        let mut done = 0;
        while done < count {
            // Up to the next event, so that each is on time.
            let mut until = end;
            while let Some(event) = self.song.events.get(self.next_event) {
                if event.frame > self.frame {
                    until = until.min(event.frame);
                    break;
                }
                send(&mut self.synthesiser, event);
                self.next_event += 1;
            }
            let to = done + (until - self.frame) as usize;
            self.synthesiser
                .render(&mut self.left[done..to], &mut self.right[done..to]);
            self.frame = until;
            done = to;
        }
        self.chunk.clear();
        for (left, right) in self.left[..count].iter().zip(&self.right[..count]) {
            self.chunk.extend_from_slice(&left.to_le_bytes());
            self.chunk.extend_from_slice(&right.to_le_bytes());
        }
    }
}

fn send(synthesiser: &mut Synthesizer, event: &Event) {
    let (first, second) = event.data;
    synthesiser.process_midi_message(
        i32::from(event.channel),
        i32::from(event.command),
        i32::from(first),
        i32::from(second),
    );
}

impl wav::Source for MidiStream {
    fn len(&self) -> u64 {
        wav::HEADER_BYTES as u64 + self.song.frames * FRAME_BYTES as u64
    }

    fn position(&mut self) -> &mut u64 {
        &mut self.position
    }

    fn here(&mut self) -> Option<&[u8]> {
        let Some(place) = self.position.checked_sub(wav::HEADER_BYTES as u64) else {
            return Some(&self.header[self.position as usize..]);
        };
        let frame = place / FRAME_BYTES as u64;
        let chunk_end = self.chunk_start + (self.chunk.len() / FRAME_BYTES) as u64;
        if !(self.chunk_start..chunk_end).contains(&frame) {
            if frame != self.frame {
                self.jump(frame);
            }
            self.play();
        }
        let start = (place - self.chunk_start * FRAME_BYTES as u64) as usize;
        self.chunk.get(start..)
    }
}

#[cfg(test)]
mod tests {
    use super::wav::Source;
    use super::*;

    /// A file with one track, of 100 ticks to the beat.
    fn file(events: &[u8]) -> Vec<u8> {
        let mut bytes = b"MThd\0\0\0\x06\0\0\0\x01\0\x64MTrk".to_vec();
        bytes.extend((events.len() as u32).to_be_bytes());
        bytes.extend(events);
        bytes
    }

    #[test]
    fn a_song_follows_its_tempo() {
        let song = Song::read(&file(&[
            0, 0xC1, 40, // an instrument
            100, 0x91, 60, 90, // a beat of half a second later, a note
            0, 0xFF, 0x51, 3, 0x0F, 0x42, 0x40, // beats of a whole second
            100, 0x81, 60, 0, // one of those later, its end
            0, 0xE1, 0x01, 0x40, // a bend
            0, 0xFF, 0x2F, 0,
        ]))
        .expect("a song");
        let of = |frame, command, data| Event {
            frame,
            channel: 1,
            command,
            data,
        };
        assert_eq!(
            song.events,
            [
                of(0, PROGRAM, (40, 0)),
                of(22_050, NOTE_ON, (60, 90)),
                of(66_150, NOTE_OFF, (60, 0)),
                of(66_150, BEND, (1, 0x40)),
            ]
        );
        assert_eq!(song.frames, 66_150 + 3 * 44_100);
        assert_eq!(song.event_at(0), 0);
        assert_eq!(song.event_at(22_051), 2);
    }

    #[test]
    fn a_file_without_notes_is_an_error() {
        assert!(Song::read(&file(&[0, 0xFF, 0x2F, 0])).is_err());
        assert!(Song::read(b"MThd").is_err());
        assert!(Song::read(b"ID3").is_err());
    }

    #[test]
    fn a_song_is_not_endless() {
        let mut events = vec![0, 0x90, 60, 90];
        for _ in 0..40 {
            events.extend([0xFF, 0xFF, 0xFF, 0x7F, 0x80, 60, 0]);
        }
        events.extend([0, 0xFF, 0x2F, 0]);
        let song = Song::read(&file(&events)).expect("a song");
        assert!(song.frames <= (LONGEST_SECONDS + RING_SECONDS) * u64::from(SAMPLE_RATE));
    }

    /// With the sound font the player ships.
    #[test]
    fn it_sounds_the_same_from_anywhere() {
        let font = concat!(env!("CARGO_MANIFEST_DIR"), "/../assets/GeneralUser-GS.sf2");
        let font = read_sound_font(&std::fs::read(font).expect("the sound font")).expect("read");
        // An organ, which holds its notes: one for two seconds, then silence for four.
        let events = [
            0, 0xC0, 19, 0, 0x90, 60, 100, 0x83, 0x10, 0x80, 60, 0, 0x86, 0x20, 0x90, 60, 0, 0,
            0xFF, 0x2F, 0,
        ];
        let mut stream = MidiStream::new(&file(&events), &font).expect("a stream");
        assert_eq!(stream.len(), 44 + (6 + 3) * 44_100 * 8);
        let mut whole = vec![0; stream.len() as usize];
        assert_eq!(stream.read(&mut whole), Some(whole.len()));
        assert_eq!(stream.read(&mut [0; 9]), Some(0));

        let loudest = |bytes: &[u8]| {
            let samples = bytes.chunks_exact(4);
            let samples = samples.map(|b| f32::from_le_bytes([b[0], b[1], b[2], b[3]]).abs());
            samples.fold(0.0, f32::max)
        };
        let second = |number: usize| 44 + number * 44_100 * 8..44 + (number + 1) * 44_100 * 8;
        let held = loudest(&whole[second(1)]);
        assert!((0.01..1.0).contains(&held), "{held}");
        assert!(loudest(&whole[second(5)]) < held / 50.0);

        // From the middle of the note, it is held too.
        let mut part = vec![0; 44_100 * 4];
        assert!(stream.seek(second(1).start as u64 + 3));
        assert_eq!(stream.read(&mut part), Some(part.len()));
        let part = loudest(&part[5..]);
        assert!(part > held / 4.0, "{part} of {held}");

        // Back at the start, it plays from the top. The chorus is at another point of its
        // sway by then, so the samples are close and not equal.
        assert!(stream.seek(0));
        let mut again = vec![0; 44_100 * 8];
        assert_eq!(stream.read(&mut again), Some(again.len()));
        let (first, again) = (loudest(&whole[second(0)]), loudest(&again[44..]));
        assert!((again / first - 1.0).abs() < 0.2, "{again} and {first}");
        assert!(!stream.seek(whole.len() as u64 + 1));
    }
}
