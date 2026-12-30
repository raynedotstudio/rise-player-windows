//! Playback rules that every platform shares: the queue, repeat/shuffle behaviour and the session
//! rules around them (track end, preload, resume and recently played).
//! The engine itself (libmpv) lives in the `rise-mpv` crate.

pub mod actions;
pub mod chapters;
pub mod conductor;
pub mod edits;
pub mod elsewhere;
pub mod equaliser;
pub mod filters;
pub(crate) mod gathering;
pub mod loudness;
pub mod midi;
pub mod opening;
pub mod options;
pub mod pace;
pub mod playing;
pub mod plugins;
pub mod pulse;
pub mod queue;
pub mod session;
pub mod smart;
pub mod sound_font;
pub mod sphere;
pub mod taste;
pub mod transport;
pub mod upcoming;
pub mod wav;
pub mod web;

pub use gathering::Gathered;
pub use queue::{PlaybackQueue, QueueSnapshot};
pub use session::{RecentEntry, RecentItem, RecentList, ResumeStart, ResumeUpdate, TrackEndAction};

use serde::{Deserialize, Serialize};

#[repr(u8)]
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum RepeatMode {
    #[default]
    Off = 0,
    All = 1,
    One = 2,
}

impl RepeatMode {
    /// The mode the repeat button moves to: Off goes to All when there is more than one track to
    /// repeat, otherwise straight to One; All goes to One; One turns repeat off.
    pub fn next(self, queue_has_multiple: bool) -> Self {
        match self {
            Self::Off if queue_has_multiple => Self::All,
            Self::Off | Self::All => Self::One,
            Self::One => Self::Off,
        }
    }

    pub fn from_u8(value: u8) -> Option<Self> {
        match value {
            0 => Some(Self::Off),
            1 => Some(Self::All),
            2 => Some(Self::One),
            _ => None,
        }
    }
}

#[cfg(test)]
mod tests {
    use super::RepeatMode;

    #[test]
    fn repeat_cycles_skip_all_for_a_single_track() {
        assert_eq!(RepeatMode::Off.next(true), RepeatMode::All);
        assert_eq!(RepeatMode::Off.next(false), RepeatMode::One);
        assert_eq!(RepeatMode::All.next(true), RepeatMode::One);
        assert_eq!(RepeatMode::One.next(true), RepeatMode::Off);
        assert_eq!(RepeatMode::from_u8(3), None);
    }
}
