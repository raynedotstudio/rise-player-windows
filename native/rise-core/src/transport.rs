//! Which playback controls sit in which part of the now-playing bar, and in what order.

use serde::{Deserialize, Serialize};

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub enum Section {
    Left,
    Center,
    Right,
    Overflow,
}

const SECTIONS: [(Section, &str); 4] = [
    (Section::Left, "Left"),
    (Section::Center, "Center"),
    (Section::Right, "Right"),
    (Section::Overflow, "Overflow"),
];

/// Every control the user can move, in default order, with the section it starts in.
const CONTROLS: &[(&str, Section)] = &[
    ("Play", Section::Left),
    ("SkipBack", Section::Left),
    ("Previous", Section::Left),
    ("Next", Section::Left),
    ("SkipForward", Section::Left),
    ("Chapters", Section::Left),
    ("Time", Section::Left),
    ("Volume", Section::Right),
    ("Tracks", Section::Right),
    ("Lyrics", Section::Right),
    ("Queue", Section::Right),
    ("Fit", Section::Right),
    ("FullScreen", Section::Right),
    ("Settings", Section::Right),
    ("Speed", Section::Overflow),
    ("Share", Section::Overflow),
    ("Cast", Section::Overflow),
    ("Open", Section::Overflow),
    ("OpenFileLocation", Section::Overflow),
    ("Shuffle", Section::Right),
    ("Repeat", Section::Right),
];

/// The controls of each section, in order.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
pub struct TransportLayout {
    pub left: Vec<&'static str>,
    pub center: Vec<&'static str>,
    pub right: Vec<&'static str>,
    pub overflow: Vec<&'static str>,
}

impl TransportLayout {
    /// Reads a stored layout: `Left:Play,Next|Center:|Right:Volume`. Unknown or repeated names are
    /// dropped, and any control left out is placed in its default section.
    pub fn parse(text: &str) -> Self {
        let mut layout = Self::default();
        let mut placed: Vec<&str> = Vec::new();
        for part in text.split('|') {
            let Some((name, controls)) = part.split_once(':') else {
                continue;
            };
            let Some((section, _)) = SECTIONS.iter().find(|(_, own)| *own == name.trim()) else {
                continue;
            };
            for name in controls.split(',') {
                let Some((control, _)) = CONTROLS.iter().find(|(own, _)| *own == name.trim())
                else {
                    continue;
                };
                if !placed.contains(control) {
                    placed.push(control);
                    layout.section(*section).push(control);
                }
            }
        }
        for (control, section) in CONTROLS {
            if !placed.contains(control) {
                layout.section(*section).push(control);
            }
        }
        layout
    }

    fn section(&mut self, section: Section) -> &mut Vec<&'static str> {
        match section {
            Section::Left => &mut self.left,
            Section::Center => &mut self.center,
            Section::Right => &mut self.right,
            Section::Overflow => &mut self.overflow,
        }
    }
}

#[cfg(test)]
mod tests {
    use super::TransportLayout;

    #[test]
    fn damaged_text_keeps_every_control_once() {
        let layout =
            TransportLayout::parse("Right:Play,Nope,Play|Center:Play,Next|Nowhere:Queue|Left");
        assert_eq!(layout.right[0], "Play");
        assert_eq!(layout.center, ["Next"]);
        let count =
            layout.left.len() + layout.center.len() + layout.right.len() + layout.overflow.len();
        assert_eq!(count, super::CONTROLS.len());
        assert_eq!(TransportLayout::parse("").overflow[0], "Speed");
    }
}
