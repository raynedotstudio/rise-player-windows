//! What an online video comes with, as yt-dlp tells it: qualities, languages, the projection of a
//! 360° video, captions, and small pictures of every part.

use std::cmp::Reverse;
use std::collections::BTreeMap;

use serde::de::IgnoredAny;
use serde::{Deserialize, Serialize};

use crate::media::spherical::Layout;

/// Larger preview pictures than this only take longer to come.
const PREVIEW_WIDTH: i64 = 320;
/// Pictures that differ by less than this are the same quality.
const SAME_SIZE: f64 = 0.05;
const LOUDNESS_WORDS: [&str; 5] = ["ultralow", "low", "medium", "high", "DRC"];

/// yt-dlp's answer about one video.
#[derive(Debug, Clone, Default, Deserialize)]
pub struct OnlineVideo {
    #[serde(default)]
    formats: Vec<Format>,
    language: Option<String>,
    #[serde(default)]
    subtitles: Option<BTreeMap<String, IgnoredAny>>,
    #[serde(default)]
    automatic_captions: Option<BTreeMap<String, Vec<CaptionFile>>>,
}

#[derive(Debug, Clone, Default, Deserialize)]
struct Format {
    /// What the player calls the track.
    #[serde(default)]
    format: String,
    format_note: Option<String>,
    protocol: Option<String>,
    language: Option<String>,
    dynamic_range: Option<String>,
    vcodec: Option<String>,
    width: Option<f64>,
    height: Option<f64>,
    fps: Option<f64>,
    rows: Option<u32>,
    columns: Option<u32>,
    fragments: Option<Vec<Fragment>>,
    url: Option<String>,
    filesize: Option<f64>,
}

#[derive(Debug, Clone, Deserialize)]
struct Fragment {
    url: Option<String>,
}

#[derive(Debug, Clone, Deserialize)]
struct CaptionFile {
    ext: Option<String>,
    url: Option<String>,
}

/// A track of the open video, as the player lists it.
#[derive(Debug, Clone, Default)]
pub struct Listed<'a> {
    pub id: i64,
    pub title: &'a str,
    pub language: &'a str,
    pub selected: bool,
    pub width: i64,
    pub height: i64,
    pub fps: f64,
}

/// One of the qualities to choose from.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Quality {
    pub track: i64,
    /// As in "1080p".
    pub lines: i64,
    pub name: String,
    /// YouTube sometimes serves no more than the first minute of a file, and never does so with a
    /// playlist. This one is there only as a file, so [`OnlineVideo::check`] has to tell.
    #[serde(skip)]
    pub is_uncertain: bool,
    #[serde(skip)]
    is_fast: bool,
    #[serde(skip)]
    is_hdr: bool,
}

/// A language the sound comes in.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Sound {
    pub track: i64,
    pub name: String,
    pub language: String,
}

/// A byte that is only served when the whole video is.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Check {
    pub url: String,
    pub at: i64,
}

/// Small pictures of the video, many to a sheet, in rows from left to right.
#[derive(Debug, Clone, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Preview {
    pub width: i64,
    pub height: i64,
    pub columns: u32,
    pub rows: u32,
    /// How much of the video each picture stands for.
    pub interval_ms: f64,
    pub sheets: Vec<String>,
}

/// How a video says it is to be shown.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Projection {
    Flat,
    Known(Layout),
    /// A 360° or 180° video. How its picture is divided between the eyes tells which.
    Mesh,
}

impl Format {
    /// A playlist of parts, and not one file. YouTube always serves all of it, and changes to it
    /// faster.
    fn is_playlist(&self) -> bool {
        self.protocol
            .as_deref()
            .is_some_and(|protocol| protocol.starts_with("m3u8"))
    }

    fn note(&self) -> impl Iterator<Item = &str> {
        let note = self.format_note.as_deref().unwrap_or("");
        note.split(',').map(str::trim)
    }

    fn is_meshed(&self) -> bool {
        !self.is_playlist() && self.note().any(|part| part == "mesh")
    }

    /// The number of lines and frames a second YouTube names it by, as in "1080p60". 360° videos
    /// have an `s` there.
    fn named_size(&self) -> Option<(i64, Option<f64>)> {
        let name = self.note().next()?.split(' ').next()?;
        let (lines, fps) = name.split_once(['p', 's'])?;
        let fps = if fps.is_empty() {
            None
        } else {
            Some(fps.parse().ok()?)
        };
        Some((lines.parse().ok()?, fps))
    }
}

impl OnlineVideo {
    pub fn parse(json: &str) -> Option<Self> {
        serde_json::from_str(json).ok()
    }

    /// The format a track was made from.
    fn format_of(&self, title: &str) -> Option<&Format> {
        // One with both a picture and sound is two tracks, which have a number added.
        let title = title
            .rsplit_once(" muxed-")
            .map_or(title, |(title, _)| title);
        self.formats
            .iter()
            .find(|format| !format.format.is_empty() && format.format == title)
    }

    /// The languages there are, each in its best version or the one that is playing. The one the
    /// video was made in comes first.
    pub fn sounds(&self, tracks: &[Listed<'_>]) -> Vec<Sound> {
        let mut found: Vec<(Sound, bool, (bool, bool, bool))> = Vec::new();
        for track in tracks {
            let format = self.format_of(track.title);
            let language = format
                .and_then(|format| format.language.as_deref())
                .or_else(|| Some(track.language).filter(|language| !language.is_empty()))
                .or(self.language.as_deref())
                .unwrap_or("");
            let parts: Vec<_> = format.map_or_else(Vec::new, |format| format.note().collect());
            // Playlists name a language in a way of their own.
            let name = match format {
                Some(format) if !format.is_playlist() => parts
                    .iter()
                    .filter(|part| !LOUDNESS_WORDS.contains(part))
                    .copied()
                    .collect::<Vec<_>>()
                    .join(", ")
                    .replace(" (default)", ""),
                _ => String::new(),
            };
            let rank = (
                !track.selected,
                !format.is_some_and(Format::is_playlist),
                parts.contains(&"DRC"),
            );
            let is_original = parts.iter().any(|part| part.contains("original"));
            let sound = Sound {
                track: track.id,
                name,
                language: language.to_owned(),
            };
            match found.iter_mut().find(|(own, ..)| own.language == language) {
                Some((own, original, best)) => {
                    let name = if own.name.is_empty() {
                        sound.name
                    } else {
                        std::mem::take(&mut own.name)
                    };
                    *original |= is_original;
                    if rank < *best {
                        own.track = sound.track;
                        *best = rank;
                    }
                    own.name = name;
                }
                None => found.push((sound, is_original, rank)),
            }
        }
        found.sort_by(|(a, a_first, _), (b, b_first, _)| {
            (Reverse(a_first), &a.name).cmp(&(Reverse(b_first), &b.name))
        });
        found.into_iter().map(|(sound, ..)| sound).collect()
    }

    /// The size of a playlist, which has no name for it. It is what the site calls the file of the
    /// same picture, which can be a few lines larger or, for a wide film, have more lines in name.
    fn size_like(&self, track: &Listed<'_>) -> Option<i64> {
        let is_near = |own: i64, other: Option<f64>| {
            other.is_some_and(|other| (own as f64 - other).abs() < other * SAME_SIZE)
        };
        let near = |format: &&Format| {
            is_near(track.width, format.width) && is_near(track.height, format.height)
        };
        let mut named = self.formats.iter().filter(near);
        named.find_map(|format| Some(format.named_size()?.0))
    }

    /// How to find out whether the files are served to their end.
    pub fn check(&self) -> Option<Check> {
        let file = self.formats.iter().rfind(|format| {
            !format.is_playlist() && format.url.is_some() && format.filesize.is_some()
        })?;
        Some(Check {
            url: file.url.clone()?,
            at: file.filesize? as i64 / 2,
        })
    }

    /// The small pictures to show while someone looks for a place in the video.
    pub fn preview(&self) -> Option<Preview> {
        let boards = self.formats.iter().filter_map(|format| {
            let fps = format.fps.filter(|fps| *fps > 0.0)?;
            let sheets: Vec<_> = format.fragments.as_ref()?.iter().collect();
            let preview = Preview {
                width: format.width? as i64,
                height: format.height? as i64,
                columns: format.columns?,
                rows: format.rows?,
                interval_ms: 1000.0 / fps,
                sheets: sheets
                    .iter()
                    .filter_map(|sheet| sheet.url.clone())
                    .collect(),
            };
            let is_whole = preview.sheets.len() == sheets.len() && !sheets.is_empty();
            let has_size =
                preview.width > 0 && preview.height > 0 && preview.columns > 0 && preview.rows > 0;
            (is_whole && has_size && preview.width <= PREVIEW_WIDTH).then_some(preview)
        });
        boards.max_by_key(|board| board.width)
    }

    pub fn projection(&self) -> Projection {
        let mut parts = self.formats.iter().flat_map(Format::note);
        let known = parts.find_map(|part| match part {
            "equi" => Some(Projection::Known(Layout::Full)),
            "equi_threed_top_bottom" => Some(Projection::Known(Layout::FullTopBottom)),
            "equi_threed_left_right" => Some(Projection::Known(Layout::FullSideBySide)),
            "mesh" => Some(Projection::Mesh),
            _ => None,
        });
        known.unwrap_or(Projection::Flat)
    }

    /// Captions made by a machine from what is said, as a language and an address. `None` when
    /// someone wrote captions in that language.
    pub fn heard_captions(&self) -> Option<(&str, &str)> {
        let captions = self.automatic_captions.as_ref()?;
        let (language, files) = captions
            .iter()
            .find_map(|(name, files)| Some((name.strip_suffix("-orig")?, files)))?;
        let is_written = self.subtitles.as_ref().is_some_and(|written| {
            written
                .keys()
                .any(|own| own.split('-').next() == language.split('-').next())
        });
        let file = files
            .iter()
            .find(|file| file.ext.as_deref() == Some("srt"))?;
        let url = file.url.as_deref()?;
        (!is_written && url.starts_with("https://")).then_some((language, url))
    }
}

/// How the eyes share the picture of a [`Projection::Mesh`] video, as mpv's `stereo-in` says it.
/// `None` until it is known. The sides are as YouTube makes them.
pub fn mesh_layout(stereo: &str) -> Option<Layout> {
    match stereo {
        "" => None,
        _ if stereo.starts_with("sbs") => Some(Layout::HalfSideBySide),
        _ if stereo.starts_with("ab") => Some(Layout::FullTopBottom),
        _ => Some(Layout::Cubemap),
    }
}

/// The qualities to choose from, best first and each once. Without what yt-dlp says, as for a
/// playlist with several, the tracks themselves tell.
pub fn qualities(video: Option<&OnlineVideo>, tracks: &[Listed<'_>]) -> Vec<Quality> {
    let mut found: Vec<(Quality, bool)> = Vec::new();
    // The playlists of a 180° video hold a flat view of it, with nothing to turn to.
    let is_turned = video.is_some_and(|video| {
        video.projection() == Projection::Mesh && video.formats.iter().any(Format::is_meshed)
    });
    for track in tracks {
        let format = video.and_then(|video| video.format_of(track.title));
        if format.is_some_and(|format| format.vcodec.as_deref() == Some("none")) {
            continue;
        }
        if is_turned && !format.is_some_and(Format::is_meshed) {
            continue;
        }
        let named = format.and_then(Format::named_size);
        let lines = named
            .map(|(lines, _)| lines)
            .or_else(|| video.and_then(|video| video.size_like(track)))
            .unwrap_or_else(|| track.width.min(track.height));
        if lines <= 0 {
            continue;
        }
        let fps = named
            .and_then(|(_, fps)| fps)
            .or_else(|| format.and_then(|format| format.fps))
            .unwrap_or(track.fps);
        let is_fast = fps > 31.0;
        let is_hdr = format
            .and_then(|format| format.dynamic_range.as_deref())
            .is_some_and(|range| range != "SDR");
        let is_playlist = format.is_some_and(Format::is_playlist);
        let quality = Quality {
            track: track.id,
            lines,
            name: name_of(lines, fps, is_hdr),
            is_uncertain: !is_playlist
                && format.is_some_and(|format| format.url.is_some() && format.filesize.is_some()),
            is_fast,
            is_hdr,
        };
        // The player lists the best version of a size first.
        match found.iter_mut().find(|(own, _)| own.name == quality.name) {
            Some((own, was_playlist)) => {
                if !*was_playlist && is_playlist {
                    (*own, *was_playlist) = (quality, true);
                }
            }
            None => found.push((quality, is_playlist)),
        }
    }
    if !found.iter().any(|(_, is_playlist)| *is_playlist) {
        // There is nothing to play instead.
        for (quality, _) in &mut found {
            quality.is_uncertain = false;
        }
    }
    found.sort_by_key(|(quality, _)| Reverse((quality.lines, quality.is_fast, quality.is_hdr)));
    found.into_iter().map(|(quality, _)| quality).collect()
}

fn name_of(lines: i64, fps: f64, is_hdr: bool) -> String {
    let fps = if fps > 31.0 {
        format!("{}", fps.round())
    } else {
        String::new()
    };
    let grade = match lines {
        _ if is_hdr => " HDR",
        4320.. => " 8K",
        2160.. => " 4K",
        1080.. => " HD",
        _ => "",
    };
    format!("{lines}p{fps}{grade}")
}

/// The quality to play with a limit on its lines: the best within it, or the smallest there is.
pub fn pick(qualities: &[Quality], limit: Option<i64>) -> Option<&Quality> {
    let limit = limit.unwrap_or(i64::MAX);
    // High dynamic range is left for someone to choose, as most screens have to tone it down.
    qualities
        .iter()
        .filter(|quality| quality.lines <= limit)
        .max_by_key(|quality| {
            let grade = (quality.lines, !quality.is_hdr, quality.is_fast);
            (!quality.is_uncertain, grade)
        })
        .or_else(|| qualities.last())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn listed(id: i64, title: &str) -> Listed<'_> {
        Listed {
            id,
            title,
            ..Listed::default()
        }
    }

    fn video(json: &str) -> OnlineVideo {
        OnlineVideo::parse(json).expect("a video")
    }

    fn names(qualities: &[Quality]) -> Vec<(&str, i64)> {
        qualities
            .iter()
            .map(|quality| (quality.name.as_str(), quality.track))
            .collect()
    }

    #[test]
    fn each_quality_is_offered_once() {
        let video = video(
            r#"{"formats":[
                {"format":"sb0 - 320x180 (storyboard)","format_note":"storyboard","vcodec":"none"},
                {"format":"136 - 720p","format_note":"720p","vcodec":"avc1","protocol":"https","width":1280,"height":720},
                {"format":"623 - m","vcodec":"vp9","protocol":"m3u8_native","fps":60.0,"dynamic_range":"SDR"},
                {"format":"303 - 1080p60","format_note":"1080p60","vcodec":"vp9","protocol":"https"},
                {"format":"399 - 1080p60","format_note":"1080p60","vcodec":"av01","protocol":"https"},
                {"format":"699 - hdr","format_note":"1080p60 HDR","vcodec":"av01","dynamic_range":"HDR10"},
                {"format":"625 - n","vcodec":"vp9","protocol":"m3u8_native"},
                {"format":"571 - 4320s","format_note":"4320s, equi","vcodec":"av01","fps":30,"url":"https://a/8k","filesize":9}
            ]}"#,
        );
        let mut playlist = listed(3, "623 - m");
        (playlist.width, playlist.height) = (1920, 1080);
        let mut narrow = listed(7, "625 - n");
        (narrow.width, narrow.height) = (1240, 698);
        let tracks = [
            listed(1, "571 - 4320s"),
            listed(2, "699 - hdr"),
            playlist,
            listed(4, "399 - 1080p60"),
            listed(5, "303 - 1080p60"),
            listed(6, "136 - 720p"),
            narrow,
        ];
        let found = qualities(Some(&video), &tracks);
        assert_eq!(
            names(&found),
            [
                ("4320p 8K", 1),
                ("1080p60 HDR", 2),
                ("1080p60 HD", 3),
                ("720p", 7)
            ]
        );
        // The one that may break off is only played when someone chooses it.
        assert!(found[0].is_uncertain && !found[1].is_uncertain);
        let check = video.check().expect("a file to check");
        assert_eq!((check.url.as_str(), check.at), ("https://a/8k", 4));
        let picked = |limit| pick(&found, limit).map(|quality| quality.track);
        assert_eq!(picked(None), Some(3));
        assert_eq!(picked(Some(2160)), Some(3));
        assert_eq!(picked(Some(1079)), Some(7));
        assert_eq!(picked(Some(144)), Some(7));
        assert_eq!(pick(&[], None), None);
    }

    #[test]
    fn a_180_degree_video_is_played_from_its_files() {
        let video = video(
            r#"{"formats":[
                {"format":"620 - m","vcodec":"vp9","protocol":"m3u8_native"},
                {"format":"313 - 2160s","format_note":"2160s, mesh","vcodec":"vp9","url":"https://a","filesize":9}
            ]}"#,
        );
        let mut flat = listed(1, "620 - m");
        (flat.width, flat.height) = (2480, 1396);
        let found = qualities(Some(&video), &[flat, listed(2, "313 - 2160s")]);
        assert_eq!(names(&found), [("2160p 4K", 2)]);
        assert!(!found[0].is_uncertain);
    }

    #[test]
    fn a_playlist_is_read_from_its_tracks() {
        let track = |id, width, height, fps| Listed {
            id,
            width,
            height,
            fps,
            ..Listed::default()
        };
        let tracks = [
            track(1, 640, 360, 25.0),
            // Filmed upright.
            track(2, 1080, 1920, 50.0),
            track(3, 0, 0, 0.0),
        ];
        assert_eq!(
            names(&qualities(None, &tracks)),
            [("1080p50 HD", 2), ("360p", 1)]
        );
    }

    #[test]
    fn each_language_is_offered_once() {
        let video = video(
            r#"{"language":"en-US","formats":[
                {"format":"234-0","format_note":"Deutsch - dubbed-auto","language":"de-DE","protocol":"m3u8_native"},
                {"format":"251-drc","format_note":"English (US) original (default), medium, DRC","language":"en-US"},
                {"format":"140-0","format_note":"German (DE), medium","language":"de-DE"},
                {"format":"250","format_note":"English (US) original (default), low","language":"en-US"},
                {"format":"251","format_note":"English (US) original (default), medium","language":"en-US"}
            ]}"#,
        );
        let mut tracks = vec![
            listed(1, "251-drc"),
            listed(2, "251"),
            listed(3, "250"),
            listed(4, "234-0"),
            listed(5, "140-0"),
        ];
        let sound = |track, name: &str, language: &str| Sound {
            track,
            name: name.into(),
            language: language.into(),
        };
        let german = sound(4, "German (DE)", "de-DE");
        assert_eq!(
            video.sounds(&tracks),
            [sound(2, "English (US) original", "en-US"), german.clone()]
        );
        tracks[2].selected = true;
        assert_eq!(
            video.sounds(&tracks),
            [sound(3, "English (US) original", "en-US"), german]
        );
    }

    #[test]
    fn a_video_says_how_it_is_projected() {
        let projection = |note: &str| {
            video(&format!(r#"{{"formats":[{{"format_note":"{note}"}}]}}"#)).projection()
        };
        assert_eq!(projection("1080p60"), Projection::Flat);
        assert_eq!(projection("2160s, equi"), Projection::Known(Layout::Full));
        assert_eq!(
            projection("2160s, equi_threed_top_bottom"),
            Projection::Known(Layout::FullTopBottom)
        );
        assert_eq!(projection("2160s60, mesh"), Projection::Mesh);
        assert_eq!(mesh_layout(""), None);
        assert_eq!(mesh_layout("sbs2l"), Some(Layout::HalfSideBySide));
        assert_eq!(mesh_layout("mono"), Some(Layout::Cubemap));
    }

    #[test]
    fn the_largest_useful_pictures_are_the_preview() {
        let board = |width: i64| {
            format!(
                r#"{{"width":{width},"height":90,"fps":0.2,"rows":3,"columns":3,
                "fragments":[{{"url":"https://a/{width}/0"}},{{"url":"https://a/{width}/1"}}]}}"#
            )
        };
        let boards = [board(160), board(320), board(640)].join(",");
        let preview = video(&format!(r#"{{"formats":[{boards}]}}"#)).preview();
        let preview = preview.expect("a preview");
        assert_eq!((preview.width, preview.interval_ms), (320, 5000.0));
        assert_eq!(preview.sheets, ["https://a/320/0", "https://a/320/1"]);
        assert_eq!(video("{}").preview(), None);
    }

    #[test]
    fn heard_captions_stand_in_for_written_ones() {
        let heard = r#""automatic_captions":{"de":[],"en-orig":[
            {"ext":"vtt","url":"https://a/vtt"},{"ext":"srt","url":"https://a/srt"}]}"#;
        assert_eq!(
            video(&format!("{{{heard}}}")).heard_captions(),
            Some(("en", "https://a/srt"))
        );
        let written = format!(r#"{{"subtitles":{{"en-GB":[]}},{heard}}}"#);
        assert_eq!(video(&written).heard_captions(), None);
        assert_eq!(video("{}").heard_captions(), None);
    }
}
