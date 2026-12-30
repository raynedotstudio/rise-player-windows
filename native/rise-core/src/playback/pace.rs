//! When to show the pictures of a short video that goes round and round.

/// Between two pictures whose times say nothing of use: where a round starts again, and where
/// Apple's clips skip ten seconds after their first few.
const USUAL: i64 = 33;
const MOST_APART: i64 = 250;

/// All times are in milliseconds.
#[derive(Debug, Default)]
pub struct Pace {
    /// When the round that plays started, had it never been held up.
    origin: i64,
    /// When in its round the last picture was due.
    last: Option<i64>,
}

impl Pace {
    /// For how long to wait before the picture that is due at `due` of its round is shown. `now` is
    /// by any clock, always the same one.
    pub fn wait_for(&mut self, due: i64, now: i64) -> i64 {
        let mut wait = self.origin + due - now;
        let follows = self.last.is_some_and(|last| due > last);
        if !follows || wait.abs() > MOST_APART {
            wait = if self.last.is_some() { USUAL } else { 0 };
            self.origin = now + wait - due;
        }
        self.last = Some(due);
        wait.max(0)
    }

    /// It was held, so the next picture is shown at once.
    pub fn hold(&mut self) {
        self.last = None;
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn pictures_come_when_they_are_due() {
        let mut pace = Pace::default();
        assert_eq!(pace.wait_for(0, 5000), 0);
        assert_eq!(pace.wait_for(40, 5010), 30);
        assert_eq!(pace.wait_for(80, 5050), 30);
        // One that is late is shown at once, and the next is on time again.
        assert_eq!(pace.wait_for(120, 5150), 0);
        assert_eq!(pace.wait_for(160, 5150), 10);
    }

    #[test]
    fn a_new_round_and_a_gap_go_on_evenly() {
        let mut pace = Pace::default();
        pace.wait_for(1000, 0);
        assert_eq!(pace.wait_for(0, 10), USUAL);
        assert_eq!(pace.wait_for(40, 10 + USUAL), 40);
        assert_eq!(pace.wait_for(10_000, 100), USUAL);
        // It was held up for long, and does not hurry to catch up.
        assert_eq!(pace.wait_for(10_040, 90_000), USUAL);
        pace.hold();
        assert_eq!(pace.wait_for(10_080, 200_000), 0);
    }
}
