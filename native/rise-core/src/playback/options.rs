//! The mpv options that follow from the user's settings.

use std::collections::BTreeMap;

use serde::Deserialize;

use crate::streaming::quality::format_selector;

#[derive(Debug, Clone, Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Choices {
    /// The browser name that yt-dlp asks for streams with.
    pub user_agent: String,
    /// Where yt-dlp keeps what it needs again.
    pub cache_folder: Option<String>,
    /// The browser to take sign-ins from, for videos that need one.
    pub cookies_from: Option<String>,
    /// As in the settings: `auto`, a height or `audio`.
    pub quality: String,
    pub screen_width: i32,
    pub screen_height: i32,
    pub audio_device: String,
    /// How fast to play from the start, when the listener keeps that. 100 is the usual speed.
    pub speed_percent: Option<f64>,
}

pub fn options(choices: &Choices) -> BTreeMap<&'static str, String> {
    let mut options = BTreeMap::from([
        ("user-agent", choices.user_agent.clone()),
        // Each app draws subtitles itself, so mpv never does.
        ("sub-visibility", "no".to_owned()),
        ("ytdl-raw-options", yt_dlp_options(choices)),
    ]);
    let (width, height) = (choices.screen_width, choices.screen_height);
    let format = format_selector(&choices.quality, width, height);
    for (name, value) in [
        ("ytdl-format", format),
        ("audio-device", choices.audio_device.clone()),
    ] {
        if !value.is_empty() {
            options.insert(name, value);
        }
    }
    if let Some(percent) = choices.speed_percent {
        // Only as many decimals as there are.
        let speed = (percent.round() / 100.0).to_string();
        options.insert("speed", speed);
    }
    if cfg!(windows) {
        options.insert("gpu-api", "d3d11".to_owned());
    }
    options
}

/// One list, as setting the option again would replace it. yt-dlp keeps its player between runs,
/// which saves a download and a puzzle for each track.
fn yt_dlp_options(choices: &Choices) -> String {
    let mut options = vec!["no-config=".to_owned(), "no-playlist=".to_owned()];
    options.push(match &choices.cache_folder {
        Some(folder) => format!("cache-dir=[{folder}]"),
        None => "no-cache-dir=".to_owned(),
    });
    if let Some(browser) = &choices.cookies_from {
        options.push(format!("cookies-from-browser={browser}"));
    }
    options.join(",")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn choices_become_options() {
        let plain = options(&Choices::default());
        assert_eq!(
            plain["ytdl-raw-options"],
            "no-config=,no-playlist=,no-cache-dir="
        );
        assert_eq!(plain["sub-visibility"], "no");
        assert!(!plain.contains_key("ytdl-format"));
        assert!(!plain.contains_key("audio-device"));

        let chosen = options(&Choices {
            cache_folder: Some(r"C:\c".into()),
            cookies_from: Some("edge".into()),
            quality: "audio".into(),
            audio_device: "wasapi/a".into(),
            speed_percent: Some(125.0),
            ..Choices::default()
        });
        assert_eq!(
            chosen["ytdl-raw-options"],
            r"no-config=,no-playlist=,cache-dir=[C:\c],cookies-from-browser=edge"
        );
        assert_eq!(chosen["ytdl-format"], "bestaudio/best");
        assert_eq!(chosen["audio-device"], "wasapi/a");
        assert_eq!(chosen["speed"], "1.25");
        assert!(!plain.contains_key("speed"));
    }
}
