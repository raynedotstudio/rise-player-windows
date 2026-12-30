//! What the buttons of the player do.

use serde::Serialize;

/// Further into an item than this, Previous starts it again.
const RESTART_AFTER_MS: i64 = 3000;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum Previous {
    /// There is nothing to go back to, and the button is off.
    Nothing,
    /// The item that is open starts again.
    Restart,
    /// The item before it is opened.
    Step,
}

/// What Previous does. `restarts_first` is whether the listener has it start a song again first,
/// which takes an item that can be sought in.
pub fn previous(
    has_one_before: bool,
    can_seek: bool,
    restarts_first: bool,
    position_ms: i64,
) -> Previous {
    let restarts = can_seek && restarts_first;
    if restarts && (position_ms > RESTART_AFTER_MS || !has_one_before) {
        Previous::Restart
    } else if has_one_before {
        Previous::Step
    } else {
        Previous::Nothing
    }
}

/// Where a seek ends up in an item this long.
pub fn seek_target(to_ms: f64, duration_ms: f64) -> i64 {
    to_ms.min(duration_ms).max(0.0) as i64
}

/// The speeds to choose from.
pub const SPEEDS: [f64; 7] = [0.25, 0.5, 0.75, 1.0, 1.25, 1.5, 2.0];

/// The next of [`SPEEDS`] that is faster, or slower. `None` past the last.
pub fn next_speed(speed: f64, faster: bool) -> Option<f64> {
    let mut speeds = SPEEDS.into_iter();
    if faster {
        speeds.find(|it| *it > speed + 0.01)
    } else {
        speeds.rfind(|it| *it < speed - 0.01)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn previous_starts_a_song_again_before_it_goes_back() {
        for (has_one_before, can_seek, restarts_first, position, expected) in [
            (true, true, true, 3001, Previous::Restart),
            (true, true, true, 3000, Previous::Step),
            (true, true, false, 60_000, Previous::Step),
            (true, false, true, 60_000, Previous::Step),
            (false, true, true, 0, Previous::Restart),
            (false, true, false, 60_000, Previous::Nothing),
            (false, false, true, 60_000, Previous::Nothing),
        ] {
            assert_eq!(
                previous(has_one_before, can_seek, restarts_first, position),
                expected
            );
        }
    }

    #[test]
    fn speeds_go_step_by_step() {
        assert_eq!(next_speed(1.0, true), Some(1.25));
        assert_eq!(next_speed(1.1, false), Some(1.0));
        assert_eq!(next_speed(2.0, true), None);
        assert_eq!(next_speed(0.25, false), None);
    }

    #[test]
    fn a_seek_stays_in_the_item() {
        assert_eq!(seek_target(-5.0, 1000.0), 0);
        assert_eq!(seek_target(500.9, 1000.0), 500);
        assert_eq!(seek_target(5000.0, 1000.0), 1000);
    }
}
