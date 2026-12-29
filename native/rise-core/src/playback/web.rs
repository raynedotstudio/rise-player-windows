//! What a music service's own web player is doing, as the transport shows it.
//!
//! The service's player says where it is a few times a second. The clock here fills the gaps, so
//! that a seek bar and synced lyrics move smoothly, and runs only once the player has said that it
//! can be heard, so that they never get ahead while a song buffers.

use std::time::{Duration, Instant};

/// Whose player it is.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum WebService {
    AppleMusic,
    Spotify,
}

/// What the play button has the player do.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Toggle {
    Nothing,
    Play,
    Pause,
}

/// Lengths are milliseconds. A length is 0 while it is not known.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct WebState {
    pub is_playing: bool,
    pub has_media: bool,
    /// A station plays one song after another and cannot be sought in.
    pub is_station: bool,
    pub position: i64,
    pub duration: i64,
}

/// Apple's previews run 30 or 90 seconds; the rest covers rounding.
const LONGEST_PREVIEW: i64 = 95_000;
/// How much longer a song is than a preview before one can be told from the other.
const PREVIEW_MARGIN: i64 = 10_000;
/// A player can round its position down to the second, so a report this far behind is no jump.
const COARSE_REPORT: i64 = 1_500;

#[derive(Debug, Clone, Copy)]
struct Clock {
    position: i64,
    since: Option<Instant>,
}

/// One service's player. It opens an item at a time.
#[derive(Debug)]
pub struct WebSession {
    service: WebService,
    state: WebState,
    clock: Clock,
    /// The song's length in the catalogue, which a preview clip is much shorter than.
    full_length: i64,
    preview_checked: bool,
    /// A finished song can be reported twice: as the song ends, and as the queue does.
    awaits_end: bool,
    /// In percent.
    speed: u32,
}

impl WebSession {
    pub fn new(service: WebService) -> Self {
        Self {
            service,
            state: WebState::default(),
            clock: Clock {
                position: 0,
                since: None,
            },
            full_length: 0,
            preview_checked: false,
            awaits_end: false,
            speed: 100,
        }
    }

    /// How fast songs play, in percent of their own speed.
    pub fn set_speed(&mut self, speed: u32, now: Instant) {
        self.set_clock(self.position(now), self.clock.since.is_some(), now);
        self.speed = speed;
    }

    pub fn state(&self, now: Instant) -> WebState {
        WebState {
            position: self.position(now),
            ..self.state
        }
    }

    /// Another item is about to be opened, or playback stops.
    pub fn close(&mut self) {
        let speed = self.speed;
        *self = Self {
            speed,
            ..Self::new(self.service)
        };
    }

    /// The player has started an item by itself. It counts as playing already, so that nothing
    /// toggles it back, but is not heard yet.
    pub fn opened(&mut self, full_length: i64, is_station: bool) {
        self.close();
        self.state.has_media = true;
        self.state.is_playing = true;
        self.state.is_station = is_station;
        // A station moves on to its next song by itself.
        self.awaits_end = !is_station;
        self.start_song(full_length);
    }

    /// A station has moved on to another song. False when none is open.
    pub fn next_song(&mut self, full_length: i64) -> bool {
        let is_open = self.state.has_media && self.state.is_station;
        if is_open {
            self.start_song(full_length);
        }
        is_open
    }

    /// The player says where it is. False when what plays is only a preview clip, which happens
    /// without a subscription, or where the browser cannot play protected sound; it is closed then.
    #[must_use]
    pub fn report(&mut self, position: i64, duration: i64, is_playing: bool, now: Instant) -> bool {
        if !self.state.has_media {
            return true;
        }
        let clock = self.position(now);
        let behind = clock - position;
        let is_rounding =
            self.clock.since.is_some() && is_playing && (0..COARSE_REPORT).contains(&behind);
        self.state.is_playing = is_playing;
        self.set_clock(if is_rounding { clock } else { position }, is_playing, now);
        if duration <= 0 {
            return true;
        }
        self.state.duration = duration;
        let is_first = !std::mem::replace(&mut self.preview_checked, true);
        let is_preview = self.service == WebService::AppleMusic
            && is_first
            && is_preview(self.full_length, duration);
        if is_preview {
            self.close();
        }
        !is_preview
    }

    /// The sound has stopped for a while without the song being paused. The clock waits for it.
    pub fn hold(&mut self, position: i64) {
        if self.state.has_media {
            self.clock = Clock {
                position,
                since: None,
            };
        }
    }

    /// The song has finished. False when that is known already.
    pub fn ended(&mut self) -> bool {
        if !std::mem::take(&mut self.awaits_end) {
            return false;
        }
        self.state.is_playing = false;
        // Apple's player can play a finished song again; Spotify's has let go of it.
        self.state.has_media = self.service == WebService::AppleMusic;
        self.clock = Clock {
            position: self.state.duration,
            since: None,
        };
        true
    }

    /// The player has broken down. False when nothing was open.
    pub fn failed(&mut self, now: Instant) -> bool {
        let had_media = std::mem::take(&mut self.state.has_media);
        if had_media {
            self.awaits_end = false;
            self.state.is_playing = false;
            self.freeze(now);
        }
        had_media
    }

    /// The play button. Pausing holds the clock at once; it goes on when the player says that
    /// there is sound again.
    pub fn toggle(&mut self, now: Instant) -> Toggle {
        if !self.state.has_media {
            return Toggle::Nothing;
        }
        self.state.is_playing = !self.state.is_playing;
        self.freeze(now);
        if self.state.is_playing {
            Toggle::Play
        } else {
            Toggle::Pause
        }
    }

    /// False when nothing is open.
    pub fn seek(&mut self, position: i64, now: Instant) -> bool {
        if self.state.has_media {
            let position = position.clamp(0, self.state.duration.max(0));
            self.set_clock(position, self.clock.since.is_some(), now);
        }
        self.state.has_media
    }

    fn start_song(&mut self, full_length: i64) {
        self.full_length = full_length;
        self.state.duration = full_length;
        self.preview_checked = false;
        self.clock = Clock {
            position: 0,
            since: None,
        };
    }

    fn position(&self, now: Instant) -> i64 {
        let Some(since) = self.clock.since else {
            return self.clock.position;
        };
        let passed = millis(now.saturating_duration_since(since));
        let advanced = self.clock.position + passed.saturating_mul(self.speed.into()) / 100;
        if self.state.duration > 0 {
            advanced.min(self.state.duration)
        } else {
            advanced
        }
    }

    fn set_clock(&mut self, position: i64, is_running: bool, now: Instant) {
        self.clock = Clock {
            position,
            since: is_running.then_some(now),
        };
    }

    fn freeze(&mut self, now: Instant) {
        self.set_clock(self.position(now), false, now);
    }
}

fn millis(duration: Duration) -> i64 {
    i64::try_from(duration.as_millis()).unwrap_or(i64::MAX)
}

fn is_preview(full_length: i64, played: i64) -> bool {
    (1..=LONGEST_PREVIEW).contains(&played) && full_length > played + PREVIEW_MARGIN
}

/// The gain, 0 to 1, for a web player at a position of the volume slider. mpv's volume is cubic and
/// a web player's is linear, so the same curve makes one position equally loud in both. A web
/// player cannot go above 1, so a boost plays at full volume.
pub fn linear_gain(volume: i32, is_muted: bool) -> f64 {
    if is_muted {
        return 0.0;
    }
    (f64::from(volume.clamp(0, 100)) / 100.0).powi(3)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn after(start: Instant, ms: u64) -> Instant {
        start + Duration::from_millis(ms)
    }

    fn playing(service: WebService) -> (WebSession, Instant) {
        let start = Instant::now();
        let mut session = WebSession::new(service);
        session.opened(200_000, false);
        assert!(session.report(0, 200_000, true, start));
        (session, start)
    }

    #[test]
    fn the_clock_waits_for_sound() {
        let start = Instant::now();
        let mut session = WebSession::new(WebService::AppleMusic);
        session.opened(200_000, false);
        let state = session.state(after(start, 5_000));
        assert!(state.is_playing && state.has_media);
        assert_eq!((state.position, state.duration), (0, 200_000));
        assert!(session.report(100, 200_000, true, after(start, 5_000)));
        assert_eq!(session.state(after(start, 6_000)).position, 1_100);
        assert_eq!(session.state(after(start, 900_000)).position, 200_000);
    }

    #[test]
    fn a_report_a_little_behind_is_rounding_and_other_ones_are_jumps() {
        let (mut session, start) = playing(WebService::Spotify);
        assert!(session.report(1_000, 0, true, after(start, 1_900)));
        assert_eq!(session.state(after(start, 1_900)).position, 1_900);
        assert!(session.report(300, 0, true, after(start, 1_900)));
        assert_eq!(session.state(after(start, 1_900)).position, 300);
        assert!(session.report(9_000, 0, true, after(start, 1_900)));
        assert_eq!(session.state(after(start, 1_900)).position, 9_000);
        assert!(session.report(8_800, 0, false, after(start, 1_900)));
        assert_eq!(session.state(after(start, 5_000)).position, 8_800);
    }

    #[test]
    fn pausing_holds_the_clock_until_sound_returns() {
        let (mut session, start) = playing(WebService::AppleMusic);
        assert_eq!(session.toggle(after(start, 2_000)), Toggle::Pause);
        assert_eq!(session.state(after(start, 9_000)).position, 2_000);
        assert_eq!(session.toggle(after(start, 9_000)), Toggle::Play);
        let state = session.state(after(start, 9_500));
        assert!(state.is_playing);
        assert_eq!(state.position, 2_000);
    }

    #[test]
    fn the_clock_goes_as_fast_as_the_song() {
        let (mut session, start) = playing(WebService::AppleMusic);
        session.set_speed(150, after(start, 2_000));
        assert_eq!(session.state(after(start, 4_000)).position, 5_000);
        session.opened(200_000, false);
        assert!(session.report(0, 200_000, true, after(start, 4_000)));
        assert_eq!(session.state(after(start, 6_000)).position, 3_000);
        session.set_speed(100, after(start, 6_000));
        assert_eq!(session.state(after(start, 7_000)).position, 4_000);
    }

    #[test]
    fn seeking_stays_inside_the_song_and_keeps_the_clock_going() {
        let (mut session, start) = playing(WebService::AppleMusic);
        assert!(session.seek(500_000, start));
        assert_eq!(session.state(start).position, 200_000);
        assert!(session.seek(-5, start));
        assert_eq!(session.state(after(start, 10)).position, 10);
        session.close();
        assert!(!session.seek(5, start));
        assert_eq!(session.toggle(start), Toggle::Nothing);
        assert_eq!(session.state(start), WebState::default());
    }

    #[test]
    fn only_a_short_first_length_of_an_apple_song_is_a_preview() {
        let start = Instant::now();
        let mut session = WebSession::new(WebService::AppleMusic);
        session.opened(200_000, false);
        // Its length is not known at first.
        assert!(session.report(0, 0, true, start));
        assert!(!session.report(0, 30_000, true, start));
        assert!(!session.state(start).has_media);
        assert!(!session.ended());

        session.opened(200_000, false);
        assert!(!session.report(0, 90_000, true, start), "the longer kind");
        session.opened(95_000, false);
        assert!(session.report(0, 90_000, true, start), "a short song");
        session.opened(40_000, false);
        assert!(session.report(0, 30_000, true, start), "a shorter one");
        session.opened(200_000, false);
        assert!(session.report(0, 200_000, true, start));
        assert!(session.report(0, 30_000, true, start), "checked once");
        let mut spotify = WebSession::new(WebService::Spotify);
        spotify.opened(200_000, false);
        assert!(spotify.report(0, 30_000, true, start));
    }

    #[test]
    fn a_song_ends_once() {
        let (mut apple, start) = playing(WebService::AppleMusic);
        assert!(apple.ended());
        assert!(!apple.ended());
        let state = apple.state(start);
        assert!(state.has_media && !state.is_playing);
        assert_eq!(state.position, 200_000);
        let (mut spotify, start) = playing(WebService::Spotify);
        assert!(spotify.ended());
        assert!(!spotify.state(start).has_media);
    }

    #[test]
    fn a_station_goes_from_song_to_song_and_never_ends() {
        let start = Instant::now();
        let mut session = WebSession::new(WebService::AppleMusic);
        assert!(!session.next_song(100_000));
        session.opened(200_000, true);
        assert!(session.report(50_000, 200_000, true, start));
        assert!(!session.ended());
        assert!(session.next_song(180_000));
        let state = session.state(after(start, 700));
        assert_eq!((state.position, state.duration), (0, 180_000));
        assert!(state.is_station && state.is_playing);
        // Each song gets its own check.
        assert!(!session.report(0, 30_000, true, start));
        session.opened(200_000, false);
        assert!(!session.next_song(100_000), "a song is open");
    }

    #[test]
    fn a_breakdown_stops_what_was_open() {
        let (mut session, start) = playing(WebService::Spotify);
        assert!(session.failed(after(start, 3_000)));
        assert!(!session.failed(after(start, 3_000)));
        let state = session.state(after(start, 9_000));
        assert_eq!((state.is_playing, state.position), (false, 3_000));
        assert!(!session.ended());
    }

    #[test]
    #[allow(clippy::float_cmp)] // These are exact.
    fn the_gain_is_cubic_and_never_above_full() {
        assert_eq!(linear_gain(50, false), 0.125);
        assert_eq!(linear_gain(130, false), 1.0);
        assert_eq!(linear_gain(-4, false), 0.0);
        assert_eq!(linear_gain(80, true), 0.0);
    }
}
