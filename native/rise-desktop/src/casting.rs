//! Playing on another device: what Windows can cast to, and on Linux and macOS the televisions and
//! speakers of the network that take DLNA.

use serde::Serialize;
use std::path::Path;

// Windows runs the tests of it too, which need no device.
#[cfg(any(unix, test))]
#[path = "casting/dlna.rs"]
#[cfg_attr(windows, allow(dead_code))]
mod dlna;
#[cfg(windows)]
#[path = "casting/windows.rs"]
mod windows;

#[cfg(unix)]
use dlna as sys;
#[cfg(windows)]
use windows as sys;

pub use sys::{cast, stop, Look};

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Device {
    pub id: String,
    pub name: String,
}

/// What has been found so far.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Seen {
    pub devices: Vec<Device>,
    pub is_looking: bool,
}

/// Why nothing was cast.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase", tag = "problem", content = "detail")]
pub enum Problem {
    /// The device is not there any more.
    Gone,
    /// The device did not take it.
    Refused(String),
}

type Tell = Box<dyn Fn(&Seen) + Send + Sync>;

/// Only files and plain web addresses can be given to another device.
pub fn can_cast(path: &str) -> bool {
    let is_web = path.split_once("://").is_some_and(|(scheme, rest)| {
        (scheme.eq_ignore_ascii_case("http") || scheme.eq_ignore_ascii_case("https"))
            && !rest.is_empty()
    });
    is_web || Path::new(path).is_absolute()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_files_and_the_web_can_be_cast() {
        let file = if cfg!(windows) { r"C:\a.mp3" } else { "/a.mp3" };
        assert!(can_cast(file));
        assert!(can_cast("https://example.com/a.mp3"));
        for other in [
            "",
            " ",
            "spotify:track:1",
            "a.mp3",
            "cdda://D:/1",
            "http://",
        ] {
            assert!(!can_cast(other), "{other}");
        }
    }

    #[test]
    fn looking_can_end_at_once() {
        // Whether anything is found depends on where this runs.
        if let Ok(look) = Look::start(Box::new(|_| {})) {
            drop(look);
        }
        assert_eq!(stop(), None);
    }
}
