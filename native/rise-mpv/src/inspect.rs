//! What a file holds besides its tags: its streams, chapters and container.

use std::path::Path;
use std::time::{Duration, Instant};

use rise_core::media::spherical::{self, Layout};
use serde::Serialize;
use serde_json::{Map, Value};

use crate::{stream, Event, Mpv, MpvError};

/// How long a file on a slow drive may take to open, and its first picture after that.
const TO_OPEN: Duration = Duration::from_secs(15);
const TO_DECODE: Duration = Duration::from_secs(4);

/// 0 and blank are not known.
#[derive(Debug, Clone, Default, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Inspection {
    pub container: String,
    pub duration_ms: u64,
    /// The program that wrote it.
    pub encoder: String,
    /// Of a video that is seen from inside.
    pub projection: Option<Layout>,
    /// How far around it shows; 0 for an ordinary video.
    pub degrees: u32,
    pub is_3d: bool,
    /// When it was recorded or written, as the file says it.
    pub created: String,
    pub video: Vec<Video>,
    pub audio: Vec<Audio>,
    pub subtitles: Vec<Subtitle>,
    pub chapters: Vec<Chapter>,
}

#[derive(Debug, Clone, Default, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Video {
    pub title: String,
    pub language: String,
    pub codec: String,
    pub profile: String,
    pub width: u32,
    pub height: u32,
    /// `16:9`, or `2.39:1`.
    pub aspect: String,
    pub frames_per_second: f64,
    pub kbps: u32,
    pub bit_depth: u32,
    /// `4:2:0`.
    pub chroma: String,
    /// `SDR`, `HDR10`, `HLG` or `Dolby Vision`.
    pub range: String,
    pub primaries: String,
    pub transfer: String,
    pub matrix: String,
    /// `limited` or `full`.
    pub levels: String,
    /// In nits.
    pub peak: u32,
    pub rotation: u32,
}

#[derive(Debug, Clone, Default, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Audio {
    pub title: String,
    pub language: String,
    pub codec: String,
    pub profile: String,
    pub channels: u32,
    /// `Stereo`, `5.1`.
    pub layout: String,
    pub sample_rate: u32,
    pub kbps: u32,
    pub is_default: bool,
}

#[derive(Debug, Clone, Default, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Subtitle {
    pub title: String,
    pub language: String,
    pub codec: String,
    pub is_default: bool,
    pub is_forced: bool,
    pub is_for_deaf: bool,
}

#[derive(Debug, Clone, Default, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Chapter {
    pub title: String,
    pub start_ms: u64,
}

fn text(from: &Value, name: &str) -> String {
    from[name].as_str().unwrap_or_default().trim().to_owned()
}

#[allow(clippy::cast_possible_truncation, clippy::cast_sign_loss)] // Held to what fits.
fn whole(number: f64) -> u32 {
    number.round().clamp(0.0, f64::from(u32::MAX)) as u32
}

fn number(from: &Value, name: &str) -> f64 {
    from[name].as_f64().unwrap_or(0.0)
}

fn milliseconds(seconds: f64) -> u64 {
    whole(seconds * 1000.0).into()
}

/// A date as the file says it. Many files that do not know it say the first their format can hold.
fn written(date: String) -> String {
    let year = date.split('-').next().and_then(|year| year.parse().ok());
    if year.is_some_and(|year: u32| year > 1971) {
        date
    } else {
        String::new()
    }
}

/// The name people know a codec by. mpv's own is long, or an abbreviation.
fn codec_of(track: &Value) -> String {
    let codec = text(track, "codec");
    let known = match codec.as_str() {
        "h264" => "H.264 (AVC)",
        "hevc" => "H.265 (HEVC)",
        "vvc" => "H.266 (VVC)",
        "av1" => "AV1",
        "vp8" => "VP8",
        "vp9" => "VP9",
        "mpeg1video" => "MPEG-1",
        "mpeg2video" => "MPEG-2",
        "mpeg4" => "MPEG-4 Part 2",
        "prores" => "Apple ProRes",
        "dnxhd" => "Avid DNxHD",
        "mjpeg" => "Motion JPEG",
        "wmv1" => "WMV 7",
        "wmv2" => "WMV 8",
        "wmv3" => "WMV 9",
        "vc1" => "VC-1",
        "theora" => "Theora",
        "aac" => "AAC",
        "ac3" => "Dolby Digital (AC-3)",
        "eac3" => "Dolby Digital Plus (E-AC-3)",
        "ac4" => "Dolby AC-4",
        "truehd" => "Dolby TrueHD",
        "dts" => "DTS",
        "flac" => "FLAC",
        "alac" => "Apple Lossless",
        "mp3" => "MP3",
        "mp2" => "MP2",
        "opus" => "Opus",
        "vorbis" => "Vorbis",
        "wmav1" | "wmav2" => "WMA",
        "wmapro" => "WMA Pro",
        "wmalossless" => "WMA Lossless",
        "subrip" => "SubRip",
        "ass" | "ssa" => "SubStation Alpha",
        "mov_text" => "Timed text",
        "webvtt" => "WebVTT",
        "hdmv_pgs_subtitle" => "Blu-ray (PGS)",
        "dvd_subtitle" => "DVD (VobSub)",
        "dvb_subtitle" => "DVB",
        "eia_608" => "Closed captions",
        "" => "",
        pcm if pcm.starts_with("pcm_") => "PCM",
        _ => {
            let long = text(track, "codec-desc");
            return if long.is_empty() { codec } else { long };
        }
    };
    known.to_owned()
}

/// The code of a language. Films often have the older ones, which nothing else knows.
fn language_of(track: &Value) -> String {
    let code = text(track, "lang");
    let newer = match code.as_str() {
        "und" | "mis" | "zxx" => "",
        "alb" => "sq",
        "arm" => "hy",
        "baq" => "eu",
        "bur" => "my",
        "chi" => "zh",
        "cze" => "cs",
        "dut" => "nl",
        "fre" => "fr",
        "geo" => "ka",
        "ger" => "de",
        "gre" => "el",
        "ice" => "is",
        "mac" => "mk",
        "mao" => "mi",
        "may" => "ms",
        "per" => "fa",
        "rum" => "ro",
        "slo" => "sk",
        "tib" => "bo",
        "wel" => "cy",
        _ => return code,
    };
    newer.to_owned()
}

/// The shape of a picture as it is shown.
fn aspect_of(width: u32, height: u32) -> String {
    const USUAL: [(f64, &str); 8] = [
        (16.0 / 9.0, "16:9"),
        (9.0 / 16.0, "9:16"),
        (4.0 / 3.0, "4:3"),
        (3.0 / 4.0, "3:4"),
        (1.0, "1:1"),
        (3.0 / 2.0, "3:2"),
        (2.0, "2:1"),
        (16.0 / 10.0, "16:10"),
    ];
    if width == 0 || height == 0 {
        return String::new();
    }
    let shape = f64::from(width) / f64::from(height);
    // Codecs round sizes to a few pixels.
    let usual = USUAL
        .iter()
        .find(|(usual, _)| (shape / usual - 1.0).abs() < 0.01);
    usual.map_or_else(|| format!("{shape:.2}:1"), |(_, name)| (*name).to_owned())
}

/// The bits and the chroma of `yuv420p10le`.
fn pixels_of(format: &str) -> (u32, &'static str) {
    let chroma = ["420", "422", "444", "440", "411", "410"]
        .into_iter()
        .zip(["4:2:0", "4:2:2", "4:4:4", "4:4:0", "4:1:1", "4:1:0"])
        .find(|(digits, _)| format.contains(digits));
    let chroma = match (chroma, format) {
        (Some((_, chroma)), _) => chroma,
        (None, "nv12" | "nv21") => "4:2:0",
        (None, f) if f.starts_with("p01") => "4:2:0",
        _ => "",
    };
    let bits = ["16", "14", "12", "10", "9"].into_iter().find(|bits| {
        let start = format.trim_end_matches("le").trim_end_matches("be");
        start.ends_with(&format!("p{bits}")) || start == format!("p0{bits}")
    });
    let bits = bits.and_then(|bits| bits.parse().ok());
    (
        bits.unwrap_or(if chroma.is_empty() { 0 } else { 8 }),
        chroma,
    )
}

/// The names of the standards, from mpv's.
fn standard(name: &str) -> String {
    match name {
        "" | "auto" => String::new(),
        "pq" => "PQ (ST 2084)".into(),
        "hlg" => "HLG".into(),
        "srgb" => "sRGB".into(),
        "dci-p3" => "DCI-P3".into(),
        "display-p3" => "Display P3".into(),
        "dolbyvision" => "Dolby Vision".into(),
        "bt.2020-ncl" => "BT.2020 NCL".into(),
        "bt.2020-cl" => "BT.2020 CL".into(),
        "smpte-240m" => "SMPTE 240M".into(),
        other => other.to_uppercase(),
    }
}

fn layout_of(channels: u32, layout: &str) -> String {
    match (channels, layout) {
        (1, _) => "Mono".into(),
        (2, _) => "Stereo".into(),
        (_, layout) if layout.starts_with(|c: char| c.is_ascii_digit()) => {
            // `5.1(side)` places the same speakers a little differently.
            layout.split('(').next().unwrap_or(layout).to_owned()
        }
        _ => String::new(),
    }
}

fn container_of(format: &str, brand: &str, path: &str) -> String {
    let extension = Path::new(path)
        .extension()
        .and_then(|extension| extension.to_str())
        .unwrap_or_default()
        .to_lowercase();
    match format {
        f if f.contains("mp4") && brand.trim() == "qt" => "QuickTime".into(),
        f if f.contains("mp4") => "MPEG-4".into(),
        "mkv" | "matroska" | "matroska,webm" if extension == "webm" => "WebM".into(),
        "mkv" | "matroska" | "matroska,webm" => "Matroska".into(),
        "avi" => "AVI".into(),
        "asf" => "Windows Media".into(),
        "mpegts" => "MPEG transport stream".into(),
        "mpeg" => "MPEG program stream".into(),
        "ogg" => "Ogg".into(),
        "flv" => "Flash Video".into(),
        other => other.to_uppercase(),
    }
}

/// A member of the file's own details, whatever the case of its name.
fn named(metadata: &Map<String, Value>, name: &str) -> String {
    let found = metadata
        .iter()
        .find(|(key, _)| key.eq_ignore_ascii_case(name));
    found
        .and_then(|(_, value)| value.as_str())
        .unwrap_or_default()
        .to_owned()
}

fn video_of(track: &Value, picture: &Value) -> Video {
    let format = text(picture, "hw-pixelformat");
    let format = if format.is_empty() {
        text(picture, "pixelformat")
    } else {
        format
    };
    let (bit_depth, chroma) = pixels_of(&format);
    let (width, height) = (number(track, "demux-w"), number(track, "demux-h"));
    let shown = match (number(picture, "dw"), number(picture, "dh")) {
        (w, h) if w > 0.0 && h > 0.0 => (w, h),
        _ => (width, height),
    };
    let transfer = text(picture, "gamma");
    let is_dolby =
        track["dolby-vision-profile"].is_number() || text(picture, "colormatrix") == "dolbyvision";
    let range = match transfer.as_str() {
        _ if is_dolby => "Dolby Vision",
        "pq" => "HDR10",
        "hlg" => "HLG",
        "" => "",
        _ => "SDR",
    };
    Video {
        title: text(track, "title"),
        language: language_of(track),
        codec: codec_of(track),
        profile: text(track, "codec-profile"),
        width: whole(width),
        height: whole(height),
        aspect: aspect_of(whole(shown.0), whole(shown.1)),
        frames_per_second: number(track, "demux-fps"),
        kbps: whole(number(track, "demux-bitrate") / 1000.0),
        bit_depth,
        chroma: chroma.to_owned(),
        range: range.to_owned(),
        primaries: standard(&text(picture, "primaries")),
        transfer: standard(&transfer),
        matrix: standard(&text(picture, "colormatrix")),
        levels: text(picture, "colorlevels"),
        peak: if range == "SDR" {
            0
        } else {
            whole(number(picture, "max-luma"))
        },
        rotation: whole(number(track, "demux-rotation")),
    }
}

fn audio_of(track: &Value) -> Audio {
    let channels = whole(number(track, "demux-channel-count"));
    Audio {
        title: text(track, "title"),
        language: language_of(track),
        codec: codec_of(track),
        profile: text(track, "codec-profile"),
        channels,
        layout: layout_of(channels, &text(track, "demux-channels")),
        sample_rate: whole(number(track, "demux-samplerate")),
        kbps: whole(number(track, "demux-bitrate") / 1000.0),
        is_default: track["default"] == true,
    }
}

fn subtitle_of(track: &Value) -> Subtitle {
    Subtitle {
        title: text(track, "title"),
        language: language_of(track),
        codec: codec_of(track),
        is_default: track["default"] == true,
        is_forced: track["forced"] == true,
        is_for_deaf: track["hearing-impaired"] == true,
    }
}

/// Puts together what mpv answered.
fn describe(
    path: &str,
    format: &str,
    tracks: &Value,
    picture: &Value,
    chapters: &Value,
    metadata: &Map<String, Value>,
) -> Inspection {
    let none = Vec::new();
    let tracks = tracks.as_array().unwrap_or(&none);
    let kind = |name: &'static str| {
        tracks
            .iter()
            .filter(move |t| t["type"] == name && t["external"] != true)
    };
    // A cover is a track of one picture.
    let films = kind("video").filter(|t| t["image"] != true && t["albumart"] != true);
    let chapters = chapters.as_array().unwrap_or(&none);
    Inspection {
        container: container_of(format, &named(metadata, "major_brand"), path),
        // FFmpeg adds who encoded an MP4 to it.
        encoder: named(metadata, "encoder")
            .split(';')
            .next()
            .unwrap_or_default()
            .to_owned(),
        created: written(named(metadata, "creation_time")),
        video: films
            .enumerate()
            // Only the first was decoded.
            .map(|(at, t)| video_of(t, if at == 0 { picture } else { &Value::Null }))
            .collect(),
        audio: kind("audio").map(audio_of).collect(),
        subtitles: kind("sub").map(subtitle_of).collect(),
        chapters: chapters
            .iter()
            .map(|chapter| Chapter {
                title: text(chapter, "title"),
                start_ms: milliseconds(number(chapter, "time")),
            })
            .collect(),
        ..Inspection::default()
    }
}

/// Waits until `is_there`, or the time is up, which only leaves things unknown.
fn wait_for(
    mpv: &Mpv,
    time: Duration,
    is_there: impl Fn(&Event) -> bool,
) -> Result<bool, MpvError> {
    let until = Instant::now() + time;
    while Instant::now() < until {
        match mpv.wait_event(0.1) {
            Event::Broken(_, error) => return Err(error),
            Event::Ended(_) | Event::Shutdown => return Ok(false),
            event if is_there(&event) => return Ok(true),
            _ => {}
        }
    }
    Ok(false)
}

/// Opens a file without playing it, and looks at its first picture for what only that says.
///
/// # Errors
/// mpv is missing, or cannot open the file.
pub fn inspect(library: &Path, path: &str) -> Result<Inspection, MpvError> {
    let options = [
        ("config", "no"),
        ("terminal", "no"),
        ("vo", "null"),
        ("ao", "null"),
        ("pause", "yes"),
        ("aid", "no"),
        ("sid", "no"),
        ("hwdec", "no"),
        ("vd-lavc-threads", "1"),
        ("demuxer-max-bytes", "8MiB"),
    ];
    let optional = [("ytdl", "no"), ("load-scripts", "no"), ("sub-auto", "no")];
    let mpv = Mpv::new(library, &options, &optional)?;
    mpv.command(&["loadfile", &stream::address_for(path), "replace"])?;
    if !wait_for(&mpv, TO_OPEN, |event| matches!(event, Event::FileLoaded))? {
        return Err(MpvError::Api(-1, "the file did not open".to_owned()));
    }
    let json = |name: &str| serde_json::from_str::<Value>(&mpv.text(name)).unwrap_or(Value::Null);
    if json("current-tracks/video").is_object() {
        // A picture that cannot be decoded still has the rest shown.
        let _ = wait_for(&mpv, TO_DECODE, |event| {
            matches!(event, Event::VideoReconfig) && !mpv.text("video-params").is_empty()
        });
    }
    let metadata = match json("metadata") {
        Value::Object(metadata) => metadata,
        _ => Map::new(),
    };
    let mut found = describe(
        path,
        &mpv.text("file-format"),
        &json("track-list"),
        &json("video-params"),
        &json("chapter-list"),
        &metadata,
    );
    found.projection = spherical::layout_of(Path::new(path));
    if let Some(layout) = found.projection {
        found.degrees = if layout.is_half() { 180 } else { 360 };
        found.is_3d = layout.is_3d();
    }
    found.duration_ms = milliseconds(mpv.number("duration").unwrap_or(0.0));
    Ok(found)
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    #[test]
    fn a_date_nobody_set_is_none() {
        let real = "2021-05-01T10:00:00.000000Z";
        assert_eq!(written(real.into()), real);
        assert_eq!(written("1970-01-01T00:00:00Z".into()), "");
        assert_eq!(written("1904-01-01T00:00:00Z".into()), "");
        assert_eq!(written("soon".into()), "");
    }

    #[test]
    fn a_film_is_described_in_the_names_people_know() {
        let tracks = json!([
            {"type": "video", "codec": "hevc", "codec-profile": "Main 10", "demux-w": 3840,
             "demux-h": 1608, "demux-fps": 23.976, "demux-bitrate": 18_000_400},
            {"type": "video", "codec": "png", "image": true, "albumart": true},
            {"type": "audio", "codec": "eac3", "lang": "eng", "demux-channel-count": 6,
             "demux-channels": "5.1(side)", "demux-samplerate": 48000, "default": true},
            {"type": "audio", "codec": "pcm_s16le", "demux-channel-count": 2, "external": true},
            {"type": "sub", "codec": "subrip", "lang": "fre", "forced": true}
        ]);
        let picture = json!({"pixelformat": "yuv420p10le", "dw": 3840, "dh": 1608, "gamma": "pq",
            "primaries": "bt.2020", "colormatrix": "bt.2020-ncl", "colorlevels": "limited",
            "max-luma": 1000.0});
        let chapters = json!([{"title": "Opening", "time": 0.0}, {"time": 61.5}]);
        let metadata = json!({"ENCODER": "Lavf"});
        let film = describe(
            "a.mkv",
            "mkv",
            &tracks,
            &picture,
            &chapters,
            metadata.as_object().expect("an object"),
        );
        assert_eq!(film.container, "Matroska");
        assert_eq!(film.encoder, "Lavf");
        assert_eq!(film.video.len(), 1);
        let video = &film.video[0];
        assert_eq!(video.codec, "H.265 (HEVC)");
        assert_eq!((video.bit_depth, video.chroma.as_str()), (10, "4:2:0"));
        assert_eq!((video.range.as_str(), video.peak), ("HDR10", 1000));
        assert_eq!((video.aspect.as_str(), video.kbps), ("2.39:1", 18_000));
        assert_eq!(film.audio.len(), 1);
        assert_eq!(film.audio[0].layout, "5.1");
        assert_eq!(film.subtitles[0].language, "fr");
        assert!(film.audio[0].is_default && film.subtitles[0].is_forced);
        assert_eq!(film.chapters[1].start_ms, 61_500);
    }

    #[test]
    fn a_picture_says_its_shape_and_bits() {
        assert_eq!(aspect_of(1920, 1080), "16:9");
        assert_eq!(aspect_of(1080, 1920), "9:16");
        assert_eq!(aspect_of(1920, 1088), "16:9");
        assert_eq!(aspect_of(0, 1088), "");
        assert_eq!(pixels_of("yuv420p"), (8, "4:2:0"));
        assert_eq!(pixels_of("yuv444p12le"), (12, "4:4:4"));
        assert_eq!(pixels_of("p010"), (10, "4:2:0"));
        assert_eq!(pixels_of("rgb24"), (0, ""));
    }
}
