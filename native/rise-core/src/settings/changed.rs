//! What the app does again after settings were put back to their defaults.

use serde::Serialize;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum Renewed {
    Theme,
    Shortcuts,
    /// Which streaming libraries join the local one, and whether their covers are kept.
    StreamingLibrary,
    /// What the file manager's menu offers.
    ShellMenu,
    SeekSteps,
    TransportButtons,
    Crossfade,
    SmartVolume,
    VolumeBoost,
    AudioDevice,
    SubtitleLook,
    /// When the player's controls hide.
    Controls,
    RecentMedia,
    /// Pitch and equaliser, which are kept elsewhere.
    Sound,
    Visualiser,
}

/// Any of its keys calls for it.
const PARTS: [(Renewed, &[&str]); 15] = [
    (Renewed::Theme, &["App.Theme"]),
    (Renewed::Shortcuts, &["Player.Shortcuts"]),
    (
        Renewed::StreamingLibrary,
        &["Player.Stream.Enabled", "Library.Cache.AlbumArt"],
    ),
    (Renewed::ShellMenu, &["Amm.ShowContextMenu"]),
    (Renewed::SeekSteps, &["Player.Seek.BackSeconds"]),
    (Renewed::TransportButtons, &["Player.TransportPreset"]),
    (Renewed::Crossfade, &["Player.Crossfade.Enabled"]),
    (Renewed::SmartVolume, &["Player.SmartVolume"]),
    (Renewed::VolumeBoost, &["Player.Volume.BoostPercent"]),
    (Renewed::AudioDevice, &["Player.AudioDevice"]),
    (Renewed::SubtitleLook, &["Subtitle.FontSize"]),
    (Renewed::Controls, &["Player.Controls.ShowWhenPaused"]),
    (Renewed::RecentMedia, &["Privacy.ShowRecentMedia"]),
    (Renewed::Sound, &[]),
    (Renewed::Visualiser, &["Player.Visualisation"]),
];

/// The parts to take up again, in the order to do so. `has_sound` says that the sound's own
/// controls went back too.
pub fn renewed(keys: &[String], has_sound: bool) -> Vec<Renewed> {
    let is_due = |(part, of): &(Renewed, &[&str])| {
        (*part == Renewed::Sound && has_sound) || keys.iter().any(|key| of.contains(&key.as_str()))
    };
    let parts = PARTS.into_iter().filter(is_due);
    parts.map(|(part, _)| part).collect()
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::settings::spec_for;

    #[test]
    fn only_what_was_put_back_is_taken_up_in_order() {
        let keys = [
            "Player.Visualisation",
            "Library.Cache.AlbumArt",
            "App.Theme",
        ];
        let keys = keys.map(str::to_owned);
        assert_eq!(
            renewed(&keys, true),
            [
                Renewed::Theme,
                Renewed::StreamingLibrary,
                Renewed::Sound,
                Renewed::Visualiser
            ]
        );
        assert!(renewed(&["Player.Wheel".to_owned()], false).is_empty());
    }

    #[test]
    fn every_key_is_a_setting() {
        for key in PARTS.iter().flat_map(|(_, keys)| *keys) {
            assert!(spec_for(key).is_some(), "{key}");
        }
    }
}
