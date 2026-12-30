//! Where a song is at any moment, from the samples a player sends now and then, and which line of
//! its lyrics that is.

/// A difference this large is a seek, and is followed at once.
const SEEK_MS: f64 = 350.0;
/// A smaller one is made up over this long, so that the highlight glides instead of twitching.
const CATCH_UP_MS: f64 = 500.0;
/// After a jump the player goes on reporting the old place for a moment.
const JUMP_SETTLES_MS: f64 = 900.0;

/// Times are milliseconds on any clock that only goes forward.
#[derive(Debug, Clone, Default)]
pub struct Clock {
    position: f64,
    since: f64,
    to_make_up: f64,
    jumped_at: Option<f64>,
    is_playing: bool,
    /// When each line starts, in order. Empty while the lyrics have no times.
    lines: Vec<i64>,
}

impl Clock {
    pub fn is_playing(&self) -> bool {
        self.is_playing
    }

    pub fn position_at(&self, now: f64) -> f64 {
        if !self.is_playing {
            return self.position;
        }
        let elapsed = (now - self.since).max(0.0);
        self.position + elapsed + self.to_make_up * (elapsed / CATCH_UP_MS).min(1.0)
    }

    /// Takes a position the player reports.
    pub fn sample(&mut self, position: f64, is_playing: bool, now: f64) {
        let expected = self.position_at(now);
        let difference = position - expected;
        let is_far = difference.abs() > SEEK_MS;
        if is_far && self.jumped_at.is_some_and(|at| now - at < JUMP_SETTLES_MS) {
            self.anchor(expected, is_playing, now);
            return;
        }
        // Paused, the player's word is exact.
        if is_far || !is_playing || !self.is_playing {
            self.anchor(position, is_playing, now);
        } else {
            self.anchor(expected, is_playing, now);
            self.to_make_up = difference;
        }
    }

    /// Goes to a position the player has been asked to seek to, before it reports being there.
    pub fn jump(&mut self, position: f64, now: f64) {
        self.anchor(position, self.is_playing, now);
        self.jumped_at = Some(now);
    }

    /// Goes to the start of the next song.
    pub fn reset(&mut self, now: f64) {
        self.anchor(0.0, self.is_playing, now);
        self.jumped_at = None;
    }

    fn anchor(&mut self, position: f64, is_playing: bool, now: f64) {
        self.position = position;
        self.since = now;
        self.to_make_up = 0.0;
        self.is_playing = is_playing;
    }

    pub fn set_lines(&mut self, starts: Vec<i64>) {
        self.lines = starts;
    }

    /// The last line that has started, or None before the first.
    #[allow(clippy::cast_precision_loss)] // A song is not that long.
    pub fn line_at(&self, position: f64) -> Option<usize> {
        let started = self
            .lines
            .partition_point(|&start| start as f64 <= position);
        started.checked_sub(1)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn playing_from(position: f64) -> Clock {
        let mut clock = Clock::default();
        clock.sample(position, true, 0.0);
        clock
    }

    fn assert_near(value: f64, expected: f64) {
        assert!(
            (value - expected).abs() < 0.001,
            "{value} is not {expected}"
        );
    }

    #[test]
    fn it_goes_on_between_samples_only_while_playing() {
        let mut clock = playing_from(1_000.0);
        assert_near(clock.position_at(250.0), 1_250.0);
        clock.sample(1_240.0, false, 250.0);
        assert_near(clock.position_at(900.0), 1_240.0);
    }

    #[test]
    fn a_small_difference_is_made_up_and_a_large_one_followed() {
        let mut clock = playing_from(0.0);
        clock.sample(600.0, true, 500.0);
        assert_near(clock.position_at(500.0), 500.0);
        assert_near(clock.position_at(750.0), 800.0);
        assert_near(clock.position_at(1_000.0), 1_100.0);
        clock.sample(9_000.0, true, 1_000.0);
        assert_near(clock.position_at(1_000.0), 9_000.0);
    }

    #[test]
    fn a_late_report_does_not_undo_a_jump() {
        let mut clock = playing_from(0.0);
        clock.jump(60_000.0, 100.0);
        clock.sample(500.0, true, 500.0);
        assert_near(clock.position_at(500.0), 60_400.0);
        clock.sample(1_100.0, true, 1_100.0);
        assert_near(clock.position_at(1_100.0), 1_100.0);
        clock.reset(2_000.0);
        clock.sample(5_000.0, true, 2_100.0);
        assert_near(clock.position_at(2_100.0), 5_000.0);
    }

    #[test]
    fn a_line_shows_until_the_next_starts() {
        let mut clock = Clock::default();
        assert_eq!(clock.line_at(5.0), None);
        clock.set_lines(vec![100, 200, 200, 300]);
        let lines = [99.0, 100.0, 199.9, 200.0, 9_000.0].map(|at| clock.line_at(at));
        assert_eq!(lines, [None, Some(0), Some(0), Some(2), Some(3)]);
    }
}
