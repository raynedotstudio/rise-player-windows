//! Turns what the app plays into what the visualiser draws from.

use std::f32::consts::{PI, TAU};

use rise_core::visualiser::BANDS;
use rise_eel::Sound;
use rise_system::hearing::{Hearing, REMEMBERED, SAMPLE_RATE};

const HALF: usize = REMEMBERED / 2;
/// Quieter than this is taken for silence: 50 steps of the sound's 65,536.
const SILENCE: f32 = 0.001_5;
/// How loud the loudest of the last seconds is made, so that the listener's volume makes no difference.
const LOUD: f32 = 0.7;
/// How much of the loudest is left after a frame, which halves it in some 8 seconds.
const FADES: f32 = 0.998_6;
/// Full-scale music is far from loud in any one frequency.
const SPECTRUM_GAIN: f32 = 2.6;
const LOWEST: f32 = 45.0;
const HIGHEST: f32 = 14_000.0;

/// The sound of one frame.
#[derive(Debug, Default)]
pub(crate) struct Heard {
    pub sound: Sound,
    /// How loud each part is, from 0 to 1, for the visualiser's own effects.
    pub bands: [f32; BANDS],
}

#[derive(Debug)]
pub(crate) struct Listener {
    /// None while it is not listened, or when the system cannot.
    hearing: Option<Hearing>,
    samples: Box<[[f32; REMEMBERED]; 2]>,
    count: u64,
    loudest: f32,
    window: Vec<f32>,
    turns: Vec<(f32, f32)>,
    parts: Vec<(f32, f32)>,
    pub heard: Heard,
    /// How strongly the picture follows the sound.
    pub sensitivity: f32,
}

impl Listener {
    pub fn new() -> Self {
        let turn = |n: usize| -TAU * n as f32 / REMEMBERED as f32;
        Self {
            hearing: None,
            samples: Box::new([[0.0; REMEMBERED]; 2]),
            count: 0,
            loudest: SILENCE,
            window: (0..REMEMBERED)
                .map(|n| (PI * n as f32 / REMEMBERED as f32).sin().powi(2))
                .collect(),
            turns: (0..HALF).map(|n| (turn(n).cos(), turn(n).sin())).collect(),
            parts: vec![(0.0, 0.0); REMEMBERED],
            heard: Heard::default(),
            sensitivity: 1.0,
        }
    }

    /// Listens from here on, or no longer.
    pub fn listen(&mut self, on: bool) {
        if on && self.hearing.is_none() {
            self.hearing = Hearing::of_this_app();
        } else if !on {
            self.hearing = None;
        }
    }

    /// Takes in the sound of the last moment.
    pub fn follow(&mut self) {
        let count = self
            .hearing
            .as_ref()
            .map_or(self.count, |hearing| hearing.newest(&mut self.samples));
        if count == self.count {
            // Nothing plays any more, rather than the same going on.
            self.samples.iter_mut().for_each(|side| side.fill(0.0));
        }
        self.count = count;
        self.look_into();
    }

    /// Takes in made-up music as if it had played for so many seconds, for pictures of what a
    /// visualiser looks like.
    pub fn rehearse(&mut self, seconds: f32) {
        for n in 0..REMEMBERED {
            let since = (REMEMBERED - n) as f32 / SAMPLE_RATE as f32;
            let (left, right) = made_up((seconds - since).max(0.0));
            self.samples[0][n] = left;
            self.samples[1][n] = right;
        }
        self.look_into();
    }

    fn look_into(&mut self) {
        let newest = REMEMBERED - Sound::SAMPLES;
        let heard = self.samples.iter().flat_map(|side| &side[newest..]);
        let loudest = heard.fold(0.0_f32, |most, sample| most.max(sample.abs()));
        self.loudest = loudest.max(self.loudest * FADES);
        let gain = if self.loudest < SILENCE {
            0.0
        } else {
            LOUD / self.loudest
        };
        for (into, side) in self
            .heard
            .sound
            .waveform
            .iter_mut()
            .zip(self.samples.iter())
        {
            for (into, sample) in into.iter_mut().zip(&side[newest..]) {
                *into = (sample * gain).clamp(-1.0, 1.0);
            }
        }
        // Both sides at once: one as the real part, the other as the imaginary.
        for (n, part) in self.parts.iter_mut().enumerate() {
            let gain = gain * self.window[n];
            *part = (self.samples[0][n] * gain, self.samples[1][n] * gain);
        }
        transform(&mut self.parts, &self.turns);
        let mut loud = [[0.0_f32; HALF]; 2];
        for n in 1..HALF {
            let ((a, b), (c, d)) = (self.parts[n], self.parts[REMEMBERED - n]);
            // The window halves the sound, and each frequency is there twice.
            let scale = 2.0 / REMEMBERED as f32;
            loud[0][n] = (a + c).hypot(b - d) * scale;
            loud[1][n] = (b + d).hypot(c - a) * scale;
        }
        for (into, loud) in self.heard.sound.spectrum.iter_mut().zip(&loud) {
            for (n, into) in into.iter_mut().enumerate() {
                let first = n * HALF / Sound::SAMPLES;
                let end = ((n + 1) * HALF).div_ceil(Sound::SAMPLES).max(first + 1);
                let most = loud[first..end].iter().fold(0.0_f32, |a, b| a.max(*b));
                *into = (most * SPECTRUM_GAIN).min(1.0);
            }
        }
        for (band, into) in self.heard.bands.iter_mut().enumerate() {
            *into = band_level(&loud, band);
        }
        if self.sensitivity != 1.0 {
            let gain = self.sensitivity;
            let (sound, bands) = (&mut self.heard.sound, &mut self.heard.bands);
            let sides = sound.waveform.iter_mut().chain(&mut sound.spectrum);
            for loud in sides.flatten().chain(bands) {
                *loud = (*loud * gain).clamp(-1.0, 1.0);
            }
        }
    }
}

/// A kick, a bass line, hats and a melody, on both sides.
fn made_up(time: f32) -> (f32, f32) {
    const BASS: [f32; 8] = [55.0, 55.0, 65.4, 55.0, 82.4, 55.0, 73.4, 49.0];
    const MELODY: [f32; 8] = [440.0, 523.3, 659.3, 587.3, 440.0, 784.0, 659.3, 392.0];
    let beat = time % 0.5;
    let pitch = 45.0 * beat + 6.0 * (1.0 - (-beat * 30.0).exp());
    let kick = (pitch * TAU).sin() * (-beat * 9.0).exp() * 0.55;
    let phase = (time * BASS[(time * 4.0) as usize % 8]).fract();
    let bass = (phase * 2.0 - 1.0) * (-(time % 0.25) * 3.0).exp() * 0.16;
    // Many tones that do not fit together are as good as noise.
    let noise = (time * 7919.0 * TAU).sin() * (time * 10_007.0 * TAU).cos();
    let hat = noise * (-((time + 0.125) % 0.25) * 40.0).exp() * 0.2;
    let note = MELODY[(time * 2.0) as usize % 8];
    let melody = |detune: f32| (time * note * detune * TAU).sin() * 0.16;
    let middle = kick + bass;
    (middle + hat + melody(1.0), middle - hat + melody(1.006))
}

/// How loud a band is. Bands are as wide as they sound, and high ones are raised, as music has
/// little of them.
fn band_level(loud: &[[f32; HALF]; 2], band: usize) -> f32 {
    let edge = |band: usize| {
        let hertz = LOWEST * (HIGHEST / LOWEST).powf(band as f32 / BANDS as f32);
        hertz * REMEMBERED as f32 / SAMPLE_RATE as f32
    };
    let first = edge(band) as usize;
    let end = (edge(band + 1).ceil() as usize).clamp(first + 1, HALF);
    let most = loud
        .iter()
        .flat_map(|side| &side[first..end])
        .fold(0.0_f32, |a, b| a.max(*b));
    let raised = 1.0 + 7.0 * (band as f32 / BANDS as f32).powi(2);
    (most * raised * 1.6).sqrt().min(1.0)
}

/// The fast Fourier transform, in place.
fn transform(parts: &mut [(f32, f32)], turns: &[(f32, f32)]) {
    let count = parts.len();
    let shift = usize::BITS - count.trailing_zeros();
    for n in 0..count {
        let other = n.reverse_bits() >> shift;
        if other > n {
            parts.swap(n, other);
        }
    }
    let mut half = 1;
    while half < count {
        let step = count / (half * 2);
        for block in parts.chunks_exact_mut(half * 2) {
            let (low, high) = block.split_at_mut(half);
            for ((low, high), turn) in low.iter_mut().zip(high).zip(turns.iter().step_by(step)) {
                let turned = (
                    high.0 * turn.0 - high.1 * turn.1,
                    high.0 * turn.1 + high.1 * turn.0,
                );
                *high = (low.0 - turned.0, low.1 - turned.1);
                *low = (low.0 + turned.0, low.1 + turned.1);
            }
        }
        half *= 2;
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn hear(left: impl Fn(f32) -> f32, right: impl Fn(f32) -> f32) -> Listener {
        let mut listener = Listener::new();
        for n in 0..REMEMBERED {
            let time = n as f32 / SAMPLE_RATE as f32;
            listener.samples[0][n] = left(time);
            listener.samples[1][n] = right(time);
        }
        listener.look_into();
        listener
    }

    #[test]
    fn a_note_is_found_on_its_own_side() {
        let heard = hear(|t| (t * 1000.0 * TAU).sin() * 0.01, |_| 0.0).heard;
        let spectrum = &heard.sound.spectrum;
        let highest =
            (0..Sound::SAMPLES).max_by(|a, b| spectrum[0][*a].total_cmp(&spectrum[0][*b]));
        // 1 kHz of 22.05.
        assert!((25..=27).contains(&highest.expect("some")));
        assert!(spectrum[0][26] > 0.9 && spectrum[1].iter().all(|loud| *loud < 0.02));
        let loudest = heard.bands.iter().fold(0.0_f32, |a, b| a.max(*b));
        assert!(loudest > 0.9 && heard.bands[0] < 0.1);
    }

    #[test]
    fn the_volume_makes_no_difference() {
        let peak = |volume: f32| {
            let heard = hear(|t| (t * 300.0 * TAU).sin() * volume, |_| 0.0).heard;
            heard.sound.waveform[0]
                .iter()
                .fold(0.0_f32, |a, b| a.max(*b))
        };
        assert!((peak(0.02) - peak(0.8)).abs() < 0.01);
        assert_eq!(peak(0.000_1), 0.0);
    }
}
