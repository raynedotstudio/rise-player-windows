//! The media keys, and what the system shows of the song that plays: Windows' media controls,
//! MPRIS on Linux, and Now Playing on macOS.

use serde::{Deserialize, Serialize};

#[cfg(target_os = "linux")]
#[path = "keys/linux.rs"]
mod sys;
#[cfg(target_os = "macos")]
#[path = "keys/macos.rs"]
mod sys;
#[cfg(windows)]
#[path = "keys/windows.rs"]
mod sys;

pub use sys::Keys;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum Command {
    Play,
    Pause,
    /// One key for both. The player knows which of them it is.
    Toggle,
    Stop,
    Next,
    Previous,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum State {
    Stopped,
    Paused,
    Playing,
}

#[derive(Debug, Clone, Default, PartialEq, Eq, Deserialize)]
#[serde(default)]
pub struct Song {
    pub title: String,
    pub artist: String,
    pub album: String,
}

type Tell = Box<dyn Fn(Command) + Send + Sync>;

#[cfg(all(test, windows))]
mod tests {
    use super::*;

    #[test]
    fn a_song_can_be_shown() {
        // Computers that only run tests can be without media controls.
        let keys = match Keys::open(Box::new(|_| {})) {
            Ok(keys) => keys,
            Err(problem) => return println!("There are no media controls here: {problem}"),
        };
        keys.show(State::Playing).expect("shown");
        let song = Song {
            title: "One".to_owned(),
            ..Song::default()
        };
        keys.describe(&song, &[1, 2, 3]).expect("described");
        keys.describe(&song, &[]).expect("described");
    }
}
