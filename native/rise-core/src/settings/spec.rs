//! What each known setting holds, its default, and the values it accepts.
//!
//! Keys keep the names earlier Windows builds stored in LocalSettings, so an import carries them
//! over unchanged. Keys not listed here are stored as given (booleans, numbers or text), for
//! settings a shell owns itself, such as per-component switches.

use serde_json::Value;

/// The shape and rules of one setting.
#[derive(Debug, Clone, Copy, PartialEq)]
pub enum Spec {
    Bool(bool),
    /// A whole number clamped to `min..=max`, rounded to a multiple of `step` when it is not 1.
    Int {
        default: i64,
        min: i64,
        max: i64,
        step: i64,
    },
    /// A whole number from a fixed set; anything else reads as the default.
    IntChoice {
        default: i64,
        choices: &'static [i64],
    },
    /// Free text.
    Text(&'static str),
    /// Text from a fixed set (compared exactly); anything else reads as the default.
    TextChoice {
        default: &'static str,
        choices: &'static [&'static str],
    },
    /// A `#RRGGBB` colour.
    Colour(&'static str),
    /// A comma-separated list of language codes; codes with other characters are dropped.
    LanguageList,
    /// A list of text values without duplicates (compared without regard to case). Imported
    /// from text split on `separator`. `max` caps the length; `fallback` is read when empty.
    List {
        separator: char,
        max: usize,
        fallback: Option<&'static str>,
    },
    /// Every one of these names once, in the order the user keeps them, separated by commas. Names
    /// that are not known are dropped, and those left out follow in their usual order.
    Order(&'static [&'static str]),
    /// Resume positions; see `Store::resume_*`.
    ResumeMap,
}

const SEEK_SECONDS: &[i64] = &[5, 10, 15, 20, 30];

const fn int(default: i64, min: i64, max: i64) -> Spec {
    Spec::Int {
        default,
        min,
        max,
        step: 1,
    }
}

/// The key the resume positions live under.
pub const RESUME_POSITIONS: &str = "Player.Resume.Positions";
/// The controls the user arranged. They are used while the preset is `Custom`.
pub(super) const TRANSPORT_LAYOUT: &str = "Player.TransportLayout";
pub(super) const TRANSPORT_PRESET: &str = "Player.TransportPreset";
/// The most resume positions kept; the oldest are dropped first.
pub const MAX_RESUME_POSITIONS: usize = 200;

/// Keys from earlier builds that are merged into another list on import.
pub const LEGACY_FOLDER_KEYS: [&str; 2] =
    ["Player.Library.MusicFolders", "Player.Library.VideoFolders"];
pub const LIBRARY_FOLDERS: &str = "Player.Library.Folders";

static SPECS: &[(&str, Spec)] = &[
    // Player
    ("Player.VisualiserMode", Spec::Bool(false)),
    ("Player.NoticeAtBottom", Spec::Bool(false)),
    ("Player.StartInContentHub", Spec::Bool(true)),
    ("Player.NoticeTimeoutSeconds", int(5, 0, 60)),
    ("Player.Controls.ShowWhenPaused", Spec::Bool(true)),
    ("Player.Controls.DismissSeconds", int(3, 0, 60)),
    ("Player.TimeOnSeekBar", Spec::Bool(false)),
    ("Player.ShuffleRepeatInQueue", Spec::Bool(true)),
    ("Player.AudioDevice", Spec::Text("")),
    ("Player.Volume", int(100, 0, 100)),
    (
        "Player.Volume.BoostPercent",
        Spec::Int {
            default: 0,
            min: 0,
            max: 100,
            step: 25,
        },
    ),
    (
        "Player.Video.AutoResize",
        Spec::TextChoice {
            default: "never",
            choices: &["never", "always", "launch"],
        },
    ),
    ("Player.Crossfade.Enabled", Spec::Bool(false)),
    ("Player.Crossfade.Seconds", int(3, 1, 12)),
    (
        "Player.Seek.BackSeconds",
        Spec::IntChoice {
            default: 10,
            choices: SEEK_SECONDS,
        },
    ),
    (
        "Player.Seek.ForwardSeconds",
        Spec::IntChoice {
            default: 30,
            choices: SEEK_SECONDS,
        },
    ),
    ("Player.Subtitles.EmbedExternal", Spec::Bool(false)),
    ("Player.Tracks.PreferredAudio", Spec::LanguageList),
    ("Player.Tracks.PreferredSubtitles", Spec::LanguageList),
    ("Player.HasSeenWelcome", Spec::Bool(false)),
    ("Player.SmartVolume", Spec::Bool(false)),
    (
        "Player.QueueTabs",
        Spec::Order(&["UpNext", "History", "Album"]),
    ),
    (
        "Player.Visualisation",
        Spec::TextChoice {
            default: "Ambience",
            choices: &[
                "AlbumArt",
                "Alchemy",
                "Bars",
                "Scope",
                "OceanMist",
                "FireStorm",
                "Battery",
                "Ambience",
                "Particle",
                "Plenoptic",
                "Custom",
            ],
        },
    ),
    (
        TRANSPORT_PRESET,
        Spec::TextChoice {
            default: "Default",
            choices: &["Default", "Custom"],
        },
    ),
    // Copying an audio CD
    (
        "Cd.Rip.Format",
        Spec::TextChoice {
            default: "AAC",
            choices: &["AAC", "MP3", "WMA", "FLAC", "ALAC"],
        },
    ),
    (
        "Cd.Rip.Bitrate",
        Spec::IntChoice {
            default: 256,
            choices: &[96, 128, 192, 256, 320],
        },
    ),
    ("Player.Resume.Auto", Spec::Bool(false)),
    (RESUME_POSITIONS, Spec::ResumeMap),
    // Streaming
    ("Player.Stream.Enabled", Spec::Bool(true)),
    ("Player.Stream.Quality", Spec::Text("auto")),
    ("Player.Stream.BrowserCookies", Spec::Bool(false)),
    ("Player.Stream.SmartQueue", Spec::Bool(false)),
    ("Player.Stream.FusedLibrary", Spec::Bool(false)),
    // Appearance
    (
        "App.Theme",
        Spec::TextChoice {
            default: "Default",
            choices: &["Default", "Light", "Dark"],
        },
    ),
    ("Player.AdaptiveAppTheme", Spec::Bool(false)),
    ("Player.AccentColour", Spec::Text("Adaptive")),
    ("Player.VisualiserColourSource", Spec::Text("AlbumArt")),
    (
        "Player.CustomVisualiserColours",
        Spec::List {
            separator: ',',
            max: 8,
            fallback: Some("#FF3B30"),
        },
    ),
    (
        "App.Language",
        Spec::TextChoice {
            default: "en-GB",
            choices: &["en-GB", "en-US", "es-ES"],
        },
    ),
    ("Hub.WindowGlaze.Enabled", Spec::Bool(true)),
    ("Hub.WindowGlaze.Opacity", int(75, 0, 75)),
    (
        "Hub.Material",
        Spec::TextChoice {
            default: "Mica",
            choices: &["Tabbed", "Mica", "Acrylic"],
        },
    ),
    ("Hub.Acrylic.Opacity", int(80, 0, 100)),
    // Subtitles
    ("Subtitle.FontSize", int(55, 20, 120)),
    ("Subtitle.TextColour", Spec::Colour("#FFFFFF")),
    ("Subtitle.Outline", Spec::Bool(true)),
    ("Subtitle.OutlineColour", Spec::Colour("#000000")),
    ("Subtitle.OutlineSize", int(3, 0, 10)),
    ("Subtitle.ShadowDepth", int(2, 0, 10)),
    ("Subtitle.Background", Spec::Bool(true)),
    ("Subtitle.BackgroundColour", Spec::Colour("#000000")),
    ("Subtitle.BackgroundOpacity", int(75, 0, 100)),
    ("Subtitle.BottomMargin", int(22, 0, 60)),
    ("Subtitle.Padding", int(12, 0, 40)),
    ("Subtitle.CornerRadius", int(6, 0, 40)),
    ("Subtitle.BlurRadius", int(6, 0, 30)),
    ("Subtitle.FontFamily", Spec::Text("")),
    // Privacy and internet
    ("Privacy.ShowRecentMedia", Spec::Bool(true)),
    ("Privacy.PlaybackPositionHistory", Spec::Bool(true)),
    ("Internet.ArtistArt", Spec::Bool(true)),
    ("Internet.ArtistInfo", Spec::Bool(true)),
    ("Internet.AlbumInfo", Spec::Bool(true)),
    ("Internet.SimilarArtists", Spec::Bool(false)),
    // Library
    (
        LIBRARY_FOLDERS,
        Spec::List {
            separator: '\n',
            max: usize::MAX,
            fallback: None,
        },
    ),
    (
        "Library.HiddenPaths",
        Spec::List {
            separator: '\n',
            max: usize::MAX,
            fallback: None,
        },
    ),
    ("Library.Cache.ArtistArt", Spec::Bool(true)),
    ("Library.Cache.AlbumArt", Spec::Bool(true)),
    ("Library.Cache.VideoThumbnails", Spec::Bool(true)),
    ("Library.AnimatedArt", Spec::Bool(true)),
    // Whose songs show: 0 is all, 1 this device's, 2 the streaming service's.
    (
        "Library.SourceFilter",
        Spec::IntChoice {
            default: 0,
            choices: &[0, 1, 2],
        },
    ),
    // Lyrics
    ("Lyrics.InternetFallback", Spec::Bool(true)),
    ("Lyrics.Lrclib", Spec::Bool(true)),
    ("Lyrics.Unison", Spec::Bool(true)),
    ("Lyrics.EmbedFound", Spec::Bool(false)),
    // Shell integration
    ("Amm.ShowContextMenu", Spec::Bool(true)),
    ("Amm.ShowProperties", Spec::Bool(true)),
    ("Amm.ShowConvert", Spec::Bool(true)),
];

/// The rules for `key`, or `None` for a key stored as given.
pub fn spec_for(key: &str) -> Option<Spec> {
    let known = SPECS.iter().find(|(k, _)| *k == key).map(|&(_, spec)| spec);
    known.or_else(|| is_component_switch(key).then_some(Spec::Bool(true)))
}

/// Whether `key` turns a part of the app on or off, as `Component.{name}.Enabled` does.
fn is_component_switch(key: &str) -> bool {
    key.starts_with("Component.") && key.ends_with(".Enabled")
}

/// The switch that must be on as well for `key` to be on.
pub(super) fn master_switch(key: &str) -> Option<&'static str> {
    matches!(
        key,
        "Internet.ArtistInfo" | "Internet.AlbumInfo" | "Internet.SimilarArtists"
    )
    .then_some("Internet.ArtistArt")
}

/// The languages to prefer for sound and subtitles while the user has chosen none: the English of
/// the system's `region` (two letters) first.
pub fn default_languages(region: &str) -> &'static str {
    match region.to_ascii_uppercase().as_str() {
        "US" => "en-US,en-CA,en-GB,en,ja",
        "CA" => "en-CA,en-GB,en-US,en,ja",
        _ => "en-GB,en-CA,en-US,en,ja",
    }
}

impl Spec {
    /// The value read when nothing usable is stored. `Null` when there is no default (the shell
    /// decides, for example from the system region or its own folders).
    pub fn default_value(self) -> Value {
        match self {
            Self::Bool(b) => Value::Bool(b),
            Self::Int { default, .. } | Self::IntChoice { default, .. } => Value::from(default),
            Self::Text(t) | Self::TextChoice { default: t, .. } | Self::Colour(t) => Value::from(t),
            Self::List {
                fallback: Some(f), ..
            } => Value::Array(vec![Value::from(f)]),
            Self::Order(names) => Value::from(names.join(",")),
            // A list never saved reads as null, so a shell can tell it from one the user emptied.
            Self::List { .. } | Self::LanguageList | Self::ResumeMap => Value::Null,
        }
    }

    /// The stored form of `value`, or `None` when it has the wrong shape and should read as the
    /// default.
    pub fn normalise(self, value: &Value) -> Option<Value> {
        match self {
            Self::Bool(_) => value.as_bool().map(Value::Bool),
            Self::Int { min, max, step, .. } => {
                let n = value.as_i64().or_else(|| value.as_f64().map(round))?;
                let n = if step > 1 {
                    round(n as f64 / step as f64) * step
                } else {
                    n
                };
                Some(Value::from(n.clamp(min, max)))
            }
            Self::IntChoice { choices, .. } => value
                .as_i64()
                .filter(|n| choices.contains(n))
                .map(Value::from),
            Self::Text(_) => value.as_str().map(Value::from),
            Self::TextChoice { choices, .. } => value
                .as_str()
                .filter(|s| choices.contains(s))
                .map(Value::from),
            Self::Colour(_) => value.as_str().filter(|s| is_colour(s)).map(Value::from),
            Self::LanguageList => value.as_str().map(|s| Value::from(normalise_languages(s))),
            Self::Order(names) => value.as_str().map(|text| {
                let kept = text.split(',').map(str::trim).filter(|n| names.contains(n));
                Value::from(distinct(kept.chain(names.iter().copied())).join(","))
            }),
            Self::List {
                separator,
                max,
                fallback,
            } => {
                let items: Vec<String> = match value {
                    Value::String(s) => s.split(separator).map(str::to_owned).collect(),
                    Value::Array(a) => a
                        .iter()
                        .filter_map(|v| v.as_str().map(str::to_owned))
                        .collect(),
                    _ => return None,
                };
                let mut list = distinct(items.iter().map(|s| s.trim()).filter(|s| !s.is_empty()));
                list.truncate(max);
                if list.is_empty() {
                    if let Some(f) = fallback {
                        list.push(f.to_owned());
                    }
                }
                Some(Value::from(list))
            }
            Self::ResumeMap => None,
        }
    }
}

#[allow(clippy::cast_possible_truncation)] // Settings values are small.
fn round(n: f64) -> i64 {
    n.round() as i64
}

fn is_colour(text: &str) -> bool {
    text.len() == 7 && text.starts_with('#') && text[1..].chars().all(|c| c.is_ascii_hexdigit())
}

/// Keeps only letters, digits and hyphens in each code, so a bad entry cannot inject extra
/// player syntax, and drops repeats.
pub fn normalise_languages(raw: &str) -> String {
    let codes = raw
        .split(',')
        .map(str::trim)
        .filter(|c| !c.is_empty() && c.chars().all(|ch| ch.is_alphanumeric() || ch == '-'));
    distinct(codes).join(",")
}

/// Keeps the first of each value, comparing without regard to case.
pub fn distinct<'a>(items: impl Iterator<Item = &'a str>) -> Vec<String> {
    let mut seen = std::collections::HashSet::new();
    items
        .filter(|item| seen.insert(item.to_lowercase()))
        .map(str::to_owned)
        .collect()
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    #[test]
    fn every_key_is_listed_once() {
        let mut keys: Vec<&str> = SPECS.iter().map(|(k, _)| *k).collect();
        keys.sort_unstable();
        let before = keys.len();
        keys.dedup();
        assert_eq!(before, keys.len());
    }

    #[test]
    fn values_are_clamped_rounded_or_rejected() {
        let boost = spec_for("Player.Volume.BoostPercent").expect("spec");
        assert_eq!(boost.normalise(&json!(60)), Some(json!(50)));
        assert_eq!(boost.normalise(&json!(400)), Some(json!(100)));
        let volume = spec_for("Player.Volume").expect("spec");
        assert_eq!(volume.normalise(&json!(-5)), Some(json!(0)));
        assert_eq!(volume.normalise(&json!("loud")), None);
        let seek = spec_for("Player.Seek.BackSeconds").expect("spec");
        assert_eq!(seek.normalise(&json!(7)), None);
        assert_eq!(seek.default_value(), json!(10));
        let material = spec_for("Hub.Material").expect("spec");
        assert_eq!(material.normalise(&json!("Glass")), None);
        let colour = spec_for("Subtitle.TextColour").expect("spec");
        assert_eq!(colour.normalise(&json!("#12345G")), None);
        assert_eq!(colour.normalise(&json!("#A0B0C0")), Some(json!("#A0B0C0")));
    }

    #[test]
    fn lists_import_from_text_and_drop_repeats() {
        let folders = spec_for(LIBRARY_FOLDERS).expect("spec");
        assert_eq!(
            folders.normalise(&json!("C:\\Music\n c:\\music \n\nD:\\Video")),
            Some(json!(["C:\\Music", "D:\\Video"]))
        );
        let colours = spec_for("Player.CustomVisualiserColours").expect("spec");
        assert_eq!(colours.normalise(&json!("")), Some(json!(["#FF3B30"])));
        assert_eq!(colours.default_value(), json!(["#FF3B30"]));
        assert_eq!(folders.default_value(), Value::Null);
    }

    #[test]
    fn an_order_keeps_every_name_once() {
        let tabs = spec_for("Player.QueueTabs").expect("spec");
        for (saved, read) in [
            ("", "UpNext,History,Album"),
            ("Album", "Album,UpNext,History"),
            ("History,Played,2,History", "History,UpNext,Album"),
        ] {
            assert_eq!(tabs.normalise(&json!(saved)), Some(json!(read)), "{saved}");
        }
        assert_eq!(tabs.default_value(), json!("UpNext,History,Album"));
    }

    #[test]
    fn what_a_cd_is_copied_to_can_be_chosen() {
        use crate::cd_rip::{bitrate_of, format_of};
        let Some(Spec::TextChoice { default, choices }) = spec_for("Cd.Rip.Format") else {
            panic!("a choice");
        };
        assert!(choices.iter().all(|name| format_of(name).name == *name));
        assert_eq!(format_of("").name, default);
        let Some(Spec::IntChoice { default, choices }) = spec_for("Cd.Rip.Bitrate") else {
            panic!("a choice");
        };
        let same = |kbps: i64| i64::from(bitrate_of(u32::try_from(kbps).expect("small")));
        assert!(choices.iter().all(|&kbps| same(kbps) == kbps));
        assert_eq!(same(0), default);
    }

    #[test]
    fn components_are_on_until_turned_off() {
        let lyrics = spec_for("Component.lyrics.Enabled").expect("spec");
        assert_eq!(lyrics.default_value(), json!(true));
        assert_eq!(spec_for("Component.lyrics.Colour"), None);
    }

    #[test]
    fn the_systems_own_english_comes_first() {
        assert!(default_languages("us").starts_with("en-US,"));
        assert!(default_languages("CA").starts_with("en-CA,"));
        assert!(default_languages("FR").starts_with("en-GB,"));
    }

    #[test]
    fn language_lists_keep_safe_codes_only() {
        assert_eq!(normalise_languages("en-GB, en;rm ,EN-gb,ja"), "en-GB,ja");
    }
}
