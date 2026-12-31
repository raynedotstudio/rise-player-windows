//! Settings that go back to their defaults together.
//!
//! What belongs to the listener rather than to how the app is set up, such as library folders, hidden
//! songs, history and accounts, is in none of them.

use serde::{Deserialize, Serialize};

/// Settings that share a card, and a dialog of their own.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Group {
    Notifications,
    Colours,
    LibraryLook,
    Sidebar,
    NowPlaying,
    Visualiser,
    PopOut,
    Lyrics,
    Behaviour,
    OnlineInfo,
    Storage,
    Controls,
    Subtitles,
    Shortcuts,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Page {
    General,
    Appearance,
    Library,
    Streaming,
    Player,
    Sound,
    Video,
    Extensions,
    About,
}

const GROUPS: [(Group, &[&str]); 14] = [
    (
        Group::Notifications,
        &[
            "Player.NoticeAtBottom",
            "Player.NoticeTimeoutSeconds",
            "Library.ReadingNotice",
        ],
    ),
    (
        Group::Colours,
        &[
            "Look.Tint",
            "Look.TintColour",
            "Look.HeaderArt",
            "Hub.WindowGlaze.Enabled",
            "Hub.WindowGlaze.Opacity",
            "Look.AlbumTint",
            "Look.ArtistTint",
            "Look.PlaylistTint",
            "Look.PlayingTint",
            "Look.BarTint",
            "Look.VideoTint",
            "Look.SidebarTint",
            "Look.PopOutTint",
        ],
    ),
    (
        Group::LibraryLook,
        &[
            "Look.CoverCorners",
            "Look.ArtistShape",
            "Look.ServiceLogos",
            "Look.RowHeight",
            "Look.ShadeRows",
            "Look.RowCovers",
            "Look.RowArtist",
            "Look.RowAlbum",
            "Look.RowGenre",
            "Look.RowYear",
            "Look.RowLength",
            "Hub.DoubleClickPlays",
            "Hub.RememberViews",
        ],
    ),
    (
        Group::Sidebar,
        &[
            "Hub.Pane",
            "Hub.PlaylistsInPane",
            "Hub.ColourfulIcons",
            "Player.SidebarLayout",
        ],
    ),
    (
        Group::NowPlaying,
        &[
            "Look.PlayingCover",
            "Look.PlayingDetails",
            "Look.PlayingArtist",
            "Look.PlayingAlbum",
            "Look.Glow",
            "Look.ShrinkWhenPaused",
            "Player.Controls.ShowWhenPaused",
            "Player.Controls.DismissSeconds",
            "Look.SeekBar",
            "Player.TimeRemaining",
            "Look.BarWidth",
            "Player.SidebarLightDismiss",
        ],
    ),
    (
        Group::Visualiser,
        &[
            "Player.VisualiserMode",
            "Player.Visualisation",
            "Player.VisualiserColourSource",
            "Player.CustomVisualiserColours",
            "Player.VisualiserTweaks",
        ],
    ),
    (
        Group::PopOut,
        &[
            "PopOut.Size",
            "PopOut.Place",
            "PopOut.OnTop",
            "PopOut.KeepControls",
            "PopOut.Shade",
            "PopOut.TrackText",
            "PopOut.SeekBar",
            "PopOut.SkipButtons",
            "PopOut.Shuffle",
            "PopOut.Repeat",
            "PopOut.Lyrics",
            "PopOut.Queue",
        ],
    ),
    // The lyrics extension keeps the rest.
    (
        Group::Lyrics,
        &[
            "Lyrics.InternetFallback",
            "Lyrics.Lrclib",
            "Lyrics.Unison",
            "Lyrics.EmbedFound",
        ],
    ),
    (
        Group::Behaviour,
        &[
            "Player.Seek.BackSeconds",
            "Player.Seek.ForwardSeconds",
            "Player.Seek.HoldSeconds",
            "Player.PreviousRestarts",
            "Player.Wheel",
            "Player.VolumeStep",
            "Player.Speed.Keep",
            "Player.PauseMinimised",
        ],
    ),
    (
        Group::OnlineInfo,
        &[
            "Internet.ArtistArt",
            "Library.AnimatedArt",
            "Internet.ArtistInfo",
            "Internet.AlbumInfo",
            "Internet.SimilarArtists",
        ],
    ),
    (
        Group::Storage,
        &[
            "Library.Cache.AlbumArt",
            "Library.Cache.ArtistArt",
            "Library.Cache.VideoThumbnails",
        ],
    ),
    (
        Group::Controls,
        &[
            "Player.TransportPreset",
            "Player.TransportLayout",
            "Player.TimeOnSeekBar",
            "Player.ShuffleRepeatInQueue",
        ],
    ),
    (
        Group::Subtitles,
        &[
            "Subtitle.FontSize",
            "Subtitle.TextColour",
            "Subtitle.Outline",
            "Subtitle.OutlineColour",
            "Subtitle.OutlineSize",
            "Subtitle.ShadowDepth",
            "Subtitle.Background",
            "Subtitle.BackgroundColour",
            "Subtitle.BackgroundOpacity",
            "Subtitle.BottomMargin",
            "Subtitle.Padding",
            "Subtitle.CornerRadius",
            "Subtitle.BlurRadius",
            "Subtitle.FontFamily",
        ],
    ),
    (
        Group::Shortcuts,
        &["Player.ShortcutPreset", "Player.Shortcuts"],
    ),
];

/// What is on a page itself, and the groups its cards open.
const PAGES: [(Page, &[&str], &[Group]); 7] = [
    (
        Page::General,
        &[
            "Player.StartInContentHub",
            "Hub.StartPage",
            "Window.OpenAs",
            "App.CheckForUpdates",
            "App.Performance",
            "Window.OnTop",
            "Window.SongInTitle",
            "Privacy.ShowRecentMedia",
            "Privacy.RecentCount",
            "Privacy.PlaybackPositionHistory",
            "Player.Resume.Auto",
        ],
        &[Group::Notifications],
    ),
    (
        Page::Appearance,
        &[
            "App.Theme",
            "Player.AdaptiveAppTheme",
            "Player.AccentColour",
            "Hub.Material",
            "Hub.Acrylic.Opacity",
            "Hub.TitleIcon",
            "Hub.ButtonsBesideTitle",
            "App.Font",
            "Look.Animations",
        ],
        &[Group::Colours, Group::Sidebar],
    ),
    (
        Page::Library,
        &[
            "Cd.Rip.Format",
            "Cd.Rip.Bitrate",
            "Amm.ShowContextMenu",
            "Amm.ShowProperties",
            "Amm.ShowConvert",
        ],
        &[Group::LibraryLook, Group::OnlineInfo, Group::Storage],
    ),
    (
        Page::Streaming,
        &[
            "Streaming.Explore",
            "Streaming.FirstService",
            "Player.Stream.Enabled",
            "Player.Stream.Quality",
            "Player.Stream.BrowserCookies",
        ],
        &[],
    ),
    (
        Page::Player,
        &["Player.Stream.SmartQueue", "Player.QueueFolder"],
        &[
            Group::NowPlaying,
            Group::Visualiser,
            Group::Controls,
            Group::Lyrics,
            Group::PopOut,
            Group::Shortcuts,
            Group::Behaviour,
        ],
    ),
    (
        Page::Sound,
        &[
            "Player.AudioDevice",
            "Player.Crossfade.Enabled",
            "Player.Crossfade.Seconds",
            "Player.SmartVolume",
            "Player.Volume.BoostPercent",
        ],
        &[],
    ),
    (
        Page::Video,
        &[
            "Player.Video.AutoResize",
            "Player.Video.Fill",
            "Player.Video.Hardware",
            "Player.DiscStart",
            "Player.Tracks.PreferredAudio",
            "Player.Tracks.PreferredSubtitles",
            "Player.Subtitles.EmbedExternal",
            "Player.VideoClick",
            "Player.VideoDoubleClick",
            "Look.ActionSymbols",
        ],
        &[Group::Subtitles],
    ),
];

/// What is put back together.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Area {
    pub keys: Vec<&'static str>,
    /// The lyrics extension resets its own settings too.
    pub has_lyrics: bool,
    /// Pitch and equaliser, which are kept elsewhere, go back too.
    pub has_sound: bool,
}

impl Area {
    pub fn of_group(group: Group) -> Self {
        let mut area = Self::default();
        area.add(group);
        area
    }

    /// `None` for a page without settings of its own.
    pub fn of_page(page: Page) -> Option<Self> {
        let (_, keys, groups) = PAGES.iter().find(|(known, ..)| *known == page)?;
        let mut area = Self {
            keys: keys.to_vec(),
            has_sound: page == Page::Sound,
            ..Self::default()
        };
        groups.iter().for_each(|group| area.add(*group));
        Some(area)
    }

    pub fn everything() -> Self {
        let pages = PAGES.iter().filter_map(|(page, ..)| Self::of_page(*page));
        pages.fold(Self::default(), |mut all, page| {
            all.keys.extend(page.keys);
            all.has_lyrics |= page.has_lyrics;
            all.has_sound |= page.has_sound;
            all
        })
    }

    fn add(&mut self, group: Group) {
        let known = GROUPS.iter().filter(|(known, _)| *known == group);
        self.keys.extend(known.flat_map(|(_, keys)| *keys));
        self.has_lyrics |= group == Group::Lyrics;
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::settings::spec_for;
    use std::collections::HashSet;

    #[test]
    fn everything_has_each_setting_once() {
        let all = Area::everything();
        assert!(all.has_lyrics && all.has_sound);
        for key in &all.keys {
            assert!(spec_for(key).is_some(), "{key}");
        }
        let once: HashSet<_> = all.keys.iter().collect();
        assert_eq!(once.len(), all.keys.len());
        // What is the listener's own stays.
        for kept in ["Player.Resume.Positions", "Player.HasSeenWelcome"] {
            assert!(!all.keys.contains(&kept));
        }
    }

    #[test]
    fn a_page_takes_its_groups_with_it() {
        let player = Area::of_page(Page::Player).unwrap();
        assert!(player.has_lyrics && !player.has_sound);
        for key in Area::of_group(Group::PopOut).keys {
            assert!(player.keys.contains(&key));
        }
        assert!(Area::of_page(Page::Sound).unwrap().has_sound);
        assert_eq!(Area::of_page(Page::About), None);
    }
}
