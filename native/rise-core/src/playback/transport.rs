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
    fn a_seek_stays_in_the_item() {
        assert_eq!(seek_target(-5.0, 1000.0), 0);
        assert_eq!(seek_target(500.9, 1000.0), 500);
        assert_eq!(seek_target(5000.0, 1000.0), 1000);
    }
}
