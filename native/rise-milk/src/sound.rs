//! What `MilkDrop` hears: how loud the bass, middle and treble are next to what they were lately,
//! and the waveform, shifted so that it stays in place from picture to picture.

use crate::adjust::Adjust;
use rise_eel::Sound;
use std::f32::consts::{FRAC_PI_2, TAU};

/// How many samples of the waveform are drawn at most. The rest are for shifting it into place.
pub(crate) const DRAWN: usize = 480;
pub(crate) const FREQUENCIES: usize = 512;
const SAMPLES: usize = Sound::SAMPLES;
const TRANSFORM: usize = FREQUENCIES * 2;
/// Presets reckon with the 8 bits of Winamp's samples.
const LOUDEST: f32 = 128.0;
/// How often the waveform is halved to find out how far it has moved.
const OCTAVES: usize = 6;
const SPACE: usize = SAMPLES - DRAWN;

/// A Fourier transform that makes the low frequencies about as loud as the high ones.
#[derive(Debug)]
struct Transform {
    order: Vec<u16>,
    turns: Vec<[f32; 2]>,
    envelope: Vec<f32>,
    levels: Vec<f32>,
    real: Vec<f32>,
    imaginary: Vec<f32>,
}

impl Transform {
    fn new() -> Self {
        let bits = TRANSFORM.trailing_zeros();
        let angle = |n: usize| -TAU * n as f32 / TRANSFORM as f32;
        let envelope = |n: usize| (n as f32 / SAMPLES as f32 * TAU - FRAC_PI_2).sin();
        let level = |n: usize| ((FREQUENCIES - n) as f32 / FREQUENCIES as f32).ln();
        Self {
            order: (0..TRANSFORM as u16)
                .map(|n| n.reverse_bits() >> (u16::BITS - bits))
                .collect(),
            turns: (0..FREQUENCIES)
                .map(|n| [angle(n).cos(), angle(n).sin()])
                .collect(),
            envelope: (0..SAMPLES).map(|n| 0.5 + 0.5 * envelope(n)).collect(),
            levels: (0..FREQUENCIES).map(|n| -0.02 * level(n)).collect(),
            real: vec![0.0; TRANSFORM],
            imaginary: vec![0.0; TRANSFORM],
        }
    }

    fn run(&mut self, sample: impl Fn(usize) -> f32, spectrum: &mut [f32; FREQUENCIES]) {
        for (real, at) in self.real.iter_mut().zip(&self.order) {
            let at = usize::from(*at);
            *real = self
                .envelope
                .get(at)
                .map_or(0.0, |level| level * sample(at));
        }
        self.imaginary.fill(0.0);
        let mut half = 1;
        while half < TRANSFORM {
            let step = FREQUENCIES / half;
            for first in (0..TRANSFORM).step_by(half * 2) {
                for n in 0..half {
                    let (a, b) = (first + n, first + n + half);
                    let [cos, sin] = self.turns[n * step];
                    let real = cos * self.real[b] - sin * self.imaginary[b];
                    let imaginary = cos * self.imaginary[b] + sin * self.real[b];
                    self.real[b] = self.real[a] - real;
                    self.imaginary[b] = self.imaginary[a] - imaginary;
                    self.real[a] += real;
                    self.imaginary[a] += imaginary;
                }
            }
            half *= 2;
        }
        for (n, loudness) in spectrum.iter_mut().enumerate() {
            *loudness = self.levels[n] * self.real[n].hypot(self.imaginary[n]);
        }
    }
}

/// Bass, middle and treble.
pub(crate) type Bands = [f32; 3];

/// Hears the sound of each picture.
#[derive(Debug)]
pub(crate) struct Listener {
    transform: Transform,
    before: Box<[[f32; SAMPLES]; 2]>,
    moved_before: [usize; 2],
    recent: Bands,
    usual: Bands,
    /// From -128 to 128.
    pub(crate) adjust: Adjust,
    pub(crate) waveform: Box<[[f32; SAMPLES]; 2]>,
    /// The waveform as large and as smooth as the preset wants its wave.
    pub(crate) smooth: Box<[[f32; SAMPLES]; 2]>,
    pub(crate) spectrum: Box<[[f32; FREQUENCIES]; 2]>,
    /// How loud it is.
    pub(crate) loudness: Bands,
    /// The same next to how loud it usually is: around 1.
    pub(crate) relative: Bands,
    /// The same, but slower to change.
    pub(crate) attenuated: Bands,
}

impl Listener {
    pub(crate) fn new() -> Self {
        Self {
            transform: Transform::new(),
            before: Box::new([[0.0; SAMPLES]; 2]),
            moved_before: [0; 2],
            recent: [0.0; 3],
            usual: [0.0; 3],
            waveform: Box::new([[0.0; SAMPLES]; 2]),
            smooth: Box::new([[0.0; SAMPLES]; 2]),
            spectrum: Box::new([[0.0; FREQUENCIES]; 2]),
            loudness: [0.0; 3],
            adjust: Adjust::default(),
            relative: [1.0; 3],
            attenuated: [1.0; 3],
        }
    }

    /// `frame` counts all pictures so far. Only some presets need the spectrum.
    pub(crate) fn hear(&mut self, sound: &Sound, frame: u64, fps: f32, needs_spectrum: bool) {
        for channel in 0..2 {
            let heard = &sound.waveform[channel];
            for (sample, heard) in self.waveform[channel].iter_mut().zip(heard) {
                *sample = if heard.is_finite() {
                    heard.clamp(-1.0, 1.0) * LOUDEST
                } else {
                    0.0
                };
            }
            if needs_spectrum {
                let waveform = &self.waveform[channel];
                // The mean of two neighbours has less noise.
                let sample = |n: usize| 0.5 * (waveform[n] + waveform[n.saturating_sub(1)]);
                self.transform.run(sample, &mut self.spectrum[channel]);
            }
            self.align(channel);
        }
        let mut spectrum = [0.0; FREQUENCIES];
        let left = &self.waveform[0];
        self.transform.run(|n| left[n], &mut spectrum);
        self.measure(&spectrum, frame, fps);
    }

    /// Shifts the waveform to where it looks most like the one before.
    fn align(&mut self, channel: usize) {
        let new = &mut self.waveform[channel];
        let old = &mut self.before[channel];
        let moved = shift(new, &old[self.moved_before[channel]..]);
        old.copy_from_slice(new);
        self.moved_before[channel] = moved;
        if moved > 0 {
            new.copy_within(moved..moved + DRAWN, 0);
            new[DRAWN..].fill(0.0);
        }
    }

    fn measure(&mut self, spectrum: &[f32; FREQUENCIES], frame: u64, fps: f32) {
        // Rates are for 30 pictures a second.
        let at_fps = |rate: f32| rate.powf(30.0 / fps);
        for band in 0..3 {
            let part = FREQUENCIES * band / 6..FREQUENCIES * (band + 1) / 6;
            let now: f32 = spectrum[part].iter().sum();
            let mix = |old: f32, rate: f32| old * rate + now * (1.0 - rate);
            let rises = now > self.recent[band];
            self.recent[band] = mix(self.recent[band], at_fps(if rises { 0.2 } else { 0.5 }));
            let slow = at_fps(if frame < 50 { 0.9 } else { 0.992 });
            self.usual[band] = mix(self.usual[band], slow);
            self.loudness[band] = now;
            let usual = self.usual[band];
            let next_to = |loudness: f32| {
                if usual.abs() < 0.001 {
                    1.0
                } else {
                    loudness / usual
                }
            };
            self.relative[band] = self.adjust.loudness(next_to(now));
            self.attenuated[band] = self.adjust.loudness(next_to(self.recent[band]));
        }
    }

    /// Makes the wave that a preset's own wave mode draws.
    pub(crate) fn smoothen(&mut self, scale: f32, smoothing: f32) {
        let scale = scale / LOUDEST;
        let new = scale * (1.0 - smoothing);
        for (smooth, waveform) in self.smooth.iter_mut().zip(&*self.waveform) {
            let mut last = waveform[0] * scale;
            smooth[0] = last;
            for (smooth, sample) in smooth.iter_mut().zip(waveform).skip(1) {
                last = sample * new + last * smoothing;
                *smooth = last;
            }
        }
    }
}

/// How far to shift `new` for it to look most like `old`: first roughly, in waveforms with few
/// samples, then around what that gave with twice as many.
fn shift(new: &[f32; SAMPLES], old: &[f32]) -> usize {
    let mut news = [[0.0_f32; SAMPLES]; OCTAVES];
    let mut olds = [[0.0_f32; SAMPLES]; OCTAVES];
    news[0] = *new;
    olds[0][..DRAWN].copy_from_slice(&old[..DRAWN]);
    for octave in 1..OCTAVES {
        for n in 0..SAMPLES >> octave {
            news[octave][n] = 0.5 * (news[octave - 1][n * 2] + news[octave - 1][n * 2 + 1]);
            olds[octave][n] = 0.5 * (olds[octave - 1][n * 2] + olds[octave - 1][n * 2 + 1]);
        }
    }
    let (mut first, mut end) = (0, SPACE >> (OCTAVES - 1));
    let mut best = 0;
    for octave in (0..OCTAVES).rev() {
        let mut least = f32::INFINITY;
        for moved in first..end {
            let difference = difference(&news[octave][moved..], &olds[octave], DRAWN >> octave);
            if difference < least {
                (least, best) = (difference, moved);
            }
        }
        if octave > 0 {
            first = (best * 2).saturating_sub(1);
            end = (best * 2 + 3).min(SPACE >> (octave - 1));
        }
    }
    best
}

/// The middle counts, the first and last third do not.
fn difference(new: &[f32], old: &[f32], count: usize) -> f32 {
    let mut sum = 0.0;
    for n in 0..count {
        let from_edge = if n < count / 2 { n } else { count - 1 - n };
        let weight = from_edge as f32 * 2.0 / count as f32;
        let weight = ((weight - 0.8) * 5.0 + 0.8).clamp(0.0, 1.0);
        if weight > 0.0 {
            sum += ((new[n] - old[n]) * weight).abs();
        }
    }
    sum
}

#[cfg(test)]
mod tests {
    use super::*;

    fn tone(turns: f32, phase: f32) -> Sound {
        let mut sound = Sound::default();
        for channel in &mut sound.waveform {
            for (n, sample) in channel.iter_mut().enumerate() {
                *sample = 0.5 * ((n as f32 / 576.0) * TAU * turns + phase).sin();
            }
        }
        sound
    }

    #[test]
    fn loudness_is_next_to_what_is_usual() {
        let mut listener = Listener::new();
        listener.hear(&Sound::default(), 0, 60.0, false);
        assert_eq!(listener.relative, [1.0; 3]);
        for frame in 1..400 {
            listener.hear(&tone(10.0, 0.0), frame, 60.0, false);
        }
        assert!((listener.relative[0] - 1.0).abs() < 0.05);
        let mut loud = tone(10.0, 0.0);
        loud.waveform[0].iter_mut().for_each(|s| *s *= 2.0);
        listener.hear(&loud, 400, 60.0, false);
        assert!(listener.relative[0] > 1.8);
        assert!(listener.attenuated[0] < listener.relative[0]);
    }

    #[test]
    fn each_tone_is_in_its_band() {
        let band = |turns| {
            let mut listener = Listener::new();
            listener.hear(&tone(turns, 0.0), 0, 60.0, true);
            let [bass, middle, treble] = listener.loudness;
            let loudest = bass.max(middle).max(treble);
            [bass, middle, treble]
                .iter()
                .position(|loudness| *loudness == loudest)
        };
        assert_eq!(band(20.0), Some(0));
        assert_eq!(band(70.0), Some(1));
        assert_eq!(band(120.0), Some(2));
    }

    #[test]
    fn a_wave_that_moves_is_shifted_back() {
        let mut listener = Listener::new();
        listener.hear(&tone(8.0, 0.0), 0, 60.0, false);
        let before = listener.waveform[0];
        listener.hear(&tone(8.0, -1.0), 1, 60.0, false);
        let after = listener.waveform[0];
        let apart = (0..DRAWN)
            .map(|n| (before[n] - after[n]).abs())
            .sum::<f32>();
        assert!(apart / (DRAWN as f32) < 3.0, "{apart}");
    }

    #[test]
    fn broken_samples_are_silence() {
        let mut sound = Sound::default();
        sound.waveform[0].fill(f32::NAN);
        let mut listener = Listener::new();
        listener.hear(&sound, 0, 60.0, true);
        assert_eq!(listener.relative, [1.0; 3]);
    }
}
