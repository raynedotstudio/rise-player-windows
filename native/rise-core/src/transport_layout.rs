#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
#[repr(u8)]
pub enum TransportSection {
    Left = 0,
    Center = 1,
    Right = 2,
    Overflow = 3,
}

impl TransportSection {
    pub fn from_name(name: &str) -> Option<Self> {
        match name {
            "Left" => Some(Self::Left),
            "Center" => Some(Self::Center),
            "Right" => Some(Self::Right),
            "Overflow" => Some(Self::Overflow),
            _ => None,
        }
    }

    pub fn as_str(self) -> &'static str {
        match self {
            Self::Left => "Left",
            Self::Center => "Center",
            Self::Right => "Right",
            Self::Overflow => "Overflow",
        }
    }
}

pub mod controls {
    pub const NONE: u32 = 0;
    pub const PLAY: u32 = 1 << 0;
    pub const PREVIOUS: u32 = 1 << 1;
    pub const NEXT: u32 = 1 << 2;
    pub const TIME: u32 = 1 << 3;
    pub const MUTE: u32 = 1 << 4;
    pub const VOLUME: u32 = 1 << 5;
    pub const REPEAT: u32 = 1 << 6;
    pub const TRACKS: u32 = 1 << 7;
    pub const FIT: u32 = 1 << 8;
    pub const FULL_SCREEN: u32 = 1 << 9;
    pub const SKIP_BACK: u32 = 1 << 10;
    pub const SKIP_FORWARD: u32 = 1 << 11;
    pub const SHUFFLE: u32 = 1 << 12;
    pub const QUEUE: u32 = 1 << 13;
    pub const LYRICS: u32 = 1 << 14;
    pub const CHAPTERS: u32 = 1 << 15;
    pub const SETTINGS: u32 = 1 << 16;
    pub const SPEED: u32 = 1 << 17;
    pub const SHARE: u32 = 1 << 18;
    pub const CAST: u32 = 1 << 19;
    pub const OPEN: u32 = 1 << 20;
    pub const OPEN_FILE_LOCATION: u32 = 1 << 21;
}

pub const MOVABLE_CONTROLS: &[u32] = &[
    controls::PLAY,
    controls::SKIP_BACK,
    controls::PREVIOUS,
    controls::NEXT,
    controls::SKIP_FORWARD,
    controls::CHAPTERS,
    controls::TIME,
    controls::VOLUME,
    controls::TRACKS,
    controls::LYRICS,
    controls::QUEUE,
    controls::FIT,
    controls::FULL_SCREEN,
    controls::SETTINGS,
    controls::SPEED,
    controls::SHARE,
    controls::CAST,
    controls::OPEN,
    controls::OPEN_FILE_LOCATION,
    controls::SHUFFLE,
    controls::REPEAT,
];

fn control_name(c: u32) -> Option<&'static str> {
    Some(match c {
        controls::PLAY => "Play",
        controls::PREVIOUS => "Previous",
        controls::NEXT => "Next",
        controls::TIME => "Time",
        controls::MUTE => "Mute",
        controls::VOLUME => "Volume",
        controls::REPEAT => "Repeat",
        controls::TRACKS => "Tracks",
        controls::FIT => "Fit",
        controls::FULL_SCREEN => "FullScreen",
        controls::SKIP_BACK => "SkipBack",
        controls::SKIP_FORWARD => "SkipForward",
        controls::SHUFFLE => "Shuffle",
        controls::QUEUE => "Queue",
        controls::LYRICS => "Lyrics",
        controls::CHAPTERS => "Chapters",
        controls::SETTINGS => "Settings",
        controls::SPEED => "Speed",
        controls::SHARE => "Share",
        controls::CAST => "Cast",
        controls::OPEN => "Open",
        controls::OPEN_FILE_LOCATION => "OpenFileLocation",
        _ => return None,
    })
}

fn control_from_name(name: &str) -> Option<u32> {
    Some(match name {
        "Play" => controls::PLAY,
        "Previous" => controls::PREVIOUS,
        "Next" => controls::NEXT,
        "Time" => controls::TIME,
        "Mute" => controls::MUTE,
        "Volume" => controls::VOLUME,
        "Repeat" => controls::REPEAT,
        "Tracks" => controls::TRACKS,
        "Fit" => controls::FIT,
        "FullScreen" => controls::FULL_SCREEN,
        "SkipBack" => controls::SKIP_BACK,
        "SkipForward" => controls::SKIP_FORWARD,
        "Shuffle" => controls::SHUFFLE,
        "Queue" => controls::QUEUE,
        "Lyrics" => controls::LYRICS,
        "Chapters" => controls::CHAPTERS,
        "Settings" => controls::SETTINGS,
        "Speed" => controls::SPEED,
        "Share" => controls::SHARE,
        "Cast" => controls::CAST,
        "Open" => controls::OPEN,
        "OpenFileLocation" => controls::OPEN_FILE_LOCATION,
        _ => return None,
    })
}

pub struct TransportLayoutModel {
    sections: [Vec<u32>; 4],
}

impl TransportLayoutModel {
    pub fn empty() -> Self {
        Self {
            sections: [Vec::new(), Vec::new(), Vec::new(), Vec::new()],
        }
    }

    pub fn default_layout() -> Self {
        let mut model = Self::empty();
        for &c in MOVABLE_CONTROLS {
            model.sections[Self::default_section(c) as usize].push(c);
        }
        model
    }

    pub fn items(&self, section: TransportSection) -> &[u32] {
        &self.sections[section as usize]
    }

    pub fn move_control(&mut self, control: u32, target: TransportSection, index: usize) {
        if !MOVABLE_CONTROLS.contains(&control) {
            return;
        }
        for s in &mut self.sections {
            s.retain(|&c| c != control);
        }
        let list = &mut self.sections[target as usize];
        let pos = index.min(list.len());
        list.insert(pos, control);
    }

    pub fn serialize(&self) -> String {
        [
            TransportSection::Left,
            TransportSection::Center,
            TransportSection::Right,
            TransportSection::Overflow,
        ]
        .iter()
        .map(|&sec| {
            let names: Vec<&str> = self.sections[sec as usize]
                .iter()
                .filter_map(|&c| control_name(c))
                .collect();
            format!("{}:{}", sec.as_str(), names.join(","))
        })
        .collect::<Vec<_>>()
        .join("|")
    }

    pub fn parse(text: &str) -> Self {
        let mut model = Self::empty();
        let mut placed: u32 = 0;
        for part in text.split('|').filter(|s| !s.is_empty()) {
            let Some((sec_name, list_str)) = part.split_once(':') else {
                continue;
            };
            let Some(sec) = TransportSection::from_name(sec_name) else {
                continue;
            };
            for name in list_str.split(',').filter(|s| !s.is_empty()) {
                let Some(ctrl) = control_from_name(name) else {
                    continue;
                };
                if !MOVABLE_CONTROLS.contains(&ctrl) || (placed & ctrl) != 0 {
                    continue;
                }
                placed |= ctrl;
                model.sections[sec as usize].push(ctrl);
            }
        }
        for &ctrl in MOVABLE_CONTROLS {
            if (placed & ctrl) == 0 {
                model.sections[Self::default_section(ctrl) as usize].push(ctrl);
            }
        }
        model
    }

    fn default_section(c: u32) -> TransportSection {
        match c {
            controls::VOLUME
            | controls::TRACKS
            | controls::LYRICS
            | controls::QUEUE
            | controls::FIT
            | controls::FULL_SCREEN
            | controls::SETTINGS
            | controls::SHUFFLE
            | controls::REPEAT => TransportSection::Right,
            controls::SPEED
            | controls::SHARE
            | controls::CAST
            | controls::OPEN
            | controls::OPEN_FILE_LOCATION => TransportSection::Overflow,
            _ => TransportSection::Left,
        }
    }
}

const COLUMN_GAP: f64 = 16.0;
const ITEM_SPACING: f64 = 4.0;
const DEFAULT_CONTROL_WIDTH: f64 = 44.0;

const OVERFLOW_ORDER: &[u32] = &[
    controls::QUEUE,
    controls::LYRICS,
    controls::TRACKS,
    controls::CHAPTERS,
    controls::FIT,
    controls::SKIP_BACK,
    controls::SKIP_FORWARD,
    controls::VOLUME,
    controls::TIME,
    controls::FULL_SCREEN,
    controls::SETTINGS,
];

const ALWAYS_CONTROLS: u32 = controls::PLAY | controls::PREVIOUS | controls::NEXT;
const SHUFFLE_AND_REPEAT: u32 = controls::REPEAT | controls::SHUFFLE;

pub fn bar_controls(layout: &TransportLayoutModel, shuffle_repeat_in_queue: bool) -> u32 {
    let mut result = controls::NONE;
    for sec in [TransportSection::Left, TransportSection::Center, TransportSection::Right] {
        for &c in layout.items(sec) {
            result |= c;
        }
    }
    if shuffle_repeat_in_queue {
        result & !SHUFFLE_AND_REPEAT
    } else {
        result
    }
}

pub fn overflow_only(layout: &TransportLayoutModel) -> u32 {
    let mut result = controls::NONE;
    for &c in layout.items(TransportSection::Overflow) {
        result |= c;
    }
    result
}

#[inline]
pub fn visible_controls(bar: u32, available: u32, in_queue_header: u32) -> u32 {
    (bar | in_queue_header) & available
}

pub fn calculate_transport_controls(
    available_width: f64,
    widths: &[(u32, f64)],
    fixed_right_width: f64,
    video: bool,
    layout: &TransportLayoutModel,
    time_on_seek_bar: bool,
    shuffle_repeat_in_queue: bool,
) -> u32 {
    let mut ctrls = ALWAYS_CONTROLS
        | controls::VOLUME
        | controls::QUEUE
        | controls::FULL_SCREEN
        | controls::SETTINGS;
    if shuffle_repeat_in_queue {
        ctrls |= SHUFFLE_AND_REPEAT;
    }
    if !time_on_seek_bar {
        ctrls |= controls::TIME;
    }
    ctrls |= if video {
        controls::TRACKS
            | controls::CHAPTERS
            | controls::SKIP_BACK
            | controls::SKIP_FORWARD
            | controls::FIT
    } else {
        controls::LYRICS
    };
    ctrls |= bar_controls(layout, shuffle_repeat_in_queue);
    ctrls &= !overflow_only(layout);

    while !fits(ctrls, available_width, widths, fixed_right_width, layout) {
        if !try_drop_next(&mut ctrls) {
            break;
        }
    }
    ctrls
}

fn width_of(control: u32, widths: &[(u32, f64)]) -> f64 {
    for &(c, w) in widths {
        if c == control {
            return w;
        }
    }
    DEFAULT_CONTROL_WIDTH
}

fn section_width(
    ctrls: u32,
    widths: &[(u32, f64)],
    layout: &TransportLayoutModel,
    section: TransportSection,
) -> f64 {
    let mut total = 0.0;
    for &c in layout.items(section) {
        if (ctrls & c) != 0 {
            total += width_of(c, widths) + ITEM_SPACING;
        }
    }
    total
}

fn fits(
    ctrls: u32,
    available_width: f64,
    widths: &[(u32, f64)],
    fixed_right_width: f64,
    layout: &TransportLayoutModel,
) -> bool {
    let left = section_width(ctrls, widths, layout, TransportSection::Left);
    let center = section_width(ctrls, widths, layout, TransportSection::Center);
    let right = section_width(ctrls, widths, layout, TransportSection::Right) + fixed_right_width;
    2.0 * left.max(right) + center + 2.0 * COLUMN_GAP <= available_width
}

fn try_drop_next(ctrls: &mut u32) -> bool {
    for &c in OVERFLOW_ORDER {
        if (*ctrls & c) != 0 {
            *ctrls &= !c;
            return true;
        }
    }
    false
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn serializes_and_parses_with_recovery() {
        let mut model = TransportLayoutModel::default_layout();
        model.move_control(controls::SPEED, TransportSection::Center, 0);
        let serialized = model.serialize();
        let reparsed = TransportLayoutModel::parse(&serialized);
        assert_eq!(reparsed.items(TransportSection::Center), &[controls::SPEED]);

        // Damaged input recovers missing controls into defaults.
        let recovered = TransportLayoutModel::parse("Left:Play,Unknown|BadSection:Play");
        assert!(recovered.items(TransportSection::Left).contains(&controls::PLAY));
        assert!(recovered.items(TransportSection::Right).contains(&controls::VOLUME));
    }

    #[test]
    fn drops_overflow_controls_when_narrow() {
        let model = TransportLayoutModel::default_layout();
        let wide = calculate_transport_controls(1600.0, &[], 0.0, true, &model, false, false);
        assert_ne!(wide & controls::QUEUE, 0);
        let narrow = calculate_transport_controls(220.0, &[], 0.0, true, &model, false, false);
        assert_eq!(narrow & controls::QUEUE, 0);
        assert_ne!(narrow & controls::PLAY, 0);
    }
}
