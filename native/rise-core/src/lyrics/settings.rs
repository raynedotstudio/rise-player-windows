//! What the listener chose for lyrics, kept in a file of its own.

use std::path::Path;

use serde::{Deserialize, Serialize};
use serde_json::{Map, Value};

use super::services::Service;
use super::Sheet;
use crate::error::{CoreError, CoreResult};
use crate::files::write_whole;
use crate::text::is_blank;

const FILE: &str = "settings.json";
const FONT_SIZE: (f64, f64) = (12.0, 48.0);
const LINE_SPACING: (f64, f64) = (0.0, 24.0);
const MOST_SYNC_OFFSET_MS: i32 = 2_000;
const USUAL_WEIGHT: u16 = 700;

/// Those that change which lyrics or people there are, and not only how they look.
const FOR_WHAT_IS_SHOWN: [&str; 6] = [
    "internetFallback",
    "internetUntimed",
    "unison",
    "lrcmux",
    "lrclib",
    "showCredits",
];

const WEIGHTS: [(u16, &str); 11] = [
    (100, "Thin"),
    (200, "ExtraLight"),
    (300, "Light"),
    (350, "SemiLight"),
    (400, "Normal"),
    (500, "Medium"),
    (600, "SemiBold"),
    (700, "Bold"),
    (800, "ExtraBold"),
    (900, "Black"),
    (950, "ExtraBlack"),
];

/// The name of a font's weight, or its number when it has none.
pub fn weight_name(weight: u16) -> String {
    let known = WEIGHTS.iter().find(|(value, _)| *value == weight);
    known.map_or_else(|| weight.to_string(), |(_, name)| (*name).to_owned())
}

fn weight_of(name: &str) -> Option<u16> {
    let known = WEIGHTS
        .iter()
        .find(|(_, known)| known.eq_ignore_ascii_case(name));
    let number = || name.trim().parse().ok();
    let weight: Option<u16> = known.map(|(weight, _)| *weight).or_else(number);
    weight.filter(|weight| (100..=999).contains(weight))
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
#[allow(clippy::struct_excessive_bools)] // Each is a switch of the listener's.
pub struct Settings {
    /// Asks the services when a song comes without lyrics.
    pub internet_fallback: bool,
    /// Also when it only comes with lyrics that have no times.
    pub internet_untimed: bool,
    pub unison: bool,
    pub lrcmux: bool,
    pub lrclib: bool,
    /// Writes the lyrics found into the song's file.
    pub embed: bool,
    /// Blank for the player's own.
    pub font_family: String,
    pub font_size: f64,
    pub font_weight: String,
    pub text_alignment: String,
    pub line_spacing: f64,
    pub word_sync: bool,
    pub fade_inactive_lines: bool,
    pub show_credits: bool,
    pub sync_offset_ms: i32,
}

impl Default for Settings {
    fn default() -> Self {
        Self {
            internet_fallback: true,
            internet_untimed: true,
            unison: true,
            lrcmux: true,
            lrclib: true,
            embed: false,
            font_family: String::new(),
            font_size: 24.0,
            font_weight: weight_name(USUAL_WEIGHT),
            text_alignment: "Left".to_owned(),
            line_spacing: 6.0,
            word_sync: true,
            fade_inactive_lines: true,
            show_credits: true,
            sync_offset_ms: 0,
        }
    }
}

/// Changes the first letter of each member's name: in the file they start with a capital.
fn renamed(members: Map<String, Value>, first: fn(&str) -> String) -> Map<String, Value> {
    let members = members.into_iter().filter(|(name, _)| name.is_ascii());
    members
        .map(|(name, value)| {
            let end = name.len().min(1);
            (first(&name[..end]) + &name[end..], value)
        })
        .collect()
}

impl Settings {
    fn members(&self) -> Map<String, Value> {
        match serde_json::to_value(self) {
            Ok(Value::Object(members)) => members,
            _ => Map::new(),
        }
    }

    /// Takes the members it knows, of the kind it has them, and leaves the others as they are.
    fn with(&self, changes: Map<String, Value>) -> Self {
        let mut members = self.members();
        for (name, value) in changes {
            let Some(known) = members.get_mut(&name) else {
                continue;
            };
            if std::mem::discriminant(known) == std::mem::discriminant(&value) {
                *known = value;
            }
            if name == "syncOffsetMs" {
                // A slider gives parts of one too.
                #[allow(clippy::cast_possible_truncation)] // Held to what fits.
                let whole = known.as_f64().unwrap_or(0.0).round_ties_even() as i32;
                *known = whole.into();
            }
        }
        let mut new: Self =
            serde_json::from_value(Value::Object(members)).unwrap_or_else(|_| self.clone());
        let within = |value: f64, (least, most): (f64, f64)| value.clamp(least, most);
        new.font_size = within(new.font_size, FONT_SIZE);
        new.line_spacing = within(new.line_spacing, LINE_SPACING);
        new.sync_offset_ms = new
            .sync_offset_ms
            .clamp(-MOST_SYNC_OFFSET_MS, MOST_SYNC_OFFSET_MS);
        if weight_of(&new.font_weight).is_none() {
            new.font_weight = weight_name(USUAL_WEIGHT);
        }
        if !["Left", "Center", "Right"].contains(&new.text_alignment.as_str()) {
            new.text_alignment = Self::default().text_alignment;
        }
        new
    }

    /// Those kept in a folder. What cannot be read is as usual.
    pub fn read(folder: &Path) -> Self {
        let kept = std::fs::read(folder.join(FILE)).ok();
        let kept = kept.and_then(|text| {
            let text = text.strip_prefix(b"\xEF\xBB\xBF").unwrap_or(&text);
            serde_json::from_slice(text).ok()
        });
        Self::default().with(renamed(kept.unwrap_or_default(), str::to_ascii_lowercase))
    }

    pub fn save(&self, folder: &Path) -> CoreResult<()> {
        let path = folder.join(FILE);
        let members = renamed(self.members(), str::to_ascii_uppercase);
        let text = serde_json::to_vec_pretty(&members)
            .map_err(|e| CoreError::parse("lyrics settings", &e))?;
        write_whole(&path, &text).map_err(|e| CoreError::io(path, e))
    }

    /// Changes some, and says whether the lyrics have to be looked for again.
    pub fn change(&mut self, changes: Map<String, Value>) -> bool {
        let new = self.with(changes);
        let (now, was) = (new.members(), self.members());
        *self = new;
        FOR_WHAT_IS_SHOWN
            .iter()
            .any(|name| now.get(*name) != was.get(*name))
    }

    /// The weight of the letters, from 100 to 999.
    pub fn weight(&self) -> u16 {
        weight_of(&self.font_weight).unwrap_or(USUAL_WEIGHT)
    }

    /// The services to ask.
    pub fn services(&self) -> Vec<Service> {
        let all = [
            (self.unison, Service::Unison),
            (self.lrcmux, Service::Lrcmux),
            (self.lrclib, Service::Lrclib),
        ];
        let wanted = all.into_iter().filter(|(is_on, _)| *is_on);
        wanted.map(|(_, service)| service).collect()
    }

    /// Whether to look further for a song that came with this `sheet`. Words without times are
    /// then replaced.
    pub fn wants_more_than(&self, sheet: &Sheet, title: &str) -> bool {
        let lacks = sheet.rows.is_empty() || (self.internet_untimed && !sheet.is_timed);
        lacks && self.internet_fallback && !is_blank(title)
    }
}

#[cfg(test)]
mod tests {
    use serde_json::json;

    use super::*;
    use crate::lyrics::parse_lrc;

    fn changes(value: Value) -> Map<String, Value> {
        match value {
            Value::Object(members) => members,
            _ => Map::new(),
        }
    }

    #[test]
    fn what_is_kept_is_read_back() {
        let folder =
            std::env::temp_dir().join(format!("rise_lyrics_settings_{}", std::process::id()));
        std::fs::create_dir_all(&folder).expect("folder");
        assert_eq!(Settings::read(&folder), Settings::default());
        // As released versions wrote it.
        let kept = r#"{ "Unison": false, "FontSize": 90, "FontWeight": "Odd", "SyncOffsetMs": -150, "Extra": 1 }"#;
        std::fs::write(folder.join(FILE), kept).expect("written");
        let settings = Settings::read(&folder);
        assert!(!settings.unison && settings.lrclib);
        assert_eq!((settings.font_size, settings.sync_offset_ms), (48.0, -150));
        assert_eq!(settings.weight(), 700);
        settings.save(&folder).expect("saved");
        assert_eq!(Settings::read(&folder), settings);
        let text = std::fs::read_to_string(folder.join(FILE)).expect("read");
        assert!(text.contains("\"FontSize\": 48"), "{text}");
        std::fs::write(folder.join(FILE), "{").expect("written");
        assert_eq!(Settings::read(&folder), Settings::default());
        let _ = std::fs::remove_dir_all(&folder);
    }

    #[test]
    fn only_some_changes_need_the_lyrics_again() {
        let mut settings = Settings::default();
        assert!(!settings.change(changes(
            json!({ "fontSize": 30, "embed": true, "unison": true })
        )));
        assert!((settings.font_size - 30.0).abs() < f64::EPSILON && settings.embed);
        assert!(settings.change(changes(json!({ "unison": false }))));
        // Of another kind, or unknown.
        assert!(!settings.change(changes(
            json!({ "lrclib": "no", "other": 1, "wordSync": null })
        )));
        assert!(settings.lrclib && settings.word_sync);
        settings.change(changes(
            json!({ "syncOffsetMs": 5000.4, "textAlignment": "Up" }),
        ));
        assert_eq!(settings.sync_offset_ms, 2_000);
        assert_eq!(settings.text_alignment, "Left");
    }

    #[test]
    fn the_services_are_asked_for_what_a_song_lacks() {
        let mut settings = Settings {
            lrcmux: false,
            ..Settings::default()
        };
        assert_eq!(settings.services(), [Service::Unison, Service::Lrclib]);
        let sheet = |text: &str| Sheet::of(&parse_lrc(text));
        assert!(settings.wants_more_than(&Sheet::default(), "Song"));
        assert!(!settings.wants_more_than(&Sheet::default(), " "));
        assert!(settings.wants_more_than(&sheet("Words"), "Song"));
        assert!(!settings.wants_more_than(&sheet("[00:01.00]Words"), "Song"));
        settings.internet_untimed = false;
        assert!(!settings.wants_more_than(&sheet("Words"), "Song"));
        settings.internet_fallback = false;
        assert!(!settings.wants_more_than(&Sheet::default(), "Song"));
    }

    #[test]
    fn a_weight_is_a_name_or_a_number() {
        assert_eq!(
            (weight_of("semibold"), weight_of("450")),
            (Some(600), Some(450))
        );
        assert_eq!((weight_of("5"), weight_of("Heavy")), (None, None));
        assert_eq!(
            (weight_name(950), weight_name(450)),
            ("ExtraBlack".into(), "450".into())
        );
    }
}
