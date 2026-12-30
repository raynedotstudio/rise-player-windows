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
    ("Quality", Section::Right),
    ("Tracks", Section::Right),
    ("Lyrics", Section::Right),
    ("Queue", Section::Right),
    ("Fit", Section::Right),
    ("CompactOverlay", Section::Right),
    ("FullScreen", Section::Right),
    ("Customise", Section::Right),
    ("Speed", Section::Overflow),
    ("Share", Section::Overflow),
    ("Open", Section::Overflow),
    ("OpenFileLocation", Section::Overflow),
    ("Settings", Section::Overflow),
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

    /// The layout as [`parse`](Self::parse) reads it.
    pub fn text(&self) -> String {
        SECTIONS
            .iter()
            .map(|(section, name)| format!("{name}:{}", self.controls(*section).join(",")))
            .collect::<Vec<_>>()
            .join("|")
    }

    /// Moves a control to a section. `place` counts the controls there that are not `hidden`, nor
    /// the one moving; those that are hidden keep their places. An unknown control moves nothing.
    pub fn place(&mut self, control: &str, target: Section, place: usize, hidden: &[String]) {
        let Some((control, _)) = CONTROLS.iter().find(|(own, _)| *own == control) else {
            return;
        };
        for (section, _) in SECTIONS {
            self.section(section).retain(|own| own != control);
        }
        let controls = self.section(target);
        let index = controls
            .iter()
            .enumerate()
            .filter(|(_, own)| !hidden.iter().any(|name| name == *own))
            .nth(place)
            .map_or(controls.len(), |(index, _)| index);
        controls.insert(index, control);
    }

    fn controls(&self, section: Section) -> &[&'static str] {
        match section {
            Section::Left => &self.left,
            Section::Center => &self.center,
            Section::Right => &self.right,
            Section::Overflow => &self.overflow,
        }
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
    use super::{Section, TransportLayout};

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

    #[test]
    fn a_layout_is_read_back_as_it_was_written() {
        let mut layout = TransportLayout::parse("");
        layout.place("Volume", Section::Overflow, 0, &[]);
        layout.place("Time", Section::Center, 9, &[]);
        assert_eq!(layout.overflow[0], "Volume");
        assert_eq!(layout.center, ["Time"]);
        assert!(!layout.right.contains(&"Volume"));
        assert_eq!(TransportLayout::parse(&layout.text()), layout);
    }

    #[test]
    fn a_place_counts_only_the_controls_that_are_shown() {
        let hidden = ["Time".to_owned()];
        let placed = |control: &str, place| {
            let mut layout = TransportLayout::parse("Left:Time,Play,Next,Previous");
            layout.place(control, Section::Left, place, &hidden);
            layout.left[..5].to_vec()
        };
        assert_eq!(
            placed("Volume", 0),
            ["Time", "Volume", "Play", "Next", "Previous"]
        );
        assert_eq!(
            placed("Volume", 1),
            ["Time", "Play", "Volume", "Next", "Previous"]
        );
        // Play is the one moving, so the second place is after Next.
        assert_eq!(placed("Play", 1)[..3], ["Time", "Next", "Play"]);
        assert_eq!(placed("Play", 0)[..3], ["Time", "Play", "Next"]);
        assert_eq!(placed("Nope", 0)[..3], ["Time", "Play", "Next"]);
    }
}
