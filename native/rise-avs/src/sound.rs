//! The sound as Winamp gave it to AVS, and when there is a beat in it.

use rise_eel::{Shared, Sound};

const COUNT: usize = Sound::SAMPLES;
pub(crate) const SILENCE: u8 = 128;

/// One channel. The last value is there twice, for what looks at two next to each other.
pub(crate) type Channel = [u8; COUNT + 1];

/// The sound of a frame. Channel 0 is left, 1 right and 2 their middle.
pub(crate) struct Heard {
    /// 128 is silence.
    pub waveform: [Channel; 3],
    pub spectrum: [Channel; 3],
    /// AVS made quiet frequencies louder with this.
    louder: [u8; 256],
}

impl Default for Heard {
    fn default() -> Self {
        let mut louder = [0; 256];
        for (value, louder) in louder.iter_mut().enumerate() {
            let level = (value as f64 * 60.0 / 255.0 + 1.0).ln() / 60_f64.ln();
            *louder = (level * 255.0) as u8;
        }
        Self {
            waveform: [[SILENCE; COUNT + 1]; 3],
            spectrum: [[0; COUNT + 1]; 3],
            louder,
        }
    }
}

impl Heard {
    pub fn hear(&mut self, sound: &Sound, shared: &mut Shared) {
        for channel in 0..2 {
            for (to, from) in self.waveform[channel]
                .iter_mut()
                .zip(&sound.waveform[channel])
            {
                *to = (from * 127.0).round() as i8 as u8 ^ SILENCE;
            }
            for (to, from) in self.spectrum[channel]
                .iter_mut()
                .zip(&sound.spectrum[channel])
            {
                *to = self.louder[usize::from((from * 255.0) as u8)];
            }
        }
        let [left, right, middle] = &mut self.waveform;
        for ((middle, left), right) in middle.iter_mut().zip(left).zip(right) {
            let half = |value: u8| (value ^ SILENCE) as i8 / 2;
            *middle = (half(*left) + half(*right)) as u8 ^ SILENCE;
        }
        let [left, right, middle] = &mut self.spectrum;
        for ((middle, left), right) in middle.iter_mut().zip(left).zip(right) {
            *middle = *left / 2 + *right / 2;
        }
        for channel in self.waveform.iter_mut().chain(&mut self.spectrum) {
            channel[COUNT] = channel[COUNT - 1];
        }
        for channel in 0..2 {
            let waveform = self.waveform[channel][..COUNT].iter();
            let spectrum = self.spectrum[channel][..COUNT].iter();
            shared.waveform[channel].clear();
            shared.waveform[channel]
                .extend(waveform.map(|value| (f32::from(*value) - 128.0) / 127.5));
            shared.spectrum[channel].clear();
            shared.spectrum[channel].extend(spectrum.map(|value| f32::from(*value) / 255.0));
        }
    }

    /// The value between two of a channel.
    pub fn at(channel: &Channel, place: f32) -> f32 {
        let first = (place as usize).min(COUNT - 1);
        let part = place - first as f32;
        f32::from(channel[first]) * (1.0 - part) + f32::from(channel[first + 1]) * part
    }
}

/// Hears a beat when it is louder than it was for a while.
#[derive(Debug, Default)]
pub(crate) struct Beats {
    peak: i32,
    quieter_peak: i32,
    last_beat: i32,
}

impl Beats {
    pub fn is_beat(&mut self, heard: &Heard) -> bool {
        let loudness = |channel: &Channel| -> i32 {
            let values = channel[..COUNT].iter();
            values.map(|value| (i32::from(*value) - 128).abs()).sum()
        };
        let now = loudness(&heard.waveform[0]).max(loudness(&heard.waveform[1]));
        self.peak = (self.peak * 125 + self.quieter_peak * 3) / 128;
        if now >= self.peak * 34 / 32 && now > COUNT as i32 * 16 {
            self.peak = (now + self.last_beat) / 2;
            self.last_beat = now;
            return true;
        }
        self.quieter_peak = if now > self.quieter_peak {
            now
        } else {
            self.quieter_peak * 14 / 16
        };
        false
    }
}
