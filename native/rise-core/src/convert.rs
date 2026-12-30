//! Converting a file for the listener: the formats to choose from, where it goes, and how much
//! longer it takes. `rise-mpv` does the work.

use std::path::Path;

use serde::Serialize;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Choice {
    /// Names its text in the shell's resources.
    pub name: &'static str,
    pub extension: &'static str,
    /// The names FFmpeg has for these. The codec of the picture is blank for only the sound.
    pub container_format: &'static str,
    pub video_codec: &'static str,
    pub audio_codec: &'static str,
    pub is_video_output: bool,
    pub is_lossless: bool,
}

const fn film(
    name: &'static str,
    extension: &'static str,
    container_format: &'static str,
    video_codec: &'static str,
    audio_codec: &'static str,
) -> Choice {
    Choice {
        name,
        extension,
        container_format,
        video_codec,
        audio_codec,
        is_video_output: true,
        is_lossless: false,
    }
}

const fn sound(
    name: &'static str,
    extension: &'static str,
    container_format: &'static str,
    audio_codec: &'static str,
    is_lossless: bool,
) -> Choice {
    Choice {
        name,
        extension,
        container_format,
        video_codec: "",
        audio_codec,
        is_video_output: false,
        is_lossless,
    }
}

const MP3: Choice = sound("Audio_Mp3", ".mp3", "mp3", "libmp3lame", false);
const FLAC: Choice = sound("Audio_Flac", ".flac", "flac", "flac", true);

const OF_VIDEO: [Choice; 6] = [
    film("Video_H264_Aac_Mp4", ".mp4", "mp4", "libx264", "aac"),
    film("Video_H264_Mp3_Mp4", ".mp4", "mp4", "libx264", "libmp3lame"),
    film(
        "Video_Vp9_Opus_Webm",
        ".webm",
        "webm",
        "libvpx-vp9",
        "libopus",
    ),
    film("Video_H264_Aac_Mkv", ".mkv", "matroska", "libx264", "aac"),
    MP3,
    FLAC,
];
const OF_SOUND: [Choice; 6] = [
    MP3,
    sound("Audio_Aac_M4a", ".m4a", "mp4", "aac", false),
    FLAC,
    sound("Audio_Ogg_Vorbis", ".ogg", "ogg", "libvorbis", false),
    sound("Audio_Opus", ".opus", "opus", "libopus", false),
    sound("Audio_Wav_Pcm", ".wav", "wav", "pcm_s16le", true),
];

/// The first is what is used when nothing was chosen.
pub fn choices(is_video: bool) -> &'static [Choice] {
    if is_video {
        &OF_VIDEO
    } else {
        &OF_SOUND
    }
}

/// Where to suggest a conversion goes: beside its source, and never over it.
pub fn destination(source: &str, extension: &str, with_suffix: bool) -> String {
    let path = Path::new(source);
    let name = path.file_stem().unwrap_or_default().to_string_lossy();
    let named = |suffix: &str| {
        let to = path.with_file_name(format!("{name}{suffix}{extension}"));
        to.display().to_string()
    };
    let plain = named("");
    if with_suffix || plain.to_lowercase() == source.to_lowercase() {
        named("-converted")
    } else {
        plain
    }
}

/// Names its text in the shell's resources.
pub fn quality_name(percent: u32) -> &'static str {
    match percent {
        85.. => "Very_High",
        65.. => "High",
        40.. => "Medium",
        _ => "Compact",
    }
}

/// How many more seconds it takes, or None while that cannot be told. 0 when it is almost done.
#[allow(clippy::cast_precision_loss)] // Hours of milliseconds are exact.
pub fn seconds_left(elapsed_ms: u64, percent: f64) -> Option<u64> {
    if percent < 2.0 || elapsed_ms < 1_000 {
        return None;
    }
    let left = elapsed_ms as f64 / 1_000.0 * (100.0 - percent).max(0.0) / percent;
    #[allow(clippy::cast_possible_truncation, clippy::cast_sign_loss)] // Not below 0.
    let left = if left < 1.0 { 0 } else { left.ceil() as u64 };
    Some(left)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_conversion_never_goes_over_its_source() {
        let folder = Path::new("Music");
        let in_folder = |name: &str| folder.join(name).display().to_string();
        let source = in_folder("Song.one.MP3");
        assert_eq!(
            destination(&source, ".flac", false),
            in_folder("Song.one.flac")
        );
        assert_eq!(
            destination(&source, ".flac", true),
            in_folder("Song.one-converted.flac")
        );
        assert_eq!(
            destination(&source, ".mp3", false),
            in_folder("Song.one-converted.mp3")
        );
    }

    #[test]
    fn the_time_left_is_only_told_once_it_can_be() {
        assert_eq!(seconds_left(500, 50.0), None);
        assert_eq!(seconds_left(10_000, 1.0), None);
        assert_eq!(seconds_left(10_000, 25.0), Some(30));
        assert_eq!(seconds_left(10_000, 90.0), Some(2));
        assert_eq!(seconds_left(10_000, 99.0), Some(0));
        assert_eq!(seconds_left(10_000, 100.0), Some(0));
    }

    #[test]
    fn a_choice_with_a_picture_says_how_to_make_it() {
        for choice in choices(true).iter().chain(choices(false)) {
            assert_eq!(choice.is_video_output, !choice.video_codec.is_empty());
        }
        assert!(choices(false).iter().all(|choice| !choice.is_video_output));
        assert_eq!(
            (quality_name(85), quality_name(39)),
            ("Very_High", "Compact")
        );
    }
}
