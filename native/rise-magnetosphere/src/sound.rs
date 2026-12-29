//! The sound as iTunes gave it to its visualisers.

pub const SAMPLES: usize = 512;

#[repr(C)]
pub struct Sound {
    waveform_channels: u8,
    waveform: [[u8; SAMPLES]; 2],
    spectrum_channels: u8,
    spectrum: [[u8; SAMPLES]; 2],
}

const _: () = assert!(size_of::<Sound>() == 0x802);

impl Default for Sound {
    fn default() -> Self {
        Self {
            waveform_channels: 2,
            waveform: [[128; SAMPLES]; 2],
            spectrum_channels: 2,
            spectrum: [[0; SAMPLES]; 2],
        }
    }
}

impl Sound {
    /// Takes in the newest samples of each side, from -1 to 1.
    pub fn hear(&mut self, samples: &[[f32; SAMPLES]; 2]) {
        for (side, samples) in samples.iter().enumerate() {
            let mut parts = [(0.0_f32, 0.0_f32); SAMPLES];
            for (n, sample) in samples.iter().enumerate() {
                let sample = if sample.is_finite() {
                    sample.clamp(-1.0, 1.0)
                } else {
                    0.0
                };
                self.waveform[side][n] = (sample * 127.0) as i8 as u8 ^ 0x80;
                let place = n.reverse_bits() >> (usize::BITS - SAMPLES.ilog2());
                parts[place] = (sample * 32_767.0, 0.0);
            }
            transform(&mut parts);
            let spectrum = &mut self.spectrum[side];
            // Without the constant part, and with the highest last. The other half stays empty.
            for n in 1..SAMPLES / 2 {
                let (real, imaginary) = parts[n];
                spectrum[n - 1] = (real.hypot(imaginary) * (n as f32).sqrt() / 8192.0) as u8;
            }
            spectrum[SAMPLES / 2 - 1] = (parts[SAMPLES / 2].0.abs() * 16.0 / 8192.0) as u8;
        }
    }
}

/// The fast Fourier transform, for parts that are in bit-reversed order.
fn transform(parts: &mut [(f32, f32); SAMPLES]) {
    let mut size = 2;
    while size <= SAMPLES {
        for block in parts.chunks_exact_mut(size) {
            let (low, high) = block.split_at_mut(size / 2);
            for (n, (low, high)) in low.iter_mut().zip(high).enumerate() {
                let (sin, cos) = (-std::f32::consts::TAU * n as f32 / size as f32).sin_cos();
                let turned = (high.0 * cos - high.1 * sin, high.1 * cos + high.0 * sin);
                *high = (low.0 - turned.0, low.1 - turned.1);
                *low = (low.0 + turned.0, low.1 + turned.1);
            }
        }
        size *= 2;
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_note_is_in_its_own_place() {
        let mut samples = [[0.0; SAMPLES]; 2];
        for (n, sample) in samples[0].iter_mut().enumerate() {
            *sample = (std::f32::consts::TAU * n as f32 * 9.0 / SAMPLES as f32).cos() * 0.05;
        }
        let mut sound = Sound::default();
        sound.hear(&samples);
        assert_eq!(sound.spectrum[0][8], 153);
        assert_eq!(
            sound.spectrum[0].iter().filter(|loud| **loud != 0).count(),
            1
        );
        assert_eq!(sound.spectrum[1], [0; SAMPLES]);
        assert_eq!(sound.waveform[0][0], 134);
        assert_eq!(sound.waveform[1], [128; SAMPLES]);
    }

    #[test]
    fn what_is_no_sound_is_silent() {
        let mut sound = Sound::default();
        sound.hear(&[[f32::NAN; SAMPLES], [1.0; SAMPLES]]);
        assert_eq!(sound.spectrum, [[0; SAMPLES]; 2]);
        assert_eq!(sound.waveform[1][0], 255);
    }
}
