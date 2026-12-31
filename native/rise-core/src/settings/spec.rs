//! What each known setting holds, its default, and the values it accepts.
//!
//! Keys keep the names earlier Windows builds stored in LocalSettings, so an import carries them
//! over unchanged. Keys not listed here are stored as given (booleans, numbers or text), for
//! settings a shell or an extension owns itself.

use serde::Serialize;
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
    /// Text that means `blank` when there is nothing in it.
    Named {
        default: &'static str,
        blank: &'static str,
    },
    /// A length on screen of at least `min`. Until the user changes it, the shell's own views
    /// decide what it is.
    Length {
        min: u16,
    },
    /// Text in a form of its own, or nothing while the user has not changed it.
    Layout,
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

const fn choice(default: &'static str, choices: &'static [&'static str]) -> Spec {
    Spec::TextChoice { default, choices }
}

/// The key the resume positions live under.
pub const RESUME_POSITIONS: &str = "Player.Resume.Positions";
/// The controls the user arranged. They are used while the preset is `Custom`.
pub(super) const TRANSPORT_LAYOUT: &str = "Player.TransportLayout";
pub(super) const TRANSPORT_PRESET: &str = "Player.TransportPreset";
/// The keys the listener chose, as [`shortcuts`](super::shortcuts) writes them. They are used while
/// the preset is `Custom`.
pub(super) const SHORTCUTS: &str = "Player.Shortcuts";
pub(super) const SHORTCUT_PRESET: &str = "Player.ShortcutPreset";
/// The sections and items of the sidebar, as [`sidebar`](super::sidebar) writes them.
pub const SIDEBAR_LAYOUT: &str = "Player.SidebarLayout";
/// What was searched for lately, as [`searches`](super::searches) keeps it.
pub(super) const RECENT_SEARCHES: &str = "Search.Recent";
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
    // 0 is never, and -1 as soon as the pointer leaves the window.
    ("Player.Controls.DismissSeconds", int(3, -1, 60)),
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
    // Whether the dialog of keyboard shortcuts has the picture of a keyboard.
    ("Player.ShortcutsKeyboard", Spec::Bool(true)),
    (
        "Player.QueueTabs",
        Spec::Order(&["UpNext", "History", "Album"]),
    ),
    (
        "Player.Visualisation",
        Spec::TextChoice {
            default: "Ambience",
            choices: &[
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
                "ArtistImages",
                "SpotifyCanvas",
            ],
        },
    ),
    (TRANSPORT_LAYOUT, Spec::Layout),
    (
        TRANSPORT_PRESET,
        Spec::TextChoice {
            default: "Default",
            choices: &["Default", "Custom"],
        },
    ),
    (SHORTCUTS, Spec::Layout),
    (
        SHORTCUT_PRESET,
        Spec::TextChoice {
            default: "Default",
            choices: &["Default", "Custom"],
        },
    ),
    (
        "Player.VolumeStep",
        Spec::IntChoice {
            default: 5,
            choices: &[1, 2, 5, 10],
        },
    ),
    (
        "Player.Seek.HoldSeconds",
        Spec::IntChoice {
            default: 3,
            choices: &[1, 3, 5, 10],
        },
    ),
    ("Player.Speed.Keep", Spec::Bool(false)),
    // The kept speed, as a percentage.
    ("Player.Speed.Percent", int(100, 10, 400)),
    ("Player.PreviousRestarts", Spec::Bool(false)),
    ("Player.QueueFolder", Spec::Bool(true)),
    (
        "Player.PauseMinimised",
        choice("Never", &["Never", "Video", "Always"]),
    ),
    (
        "Player.Wheel",
        choice("Nothing", &["Nothing", "Volume", "Skip"]),
    ),
    (
        "Player.VideoClick",
        choice("PlayPause", &["PlayPause", "Nothing"]),
    ),
    (
        "Player.VideoDoubleClick",
        choice("Skip", &["Skip", "FullScreen", "Nothing"]),
    ),
    ("Player.DiscStart", choice("Menu", &["Menu", "Film"])),
    ("Player.Video.Fill", Spec::Bool(false)),
    ("Player.Video.Hardware", Spec::Bool(true)),
    ("Player.TimeRemaining", Spec::Bool(false)),
    ("Player.SidebarLightDismiss", Spec::Bool(true)),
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
    // Appearance
    (
        "App.Theme",
        Spec::TextChoice {
            default: "Default",
            choices: &["Default", "Light", "Dark"],
        },
    ),
    ("Player.AdaptiveAppTheme", Spec::Bool(false)),
    // `Adaptive`, `AlbumArt`, `System`, or a colour.
    (
        "Player.AccentColour",
        Spec::Named {
            default: "Adaptive",
            blank: "System",
        },
    ),
    ("Player.VisualiserColourSource", Spec::Text("AlbumArt")),
    // By visualiser, what the listener changed about it, as JSON.
    ("Player.VisualiserTweaks", Spec::Text("")),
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
    ("Player.SidebarWidth", Spec::Length { min: 1 }),
    ("Player.SidebarPinned", Spec::Bool(false)),
    (SIDEBAR_LAYOUT, Spec::Layout),
    ("Player.ContentHubSidebarWidth", Spec::Length { min: 1 }),
    ("Window.Width", Spec::Length { min: 360 }),
    ("Window.Height", Spec::Length { min: 300 }),
    // How the app looks
    ("Look.Animations", Spec::Bool(true)),
    (
        "Look.CoverCorners",
        choice("Slight", &["Square", "Slight", "Round", "Rounder"]),
    ),
    ("Look.ArtistShape", choice("Round", &["Round", "Square"])),
    (
        "Look.RowHeight",
        choice("Normal", &["Compact", "Normal", "Roomy"]),
    ),
    ("Look.ShadeRows", Spec::Bool(true)),
    ("Look.RowCovers", Spec::Bool(true)),
    ("Look.RowArtist", Spec::Bool(true)),
    ("Look.RowAlbum", Spec::Bool(true)),
    ("Look.RowGenre", Spec::Bool(true)),
    ("Look.RowYear", Spec::Bool(false)),
    ("Look.RowLength", Spec::Bool(true)),
    ("Look.ServiceLogos", Spec::Bool(true)),
    // Colours from artwork. The first turns all of them off.
    ("Look.Tint", Spec::Bool(true)),
    (
        "Look.TintColour",
        choice("Normal", &["Soft", "Normal", "Vivid"]),
    ),
    ("Look.AlbumTint", Spec::Bool(true)),
    ("Look.ArtistTint", Spec::Bool(true)),
    ("Look.PlaylistTint", Spec::Bool(true)),
    ("Look.HeaderArt", Spec::Bool(true)),
    ("Look.SidebarTint", Spec::Bool(true)),
    ("Look.PopOutTint", Spec::Bool(true)),
    ("Look.VideoTint", Spec::Bool(true)),
    ("Look.BarTint", Spec::Bool(true)),
    ("Look.BarWidth", choice("Centred", &["Centred", "Full"])),
    (
        "Look.PlayingCover",
        choice("Medium", &["Small", "Medium", "Large"]),
    ),
    (
        "Look.PlayingDetails",
        choice("Auto", &["Auto", "Beside", "Below"]),
    ),
    ("Look.PlayingArtist", Spec::Bool(true)),
    ("Look.PlayingAlbum", Spec::Bool(true)),
    ("Look.Glow", choice("Beat", &["Off", "Steady", "Beat"])),
    ("Look.ShrinkWhenPaused", Spec::Bool(true)),
    ("Look.PlayingTint", Spec::Bool(true)),
    (
        "Look.SeekBar",
        choice("Normal", &["Thin", "Normal", "Thick"]),
    ),
    ("Look.ActionSymbols", Spec::Bool(true)),
    ("App.Font", Spec::Text("")),
    // The window
    ("Window.OnTop", Spec::Bool(false)),
    (
        "Window.OpenAs",
        choice("Last", &["Last", "Default", "Maximised"]),
    ),
    ("Window.SongInTitle", Spec::Bool(true)),
    // The small player that stays on top
    (
        "PopOut.Size",
        choice("Medium", &["Small", "Medium", "Large"]),
    ),
    (
        "PopOut.Place",
        choice(
            "Cover",
            &[
                "Cover",
                "Last",
                "TopLeft",
                "TopRight",
                "BottomLeft",
                "BottomRight",
            ],
        ),
    ),
    // Where it was last, in pixels. It has not been open yet while the width is 0.
    ("PopOut.X", int(0, -1_000_000, 1_000_000)),
    ("PopOut.Y", int(0, -1_000_000, 1_000_000)),
    ("PopOut.Width", int(0, 0, 100_000)),
    ("PopOut.OnTop", Spec::Bool(true)),
    ("PopOut.KeepControls", Spec::Bool(false)),
    (
        "PopOut.Shade",
        choice("Normal", &["Light", "Normal", "Dark"]),
    ),
    ("PopOut.TrackText", Spec::Bool(true)),
    ("PopOut.SeekBar", Spec::Bool(true)),
    ("PopOut.SkipButtons", Spec::Bool(true)),
    ("PopOut.Shuffle", Spec::Bool(false)),
    ("PopOut.Repeat", Spec::Bool(false)),
    ("PopOut.Lyrics", Spec::Bool(true)),
    ("PopOut.Queue", Spec::Bool(true)),
    // The library window
    (
        "Hub.StartPage",
        choice(
            "home",
            &[
                "home",
                "last",
                "search",
                "explore",
                "songs",
                "albums",
                "artists",
                "playlists",
                "videos",
            ],
        ),
    ),
    ("Hub.LastPage", Spec::Text("home")),
    ("Hub.Pane", choice("Auto", &["Auto", "Icons"])),
    ("Hub.PlaylistsInPane", Spec::Bool(true)),
    ("Hub.ColourfulIcons", Spec::Bool(false)),
    // The icon beside the title of a page.
    (
        "Hub.TitleIcon",
        choice("None", &["None", "Regular", "Colourful"]),
    ),
    // Automatic is once the page is scrolled down.
    (
        "Hub.ButtonsBesideTitle",
        choice("Automatic", &["Automatic", "Never", "Always"]),
    ),
    ("Hub.DoubleClickPlays", Spec::Bool(false)),
    // How each page is sorted and shown, as JSON.
    ("Hub.Views", Spec::Layout),
    ("Hub.RememberViews", Spec::Bool(true)),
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
    ("App.CheckForUpdates", Spec::Bool(true)),
    // Until one is chosen, the shell picks what suits the memory the device has.
    (
        "App.Performance",
        Spec::TextChoice {
            default: "Auto",
            choices: &["Auto", "Aggressive", "Balanced", "Maximum"],
        },
    ),
    ("Library.ReadingNotice", Spec::Bool(true)),
    // What to stream with. Automatic is the service each song is from.
    (
        "Streaming.FirstService",
        choice("Automatic", &["Automatic", "AppleMusic", "Spotify"]),
    ),
    // What the Explore page shows at first.
    (
        "Streaming.Explore",
        choice("AppleMusic", &["AppleMusic", "Spotify", "Together"]),
    ),
    // The city whose concerts are shown, as `gb:Glasgow`; empty for wherever the computer is.
    ("Streaming.ConcertCity", Spec::Text("")),
    ("Privacy.ShowRecentMedia", Spec::Bool(true)),
    (
        "Privacy.RecentCount",
        Spec::IntChoice {
            default: 12,
            choices: &[6, 12, 24, 48],
        },
    ),
    ("Privacy.PlaybackPositionHistory", Spec::Bool(true)),
    (
        RECENT_SEARCHES,
        Spec::List {
            separator: '\n',
            max: 10,
            fallback: None,
        },
    ),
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
    // Whose songs show: 0 is all, 1 this device's, 2 those of the one streaming service there was, 3 Apple
    // Music's, 4 Spotify's.
    (
        "Library.SourceFilter",
        Spec::IntChoice {
            default: 0,
            choices: &[0, 1, 2, 3, 4],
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

/// Every known key.
pub fn keys() -> impl Iterator<Item = &'static str> {
    SPECS.iter().map(|(key, _)| *key)
}

/// What a view that changes a setting has to know of it.
#[derive(Debug, Clone, Default, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Rule {
    pub default: Value,
    pub min: Option<i64>,
    pub max: Option<i64>,
    pub step: Option<i64>,
    /// All it can be. Empty when that is not a list.
    pub choices: Vec<Value>,
}

/// What there is to know of `key`. All of it is empty for a key stored as given.
pub fn rule_for(key: &str) -> Rule {
    let Some(spec) = spec_for(key) else {
        return Rule::default();
    };
    let mut rule = Rule {
        default: spec.default_value(),
        ..Rule::default()
    };
    match spec {
        Spec::Int { min, max, step, .. } => {
            (rule.min, rule.max, rule.step) = (Some(min), Some(max), Some(step));
        }
        Spec::Length { min } => rule.min = Some(i64::from(min)),
        Spec::List { max, .. } => rule.max = i64::try_from(max).ok(),
        Spec::IntChoice { choices, .. } => rule.choices = values(choices),
        Spec::TextChoice { choices, .. } => rule.choices = values(choices),
        _ => {}
    }
    rule
}

fn values<T: Copy + Into<Value>>(choices: &[T]) -> Vec<Value> {
    choices.iter().map(|&choice| choice.into()).collect()
}

/// What `key` would read as once `value` was stored, whether or not that fits it.
pub fn fitted(key: &str, value: &Value) -> Value {
    match spec_for(key) {
        Some(spec) => spec
            .normalise(value)
            .unwrap_or_else(|| spec.default_value()),
        None => value.clone(),
    }
}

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
            Self::Text(t)
            | Self::TextChoice { default: t, .. }
            | Self::Named { default: t, .. }
            | Self::Colour(t) => Value::from(t),
            Self::List {
                fallback: Some(f), ..
            } => Value::Array(vec![Value::from(f)]),
            Self::Order(names) => Value::from(names.join(",")),
            // A list never saved reads as null, so a shell can tell it from one the user emptied.
            Self::List { .. }
            | Self::LanguageList
            | Self::Length { .. }
            | Self::Layout
            | Self::ResumeMap => Value::Null,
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
            Self::Text(_) | Self::Layout => value.as_str().map(Value::from),
            Self::Named { blank, .. } => value.as_str().map(|text| match text.trim() {
                "" => Value::from(blank),
                text => Value::from(text),
            }),
            Self::Length { min } => value
                .as_f64()
                .filter(|length| *length >= f64::from(min))
                .map(|_| value.clone()),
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
    fn every_default_is_one_of_the_choices() {
        for (key, spec) in SPECS {
            let default = spec.default_value();
            if !default.is_null() {
                assert_eq!(spec.normalise(&default), Some(default), "{key}");
            }
        }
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
    fn a_length_is_kept_as_it_was_given() {
        let width = spec_for("Window.Width").expect("spec");
        assert_eq!(width.normalise(&json!(359)), None);
        assert_eq!(width.normalise(&json!(360)), Some(json!(360)));
        assert_eq!(width.normalise(&json!("wide")), None);
        let sidebar = spec_for("Player.SidebarWidth").expect("spec");
        assert_eq!(sidebar.normalise(&json!(271.5)), Some(json!(271.5)));
        assert_eq!(sidebar.default_value(), Value::Null);
    }

    #[test]
    fn a_blank_accent_is_the_systems() {
        for (saved, read) in [(" ", "System"), (" #A0B0C0 ", "#A0B0C0")] {
            assert_eq!(fitted("Player.AccentColour", &json!(saved)), json!(read));
        }
        assert_eq!(rule_for("Player.AccentColour").default, json!("Adaptive"));
    }

    #[test]
    fn a_view_can_ask_what_fits() {
        let crossfade = rule_for("Player.Crossfade.Seconds");
        assert_eq!((crossfade.min, crossfade.max), (Some(1), Some(12)));
        let seek = rule_for("Player.Seek.BackSeconds");
        assert_eq!(seek.choices.len(), SEEK_SECONDS.len());
        assert_eq!(rule_for("Extension.Own"), Rule::default());
        assert_eq!(fitted("Player.Seek.BackSeconds", &json!(7)), json!(10));
        assert_eq!(fitted("Player.Crossfade.Seconds", &json!(40)), json!(12));
        assert_eq!(fitted("Extension.Own", &json!(7)), json!(7));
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
