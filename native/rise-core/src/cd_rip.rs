//! Copying an audio CD to files: the formats there are, and what each file is called.

use serde::{Deserialize, Serialize};

use crate::files::safe_file_name;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
pub struct Format {
    pub name: &'static str,
    #[serde(skip)]
    extension: &'static str,
    /// The names FFmpeg has for them.
    #[serde(skip)]
    container: &'static str,
    #[serde(skip)]
    codec: &'static str,
    #[serde(rename = "isLossless")]
    pub is_lossless: bool,
}

const fn format(
    name: &'static str,
    extension: &'static str,
    container: &'static str,
    codec: &'static str,
    is_lossless: bool,
) -> Format {
    Format {
        name,
        extension,
        container,
        codec,
        is_lossless,
    }
}

/// The first is what is used when nothing was chosen.
const FORMATS: [Format; 5] = [
    format("AAC", ".m4a", "ipod", "aac", false),
    format("MP3", ".mp3", "mp3", "libmp3lame", false),
    format("WMA", ".wma", "asf", "wmav2", false),
    format("FLAC", ".flac", "flac", "flac", true),
    format("ALAC", ".m4a", "ipod", "alac", true),
];
const BITRATES: [u32; 5] = [96, 128, 192, 256, 320];
const USUAL_BITRATE: u32 = 256;
const LONGEST_TITLE: usize = 100;

/// The format of this name, or else the usual one.
pub fn format_of(name: &str) -> Format {
    let known = FORMATS.iter().find(|f| f.name.eq_ignore_ascii_case(name));
    *known.unwrap_or(&FORMATS[0])
}

/// This many kilobits a second when it can be chosen, or else the usual.
pub fn bitrate_of(kbps: u32) -> u32 {
    if BITRATES.contains(&kbps) {
        kbps
    } else {
        USUAL_BITRATE
    }
}

#[derive(Debug, Clone, PartialEq, Eq, Deserialize)]
pub struct Track {
    pub number: u32,
    pub title: String,
}

/// How to encode the tracks, and the file for each.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Plan {
    pub container: &'static str,
    pub audio_codec: &'static str,
    pub is_lossless: bool,
    /// 0 for a lossless format.
    pub kbps: u32,
    pub files: Vec<String>,
}

pub fn plan(tracks: &[Track], format: &str, kbps: u32) -> Plan {
    let format = format_of(format);
    Plan {
        container: format.container,
        audio_codec: format.codec,
        is_lossless: format.is_lossless,
        kbps: if format.is_lossless {
            0
        } else {
            bitrate_of(kbps)
        },
        files: tracks
            .iter()
            .map(|t| file_name(t, format.extension))
            .collect(),
    }
}

fn file_name(track: &Track, extension: &str) -> String {
    let number = track.number;
    let title: String = track.title.chars().take(LONGEST_TITLE).collect();
    let title = safe_file_name(&title).unwrap_or_else(|| format!("Track {number}"));
    format!("{number:02} - {title}{extension}")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn plans_files_that_every_system_can_name() {
        let track = |number, title: &str| Track {
            number,
            title: title.into(),
        };
        let long = "x".repeat(200);
        let tracks = [track(1, "What? / Why."), track(2, "  "), track(12, &long)];
        let made = plan(&tracks, "mp3", 100);
        assert_eq!(made.files[0], "01 - What_ _ Why.mp3");
        assert_eq!(made.files[1], "02 - Track 2.mp3");
        assert_eq!(made.files[2].len(), "12 - .mp3".len() + 100);
        assert_eq!((made.audio_codec, made.kbps), ("libmp3lame", 256));
        let lossless = plan(&tracks, "ALAC", 320);
        assert_eq!((lossless.container, lossless.kbps), ("ipod", 0));
        assert_eq!(format_of("ogg").name, "AAC");
    }
}
