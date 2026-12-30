//! Turns how loud the speakers are into a pulse from 0 to 1 that jumps with each beat and falls away
//! after it. It is measured against how loud the song has been lately, so a quiet song or a low
//! volume moves as much.

const SILENCE: f64 = 0.004;
const RISE_MS: f64 = 35.0;
const FALL_MS: f64 = 260.0;
const LOUDEST_FADES_MS: f64 = 6_000.0;

#[derive(Debug, Clone, Copy)]
pub struct Pulse {
    loudest: f64,
    value: f64,
}

impl Default for Pulse {
    fn default() -> Self {
        Self {
            loudest: SILENCE,
            value: 0.0,
        }
    }
}

impl Pulse {
    /// The pulse `elapsed_ms` after the last one. `peak` is the loudest the speakers are now, 0 to 1.
    pub fn next(&mut self, peak: f64, elapsed_ms: f64) -> f64 {
        let faded = self.loudest * (-elapsed_ms / LOUDEST_FADES_MS).exp();
        self.loudest = peak.max(SILENCE).max(faded);
        // Squared, so the beats stand out from the level the song holds between them.
        let loudness = match peak < SILENCE {
            true => 0.0,
            false => (peak / self.loudest).powi(2),
        };
        let is_rising = loudness > self.value;
        let pace = if is_rising { RISE_MS } else { FALL_MS };
        // At a pace that does not depend on how often this is asked.
        self.value = loudness + (self.value - loudness) * (-elapsed_ms / pace).exp();
        self.value
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn highest_beat(volume: f64) -> f64 {
        let mut pulse = Pulse::default();
        let peaks = (0..60).map(|step| match step % 10 < 3 {
            true => volume,
            false => volume * 0.3,
        });
        peaks.map(|peak| pulse.next(peak, 33.0)).fold(0.0, f64::max)
    }

    #[test]
    fn it_moves_as_much_for_a_quiet_song() {
        assert!((highest_beat(0.9) - highest_beat(0.05)).abs() < 0.01);
        assert!(highest_beat(0.9) > 0.8);
    }

    #[test]
    fn it_falls_away_in_silence() {
        let mut pulse = Pulse::default();
        assert!(pulse.next(0.5, 200.0) > 0.9);
        for _ in 0..60 {
            pulse.next(0.0, 33.0);
        }
        assert!(pulse.next(0.0, 33.0) < 0.01);
    }
}
