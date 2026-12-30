//! What is asked of mpv for each kind of item, and what is told of it once it is open.

use rise_core::media::source::display_name;
use rise_core::playback::opening::{item_of, Item, MediaKind};
use serde::{Deserialize, Serialize};

use crate::player::{Direct, Kind, LoadError, LoadRequest, Loaded, Player, QualityLimit};

/// The media behind a page, as an extractor found it.
#[derive(Debug, Clone, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Found {
    pub url: String,
    #[serde(default)]
    pub referrer: Option<String>,
}

/// Something to open, and how the listener wants it. Only what goes with its kind is used.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Asked {
    /// What the queue knows it by.
    pub path: String,
    /// Where the media of a stream is, when that is not its own address.
    pub found: Option<Found>,
    /// The sound of a song on a video site, when that was looked up ahead of time.
    pub direct: Option<Direct>,
    /// Whether a disc starts with its menu, if it has one, and not with its longest film.
    pub disc_menu: bool,
    pub position_ms: i64,
    pub paused: bool,
    /// Preferred languages, as mpv's `alang` and `slang`. `None` leaves them as they are.
    pub audio_languages: Option<String>,
    pub subtitle_languages: Option<String>,
    /// Which quality an online video starts in.
    pub quality: QualityLimit,
}

/// An item that is open.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Opened {
    /// What it was opened as.
    pub path: String,
    /// Its own title, or else its name.
    pub title: String,
    /// Whether it has a picture that moves. A file goes by its name and by what it says of itself,
    /// as the cover in a song is a picture to mpv too.
    pub is_video: bool,
    #[serde(flatten)]
    pub loaded: Loaded,
}

impl Player {
    /// Opens something the way its kind is opened. Otherwise as [`Player::load`].
    pub fn open_item(&self, asked: Asked) -> Result<Opened, LoadError> {
        let item = item_of(&asked.path).map_err(|error| LoadError::Failed(error.to_string()))?;
        let name = display_name(&asked.path);
        let request = request(
            &item,
            Asked {
                quality: self.limited(asked.quality),
                ..asked
            },
        );
        // Read while mpv opens the file, and kept for whoever asks for the cover next.
        let cover = self.covers().begin(&request.path);
        let mut opened = told(&item, request.path.clone(), &name, self.load(&request)?);
        let cover = cover.and_then(|reading| reading.join().ok());
        opened.is_video |= cover.is_some_and(|cover| cover.is_video);
        Ok(opened)
    }
}

fn request(item: &Item, asked: Asked) -> LoadRequest {
    let any = LoadRequest {
        path: item.path.clone(),
        position_ms: asked.position_ms,
        paused: asked.paused,
        quality: asked.quality,
        ..LoadRequest::default()
    };
    match item.kind {
        MediaKind::AudioCd => LoadRequest {
            kind: Kind::AudioCd,
            ..any
        },
        // The song keeps its page as what it is known by; the address only plays it.
        MediaKind::Music => LoadRequest {
            kind: Kind::Music,
            direct: asked.direct,
            ..any
        },
        MediaKind::Stream => {
            let any = LoadRequest {
                kind: Kind::Stream,
                ..any
            };
            match asked.found {
                Some(found) => LoadRequest {
                    path: found.url,
                    referrer: found.referrer.unwrap_or_default(),
                    ..any
                },
                None => any,
            }
        }
        // It is known by what was opened, and mpv opens it by a short address.
        MediaKind::Disc => LoadRequest {
            kind: Kind::Disc,
            path: asked.path,
            url: Some(item.path.clone()),
            device: item.device.clone(),
            disc_menu: asked.disc_menu,
            audio_languages: asked.audio_languages,
            subtitle_languages: asked.subtitle_languages,
            ..any
        },
        MediaKind::File => LoadRequest {
            audio_languages: asked.audio_languages,
            subtitle_languages: asked.subtitle_languages,
            ..any
        },
    }
}

fn told(item: &Item, path: String, name: &str, loaded: Loaded) -> Opened {
    let is_online = matches!(item.kind, MediaKind::Stream | MediaKind::Music);
    let known = &loaded.metadata;
    // What mpv makes up for a stream is a piece of its address.
    let made_up = if is_online { "" } else { &known.media_title };
    let title = [&known.title, made_up, name]
        .into_iter()
        .find(|title| !title.trim().is_empty())
        .unwrap_or_default()
        .to_owned();
    Opened {
        path,
        title,
        is_video: match item.kind {
            MediaKind::Stream => loaded.features.video > 0,
            _ => item.is_video,
        },
        loaded,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::player::{Features, Metadata};

    fn asked(path: &str) -> Asked {
        Asked {
            path: path.into(),
            found: Some(Found {
                url: "https://cdn/a.m3u8".into(),
                referrer: Some("https://page/".into()),
            }),
            direct: Some(Direct {
                url: "https://direct/a".into(),
                user_agent: None,
            }),
            disc_menu: true,
            position_ms: 5,
            audio_languages: Some("nl".into()),
            ..Asked::default()
        }
    }

    fn requested(path: &str) -> LoadRequest {
        request(&item_of(path).expect("an item"), asked(path))
    }

    #[test]
    fn each_kind_is_asked_for_in_its_own_way() {
        let file = requested("a.mkv");
        assert_eq!((file.kind, &file.path[..]), (Kind::File, "a.mkv"));
        assert_eq!(file.audio_languages.as_deref(), Some("nl"));
        assert!(file.direct.is_none() && file.referrer.is_empty() && !file.disc_menu);

        let song = requested("https://music.youtube.com/watch?v=a");
        assert_eq!(song.kind, Kind::Music);
        assert_eq!(song.path, "https://music.youtube.com/watch?v=a");
        assert!(song.direct.is_some() && song.audio_languages.is_none());

        let stream = requested("https://a.com/watch");
        assert_eq!(stream.kind, Kind::Stream);
        assert_eq!(stream.path, "https://cdn/a.m3u8");
        assert_eq!(stream.referrer, "https://page/");
        assert!(stream.direct.is_none());

        let disc = requested("a.iso");
        assert_eq!((disc.kind, &disc.path[..]), (Kind::Disc, "a.iso"));
        assert_eq!(disc.url.as_deref(), Some("dvd://"));
        assert_eq!(disc.device.as_deref(), Some("a.iso"));
        assert!(disc.disc_menu && disc.position_ms == 5);
    }

    #[test]
    fn a_stream_is_not_called_by_its_address() {
        let loaded = |title: &str, video| Loaded {
            features: Features {
                video,
                ..Features::default()
            },
            metadata: Metadata {
                title: title.into(),
                media_title: "made up".into(),
                ..Metadata::default()
            },
            ..Loaded::default()
        };
        let tell = |path: &str, title, video| {
            let item = item_of(path).expect("an item");
            let opened = told(&item, path.into(), "name", loaded(title, video));
            (opened.title, opened.is_video)
        };
        assert_eq!(tell("https://a.com/b", " ", 1), ("name".into(), true));
        assert_eq!(tell("https://a.com/b", "Own", 0), ("Own".into(), false));
        // The cover in a song counts as a picture to mpv.
        assert_eq!(tell("a.mp3", "", 1), ("made up".into(), false));
        assert_eq!(tell("a.mkv", "", 1), ("made up".into(), true));
    }
}
