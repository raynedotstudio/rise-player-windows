//! Plays Apple Music's songs with the system's own licensed player, without a browser. What is
//! played, and all that is asked of Apple, is up to `rise-core`; the sound stays encrypted until the
//! system plays it.

use std::path::Path;
use std::sync::Arc;

use rise_core::streaming::client::{DirectEvent, DirectOrder};

pub use sys::{utc_offset, IS_SUPPORTED};

/// Told what happens to the song with this number, on any thread.
pub type Tell = Arc<dyn Fn(u64, DirectEvent) + Send + Sync>;

/// The player. It takes memory from the first song until it is closed.
pub struct Direct(sys::Player);

impl std::fmt::Debug for Direct {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("Direct").finish_non_exhaustive()
    }
}

impl Direct {
    /// `folder` is where the system keeps what its protection needs. It is made when it is needed.
    pub fn new(folder: &Path, tell: Tell) -> Self {
        Self(sys::Player::new(folder, tell))
    }

    pub fn order(&self, order: &DirectOrder) {
        self.0.order(order);
    }
}

#[cfg(windows)]
#[path = "direct/windows.rs"]
mod sys;

#[cfg(not(windows))]
mod sys {
    use super::{DirectOrder, Path, Tell};

    pub const IS_SUPPORTED: bool = false;

    pub struct Player;

    impl Player {
        pub fn new(_folder: &Path, _tell: Tell) -> Self {
            Self
        }

        pub fn order(&self, _order: &DirectOrder) {}
    }

    pub fn utc_offset() -> Option<i32> {
        None
    }
}
