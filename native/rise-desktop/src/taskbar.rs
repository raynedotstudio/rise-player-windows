//! The buttons that Windows shows under the small picture of the window when the mouse is over the
//! app on the taskbar. Linux and macOS have their buttons with the media keys (see [`crate::keys`]).

#[cfg(windows)]
#[path = "taskbar/windows.rs"]
mod sys;

use serde::Deserialize;

use crate::keys::Command;

/// What the buttons are called, in the language of the app.
#[derive(Debug, Clone, Default, PartialEq, Eq, Deserialize)]
pub struct Labels {
    pub previous: String,
    pub play: String,
    pub pause: String,
    pub next: String,
}

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Playing {
    pub is_playing: bool,
    pub has_media: bool,
}

/// The buttons, by the numbers Windows is given.
#[cfg_attr(not(windows), allow(dead_code))]
const PREVIOUS: u32 = 1;
#[cfg_attr(not(windows), allow(dead_code))]
const MIDDLE: u32 = 2;
#[cfg_attr(not(windows), allow(dead_code))]
const NEXT: u32 = 3;

#[cfg_attr(not(windows), allow(dead_code))]
#[derive(Debug, PartialEq, Eq)]
struct Button<'a> {
    id: u32,
    label: &'a str,
    /// In the font of Windows' own symbols.
    symbol: char,
}

#[cfg_attr(not(windows), allow(dead_code))]
fn buttons(labels: &Labels, is_playing: bool) -> [Button<'_>; 3] {
    let button = |id, label, symbol| Button { id, label, symbol };
    let middle = if is_playing {
        button(MIDDLE, &*labels.pause, '\u{E769}')
    } else {
        button(MIDDLE, &*labels.play, '\u{E768}')
    };
    [
        button(PREVIOUS, &*labels.previous, '\u{E892}'),
        middle,
        button(NEXT, &*labels.next, '\u{E893}'),
    ]
}

/// What a press of a button asks for.
#[cfg_attr(not(windows), allow(dead_code))]
fn command_of(id: u32, is_playing: bool) -> Option<Command> {
    match id {
        PREVIOUS => Some(Command::Previous),
        MIDDLE if is_playing => Some(Command::Pause),
        MIDDLE => Some(Command::Play),
        NEXT => Some(Command::Next),
        _ => None,
    }
}

/// Gives a window its buttons, which are first seen once there is something to play. `pressed` is told
/// on the thread of the window, which has to be the one that calls this and what follows.
#[cfg(windows)]
pub fn open(window: isize, labels: Labels, pressed: Box<dyn Fn(Command)>) -> Result<(), String> {
    sys::open(window, labels, pressed).map_err(|error| crate::said(&error))
}

#[cfg(not(windows))]
#[allow(clippy::needless_pass_by_value)] // As on Windows.
pub fn open(_: isize, _: Labels, _: Box<dyn Fn(Command)>) -> Result<(), String> {
    Ok(())
}

pub fn show(window: isize, playing: Playing) {
    #[cfg(windows)]
    sys::show(window, playing);
    #[cfg(not(windows))]
    let _ = (window, playing);
}

pub fn close(window: isize) {
    #[cfg(windows)]
    sys::close(window);
    #[cfg(not(windows))]
    let _ = window;
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_middle_button_does_the_other_thing() {
        let labels = Labels {
            previous: "Back".into(),
            play: "Play".into(),
            pause: "Pause".into(),
            next: "On".into(),
        };
        let said = |is_playing| buttons(&labels, is_playing).map(|button| button.label);
        assert_eq!(said(true), ["Back", "Pause", "On"]);
        assert_eq!(said(false), ["Back", "Play", "On"]);
        let ids = buttons(&labels, true).map(|button| button.id);
        let pressed = |is_playing| ids.map(|id| command_of(id, is_playing));
        let (back, on) = (Some(Command::Previous), Some(Command::Next));
        assert_eq!(pressed(true), [back, Some(Command::Pause), on]);
        assert_eq!(pressed(false), [back, Some(Command::Play), on]);
        assert_eq!(command_of(9, true), None);
    }
}
