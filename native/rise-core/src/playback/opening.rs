//! What happens when someone opens something: whether it can be played, and as what.

use std::path::Path;

use serde::Serialize;

use crate::media::formats::{extension_of, is_picture_file};
use crate::media::source::{self, is, kinds_of, StreamProblem};
use crate::streaming::links;
use crate::{CoreError, CoreResult};

/// Why nothing is opened.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum Refusal {
    NothingGiven,
    /// Streaming is switched off in the settings.
    StreamingIsOff,
    /// One of the items is nothing the player knows.
    Unsupported,
    NotAnAddress,
    HasCredentials,
    /// YouTube needs yt-dlp, which is not there.
    NeedsYtDlp,
}

impl From<StreamProblem> for Refusal {
    fn from(problem: StreamProblem) -> Self {
        match problem {
            StreamProblem::NotAnAddress => Self::NotAnAddress,
            StreamProblem::HasCredentials => Self::HasCredentials,
        }
    }
}

/// What to do with the items that were opened.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(
    rename_all = "camelCase",
    rename_all_fields = "camelCase",
    tag = "does"
)]
pub enum Opening {
    Refuse {
        why: Refusal,
    },
    /// Look up the songs behind a music service's link.
    LookUp {
        link: String,
    },
    /// Read a whole audio CD, and play its tracks.
    ReadDisc {
        device: String,
    },
    Play {
        paths: Vec<String>,
        /// Whether the other media files in the folder follow the one that was opened.
        fills_from_folder: bool,
    },
}

/// Whether a link stands for songs that have to be looked up.
pub fn is_collection_link(path: &str) -> bool {
    links::is_apple_music_url(path) || links::try_parse_spotify_url(path).is_some()
}

/// Decides what opening these does. `wants_folder` is whether one file may bring its folder.
pub fn plan(paths: Vec<String>, is_streaming_on: bool, wants_folder: bool) -> Opening {
    let refuse = |why| Opening::Refuse { why };
    if paths.is_empty() {
        return refuse(Refusal::NothingGiven);
    }
    let is_online = |path: &String| is_collection_link(path) || kinds_of(path) & is::ONLINE != 0;
    if !is_streaming_on && paths.iter().any(is_online) {
        return refuse(Refusal::StreamingIsOff);
    }
    if paths.iter().any(|path| kinds_of(path) & is::SUPPORTED == 0) {
        return refuse(Refusal::Unsupported);
    }
    let tidied = paths.into_iter().map(|path| {
        if kinds_of(&path) & is::STREAM == 0 {
            Ok(path)
        } else {
            source::validate_stream(&path)
        }
    });
    let paths = match tidied.collect::<Result<Vec<_>, _>>() {
        Ok(paths) => paths,
        Err(problem) => return refuse(problem.into()),
    };
    let [only] = &paths[..] else {
        return Opening::Play {
            paths,
            fills_from_folder: false,
        };
    };
    if is_collection_link(only) {
        return Opening::LookUp { link: only.clone() };
    }
    if let Some(device) = whole_audio_cd(only) {
        return Opening::ReadDisc { device };
    }
    let is_file = kinds_of(only) & is::DISC == 0 && Path::new(only).is_absolute();
    Opening::Play {
        fills_from_folder: wants_folder && is_file,
        paths,
    }
}

fn is_audio_cd(path: &str) -> bool {
    let scheme = path.get(.."cdda://".len());
    scheme.is_some_and(|scheme| scheme.eq_ignore_ascii_case("cdda://"))
}

/// The drive of an address that names an audio CD but none of its tracks.
fn whole_audio_cd(path: &str) -> Option<String> {
    let disc = source::disc_of(path);
    if !is_audio_cd(path) || disc.track.is_some() {
        return None;
    }
    // Only a real drive: this is opened as a device.
    source::drive_name(&disc.device?)
}

/// Why a song in the queue cannot start, going by its path alone. `None` when it can be tried.
pub fn obstacle(path: &str, is_streaming_on: bool, has_yt_dlp: bool) -> Option<Refusal> {
    let kinds = kinds_of(path);
    if !is_streaming_on && kinds & is::ONLINE != 0 {
        Some(Refusal::StreamingIsOff)
    } else if !has_yt_dlp && kinds & is::YOUTUBE != 0 {
        Some(Refusal::NeedsYtDlp)
    } else {
        None
    }
}

/// How the player opens an item.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum MediaKind {
    File,
    Stream,
    /// A song on a video site, of which only the sound is wanted.
    Music,
    /// A DVD or Blu-ray.
    Disc,
    AudioCd,
}

/// What the player opens for a path.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Item {
    pub kind: MediaKind,
    pub path: String,
    /// The drive or image file of a disc.
    pub device: Option<String>,
    /// Whether it has a picture, as far as its name tells. A stream has to be opened to know.
    pub is_video: bool,
}

pub fn item_of(path: &str) -> CoreResult<Item> {
    let kinds = kinds_of(path);
    let item = |kind, path: &str| Item {
        kind,
        path: path.to_owned(),
        device: None,
        is_video: kind == MediaKind::Disc || kind == MediaKind::File && is_picture_file(path),
    };
    Ok(if kinds & is::YOUTUBE_MUSIC != 0 {
        item(MediaKind::Music, path)
    } else if kinds & is::STREAM != 0 {
        item(MediaKind::Stream, path)
    } else if is_audio_cd(path) {
        if source::disc_of(path).track.is_none() {
            let message = "The address of the audio CD does not name a track.";
            return Err(CoreError::Refused(message.to_owned()));
        }
        item(MediaKind::AudioCd, path)
    } else if kinds & is::DISC != 0 {
        let disc = source::disc_of(path);
        Item {
            device: disc.device,
            ..item(MediaKind::Disc, &disc.address)
        }
    } else if extension_of(path).eq_ignore_ascii_case(".iso") {
        Item {
            device: Some(path.to_owned()),
            ..item(
                MediaKind::Disc,
                &format!("{}://", source::image_scheme(path)),
            )
        }
    } else {
        item(MediaKind::File, path)
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    const FILE: &str = if cfg!(windows) { r"C:\a.mp3" } else { "/a.mp3" };
    const ALBUM: &str = "https://music.apple.com/us/album/a/1440857781";

    fn planned(paths: &[&str], is_streaming_on: bool) -> Opening {
        let paths = paths.iter().map(|&path| path.to_owned()).collect();
        plan(paths, is_streaming_on, true)
    }

    #[test]
    fn what_cannot_be_played_is_refused() {
        for (paths, is_streaming_on, why) in [
            (&[][..], true, Refusal::NothingGiven),
            (
                &[FILE, "https://a.com/b.mp3"],
                false,
                Refusal::StreamingIsOff,
            ),
            (&["applemusic://song/1"], false, Refusal::StreamingIsOff),
            (&[ALBUM], false, Refusal::StreamingIsOff),
            (&[FILE, "notes.txt"], true, Refusal::Unsupported),
            (
                &["https://me:secret@a.com/b.mp3"],
                true,
                Refusal::HasCredentials,
            ),
        ] {
            assert_eq!(
                planned(paths, is_streaming_on),
                Opening::Refuse { why },
                "{paths:?}"
            );
        }
    }

    #[test]
    fn one_item_can_stand_for_more() {
        let play = |paths: &[&str], fills_from_folder| Opening::Play {
            paths: paths.iter().map(|&path| path.to_owned()).collect(),
            fills_from_folder,
        };
        assert_eq!(planned(&[FILE], false), play(&[FILE], true));
        assert_eq!(planned(&[FILE, FILE], true), play(&[FILE, FILE], false));
        assert_eq!(planned(&["a.mp3"], true), play(&["a.mp3"], false));
        assert_eq!(
            planned(&[" https://a.com/b.mp3 "], true),
            play(&["https://a.com/b.mp3"], false)
        );
        assert_eq!(
            planned(&[ALBUM], true),
            Opening::LookUp { link: ALBUM.into() }
        );
        // Among others it is left for the player to refuse.
        assert_eq!(planned(&[ALBUM, FILE], true), play(&[ALBUM, FILE], false));
        let device = "E:".to_owned();
        assert_eq!(
            planned(&["cdda://?device=e:"], true),
            Opening::ReadDisc { device }
        );
        for disc in ["cdda://?device=E:&track=2", "cdda://", "dvd://?device=E:"] {
            assert_eq!(planned(&[disc], true), play(&[disc], false));
        }
        assert_eq!(
            serde_json::to_string(&planned(&[FILE, FILE], true)).ok(),
            Some(format!(
                r#"{{"does":"play","paths":[{0},{0}],"fillsFromFolder":false}}"#,
                serde_json::Value::from(FILE)
            ))
        );
    }

    #[test]
    fn a_queued_song_can_meet_an_obstacle() {
        let video = "https://www.youtube.com/watch?v=a";
        assert_eq!(obstacle(video, true, false), Some(Refusal::NeedsYtDlp));
        assert_eq!(obstacle(video, false, false), Some(Refusal::StreamingIsOff));
        assert_eq!(obstacle(video, true, true), None);
        assert_eq!(obstacle(FILE, false, false), None);
    }

    #[test]
    fn each_path_opens_as_its_kind() {
        for (path, kind, opened, device, is_video) in [
            ("a.mp3", MediaKind::File, "a.mp3", None, false),
            ("a.MKV", MediaKind::File, "a.MKV", None, true),
            ("a.iso", MediaKind::Disc, "dvd://", Some("a.iso"), true),
            (
                "bd://?device=E:",
                MediaKind::Disc,
                "bd://",
                Some("E:"),
                true,
            ),
            ("dvd://", MediaKind::Disc, "dvd://", None, true),
            (
                "cdda://?device=E:&track=2",
                MediaKind::AudioCd,
                "cdda://?device=E:&track=2",
                None,
                false,
            ),
            (
                "https://a.com/b.mp4",
                MediaKind::Stream,
                "https://a.com/b.mp4",
                None,
                false,
            ),
            (
                "https://music.youtube.com/watch?v=a",
                MediaKind::Music,
                "https://music.youtube.com/watch?v=a",
                None,
                false,
            ),
        ] {
            let expected = Item {
                kind,
                path: opened.into(),
                device: device.map(Into::into),
                is_video,
            };
            assert_eq!(item_of(path).ok(), Some(expected), "{path}");
        }
        assert!(item_of("cdda://?device=E:").is_err());
    }
}
