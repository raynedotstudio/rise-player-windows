//! music.apple.com links, and the queue paths Apple Music's own player plays.

use serde::{Deserialize, Serialize};
use url::Url;

use crate::text::{decode_component, encode_component, same_ignoring_case};

pub const DEFAULT_STOREFRONT: &str = "us";
const SONG_PREFIX: &str = "applemusic://song/";
const STATION_PREFIX: &str = "applemusic://station/";

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum LinkKind {
    Song,
    Album,
    Playlist,
    Artist,
    Station,
    MusicVideo,
}

/// A parsed link. Catalogue links carry a storefront and a numeric (or `pl.`/`ra.`) id; library
/// links carry a personal id such as `p.`, `l.` or `i.`.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Link {
    pub kind: LinkKind,
    pub id: String,
    pub storefront: String,
}

/// The Apple Music API paths (relative to `/v1/`) of what a link names; `None` where it has none.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct LinkPaths {
    pub playlist: Option<String>,
    pub station: Option<String>,
    pub video: Option<String>,
    /// Lists the link's songs. A station is an endless stream and a video is watched, so neither has one.
    pub tracks: Option<String>,
}

impl Link {
    /// Reads a link such as `/us/album/name/123?i=456`, `/gb/playlist/name/pl.abc`,
    /// `/library/playlist/p.abc` or `/us/station/name/ra.123`. A song inside an album (`?i=`) is a
    /// song link.
    pub fn parse(url: &str) -> Option<Self> {
        let url = Url::parse(url).ok()?;
        if !matches!(url.scheme(), "http" | "https") || url.host_str() != Some("music.apple.com") {
            return None;
        }
        let mut segments: Vec<&str> = url.path().split('/').filter(|s| !s.is_empty()).collect();
        let mut storefront = DEFAULT_STOREFRONT.to_owned();
        if let Some(first) = segments.first().filter(|s| is_storefront(s)) {
            storefront = first.to_ascii_lowercase();
            segments.remove(0);
        }
        if segments
            .first()
            .is_some_and(|s| s.eq_ignore_ascii_case("library"))
        {
            segments.remove(0);
        }
        if segments.len() < 2 {
            return None;
        }
        let kind = kind_of(segments[0])?;

        if kind == LinkKind::Album {
            if let Some(id) = query_value(url.query().unwrap_or(""), "i") {
                if is_valid_id(LinkKind::Song, &id) {
                    return Some(Self {
                        kind: LinkKind::Song,
                        id,
                        storefront,
                    });
                }
            }
        }
        let id = decode_component(segments[segments.len() - 1]);
        is_valid_id(kind, &id).then_some(Self {
            kind,
            id,
            storefront,
        })
    }

    /// The HTML that shows it on a web page, as Apple's own site gives it. `None` for an item of the
    /// listener's library, which has no public page, and for an artist, whom the player cannot show.
    pub fn embed_code(&self) -> Option<String> {
        // One song needs only a bar, a video its picture, and anything else room for a list.
        let (place, height) = match self.kind {
            LinkKind::Song => ("song", 175),
            LinkKind::MusicVideo => ("music-video", 371),
            LinkKind::Album => ("album", 450),
            LinkKind::Playlist => ("playlist", 450),
            LinkKind::Station => ("station", 450),
            LinkKind::Artist => return None,
        };
        if self.is_library() {
            return None;
        }
        let (storefront, id) = (&self.storefront, encode_component(&self.id));
        Some(format!(
            "<iframe allow=\"autoplay *; encrypted-media *; fullscreen *; clipboard-write\" \
             frameborder=\"0\" height=\"{height}\" \
             style=\"width:100%;max-width:660px;overflow:hidden;border-radius:10px;\" \
             sandbox=\"allow-forms allow-popups allow-same-origin allow-scripts \
             allow-storage-access-by-user-activation allow-top-navigation-by-user-activation\" \
             src=\"https://embed.music.apple.com/{storefront}/{place}/{id}\"></iframe>"
        ))
    }

    /// Whether it names an item in the listener's library rather than the catalogue.
    pub fn is_library(&self) -> bool {
        is_library_id(&self.id)
    }

    pub fn paths(&self) -> LinkPaths {
        let id = encode_component(&self.id);
        let catalog = |list: &str| format!("catalog/{}/{list}/{id}", self.storefront);
        // Artists, stations and videos are only in the catalogue.
        let place = |list: &str| {
            if self.is_library() {
                format!("me/library/{list}/{id}")
            } else {
                catalog(list)
            }
        };
        let only = |kind: LinkKind, path: String| (self.kind == kind).then_some(path);
        LinkPaths {
            playlist: only(LinkKind::Playlist, place("playlists")),
            station: only(LinkKind::Station, catalog("stations")),
            video: only(LinkKind::MusicVideo, catalog("music-videos")),
            tracks: match self.kind {
                LinkKind::Playlist => Some(place("playlists") + "/tracks"),
                LinkKind::Album => Some(place("albums") + "/tracks"),
                LinkKind::Song => Some(place("songs")),
                LinkKind::Artist => Some(catalog("artists") + "/view/top-songs"),
                LinkKind::Station | LinkKind::MusicVideo => None,
            },
        }
    }
}

/// The link of a music video, by its catalogue id.
pub fn music_video_url(id: &str, storefront: &str) -> String {
    format!(
        "https://music.apple.com/{storefront}/music-video/{}",
        encode_component(id)
    )
}

fn kind_of(segment: &str) -> Option<LinkKind> {
    Some(match segment.to_ascii_lowercase().as_str() {
        "song" | "songs" => LinkKind::Song,
        "album" | "albums" => LinkKind::Album,
        "playlist" | "playlists" => LinkKind::Playlist,
        "artist" | "artists" => LinkKind::Artist,
        "station" | "stations" => LinkKind::Station,
        "music-video" | "music-videos" => LinkKind::MusicVideo,
        _ => return None,
    })
}

fn is_valid_id(kind: LinkKind, id: &str) -> bool {
    match kind {
        LinkKind::Playlist => (id.starts_with("pl.") || id.starts_with("p.")) && is_id_text(id),
        LinkKind::Station => is_station_id(id),
        LinkKind::Album => is_numeric(id) || (id.starts_with("l.") && is_id_text(id)),
        LinkKind::Song => is_song_id(id),
        LinkKind::Artist | LinkKind::MusicVideo => is_numeric(id),
    }
}

fn is_storefront(segment: &str) -> bool {
    segment.len() == 2 && segment.bytes().all(|b| b.is_ascii_alphabetic())
}

/// Whether an id is a catalogue id: digits only.
pub fn is_numeric(id: &str) -> bool {
    !id.is_empty() && id.bytes().all(|b| b.is_ascii_digit())
}

fn is_id_text(id: &str) -> bool {
    (1..=128).contains(&id.len())
        && id
            .bytes()
            .all(|b| b.is_ascii_alphanumeric() || matches!(b, b'.' | b'-' | b'_'))
}

pub fn is_library_id(id: &str) -> bool {
    ["p.", "l.", "i."]
        .iter()
        .any(|prefix| id.starts_with(prefix))
}

/// Whether an id is a catalogue song (digits) or a library song (`i.`).
pub fn is_song_id(id: &str) -> bool {
    is_numeric(id) || (id.starts_with("i.") && is_id_text(id))
}

pub fn is_station_id(id: &str) -> bool {
    id.starts_with("ra.") && is_id_text(id)
}

/// The queue path that plays a song or station; `None` when the id is neither.
pub fn queue_path(id: &str) -> Option<String> {
    if is_song_id(id) {
        Some(format!("{SONG_PREFIX}{id}"))
    } else {
        is_station_id(id).then(|| format!("{STATION_PREFIX}{id}"))
    }
}

/// The song a queue path plays.
pub fn song_id_of(path: &str) -> Option<&str> {
    let (prefix, id) = path.split_at_checked(SONG_PREFIX.len())?;
    (same_ignoring_case(prefix, SONG_PREFIX) && is_song_id(id)).then_some(id)
}

/// The station a queue path plays.
pub fn station_id_of(path: &str) -> Option<&str> {
    let (prefix, id) = path.split_at_checked(STATION_PREFIX.len())?;
    (same_ignoring_case(prefix, STATION_PREFIX) && is_station_id(id)).then_some(id)
}

/// The link of one song, by its catalogue id or its id in the listener's library.
pub fn song_url(id: &str, storefront: &str) -> String {
    let place = if is_library_id(id) {
        "library"
    } else {
        storefront
    };
    format!(
        "https://music.apple.com/{place}/song/{}",
        encode_component(id)
    )
}

fn query_value(query: &str, name: &str) -> Option<String> {
    query
        .split('&')
        .filter_map(|pair| pair.split_once('='))
        .find(|(key, _)| *key == name)
        .map(|(_, value)| decode_component(value))
}

#[cfg(test)]
mod tests {
    use super::*;

    fn parse(url: &str) -> Option<(LinkKind, String, String)> {
        Link::parse(url).map(|link| (link.kind, link.id, link.storefront))
    }

    #[test]
    fn links_give_their_kind_id_and_storefront() {
        let link =
            |kind, id: &str, storefront: &str| Some((kind, id.to_owned(), storefront.to_owned()));
        assert_eq!(
            parse("https://music.apple.com/GB/album/x/123?i=456"),
            link(LinkKind::Song, "456", "gb")
        );
        assert_eq!(
            parse("https://music.apple.com/us/album/x/123?i=no"),
            link(LinkKind::Album, "123", "us")
        );
        assert_eq!(
            parse("https://music.apple.com/library/playlist/p.abc"),
            link(LinkKind::Playlist, "p.abc", "us")
        );
        assert_eq!(
            parse("https://music.apple.com/us/station/x/ra.1-a_b"),
            link(LinkKind::Station, "ra.1-a_b", "us")
        );
        for bad in [
            "https://music.apple.com.evil.example/us/album/x/1",
            "ftp://music.apple.com/us/album/x/1",
            "C:\\a.mp3",
            "https://music.apple.com/us/browse",
        ] {
            assert_eq!(parse(bad), None, "{bad}");
        }
    }

    #[test]
    fn embed_codes_are_for_what_everyone_can_open() {
        let code = |url| Link::parse(url).expect("a link").embed_code();
        let song = code("https://music.apple.com/GB/album/x/123?i=456").expect("code");
        assert!(song.contains(r#"src="https://embed.music.apple.com/gb/song/456""#));
        assert!(song.contains(r#"height="175""#) && !song.contains("  "));
        let station = code("https://music.apple.com/us/station/x/ra.9").expect("code");
        assert!(station.contains(r#"height="450""#) && station.contains("/us/station/ra.9"));
        assert!(code("https://music.apple.com/us/playlist/x/pl.u-a").is_some());
        assert_eq!(code("https://music.apple.com/library/playlist/p.a"), None);
        assert_eq!(code("https://music.apple.com/us/artist/x/9"), None);
    }

    #[test]
    fn library_items_have_library_paths() {
        let paths = |url| Link::parse(url).expect("a link").paths();
        assert_eq!(
            paths("https://music.apple.com/library/playlist/p.a")
                .tracks
                .as_deref(),
            Some("me/library/playlists/p.a/tracks")
        );
        assert_eq!(
            paths("https://music.apple.com/gb/artist/x/9")
                .tracks
                .as_deref(),
            Some("catalog/gb/artists/9/view/top-songs")
        );
        assert_eq!(
            paths("https://music.apple.com/gb/station/x/ra.9").tracks,
            None
        );
    }
}
