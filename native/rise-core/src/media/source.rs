//! What a queue path is (a file, a disc, a stream or a streaming service's song), what may be done
//! with it, and what it is called when nothing better is known.

use serde::Serialize;
use url::Url;

use super::disc_image;
use super::formats::{self, SourceKind};
use crate::playback::opening::is_collection_link;
use crate::streaming::apple::link::{self, Link, LinkKind, DEFAULT_STOREFRONT};
use crate::streaming::item_ref::{self, RefKind};
use crate::streaming::links;
use crate::streaming::spotify::{playable_id, web_page_of};
use crate::text::decode_component;

/// What a path is, as bits: one path can be several things.
pub mod is {
    pub const STREAM: u32 = 1;
    pub const DISC: u32 = 1 << 1;
    /// Played by Apple Music's own player.
    pub const APPLE_MUSIC: u32 = 1 << 2;
    /// Played by Spotify's own player.
    pub const SPOTIFY: u32 = 1 << 3;
    pub const YOUTUBE: u32 = 1 << 4;
    pub const YOUTUBE_MUSIC: u32 = 1 << 5;
    pub const MIDI: u32 = 1 << 6;
    /// The player can open it.
    pub const SUPPORTED: u32 = 1 << 7;

    /// Played from the internet.
    pub const ONLINE: u32 = STREAM | APPLE_MUSIC | SPOTIFY;
}

/// What a menu may offer for an item, as bits. It follows from where the item is, so no menu has to
/// check for streams itself.
pub mod can {
    pub const PLAY: u32 = 1;
    /// Play next and Add to queue.
    pub const QUEUE: u32 = 1 << 1;
    /// A disc is not always in its drive, so only files and what is online can join a playlist.
    pub const ADD_TO_PLAYLIST: u32 = 1 << 2;
    pub const SHARE_INFO: u32 = 1 << 3;
    pub const SHARE_LINK: u32 = 1 << 4;
    pub const SHARE_FILE: u32 = 1 << 5;
    /// Album and artist pages.
    pub const DETAILS: u32 = 1 << 6;
    pub const SHOW_IN_FOLDER: u32 = 1 << 7;
    pub const PROPERTIES: u32 = 1 << 8;
    /// Open with and Convert.
    pub const FILE_TOOLS: u32 = 1 << 9;
    pub const HIDE_FROM_LIBRARY: u32 = 1 << 10;
    pub const DELETE: u32 = 1 << 11;

    pub const DISC: u32 = PLAY | QUEUE;
    pub const ONLINE: u32 = DISC | ADD_TO_PLAYLIST | SHARE_INFO | SHARE_LINK | DETAILS;
    pub const FILE: u32 =
        ONLINE | SHARE_FILE | SHOW_IN_FOLDER | PROPERTIES | FILE_TOOLS | HIDE_FROM_LIBRARY | DELETE;
}

/// What `path` is, in the bits of [`is`].
pub fn kinds_of(path: &str) -> u32 {
    if link::song_id_of(path).is_some() || link::station_id_of(path).is_some() {
        return is::APPLE_MUSIC | is::SUPPORTED;
    }
    if playable_id(path).is_some() {
        return is::SPOTIFY | is::SUPPORTED;
    }
    match formats::classify_source(path) {
        Some(SourceKind::Stream) => match Url::parse(path.trim()) {
            Ok(url) => is::STREAM | is::SUPPORTED | youtube_kinds(url.host_str().unwrap_or("")),
            Err(_) => 0,
        },
        Some(SourceKind::Disc) => is::DISC | is::SUPPORTED,
        Some(SourceKind::File) if formats::is_midi_source(path) => is::MIDI | is::SUPPORTED,
        Some(SourceKind::File) => is::SUPPORTED,
        None => 0,
    }
}

fn youtube_kinds(host: &str) -> u32 {
    match host.to_ascii_lowercase().as_str() {
        "music.youtube.com" => is::YOUTUBE | is::YOUTUBE_MUSIC,
        "youtu.be" | "youtube.com" => is::YOUTUBE,
        host if host.ends_with(".youtube.com") => is::YOUTUBE,
        _ => 0,
    }
}

/// Where an item is from, as bits: an album can have songs from several places.
pub mod from {
    /// This device.
    pub const LOCAL: u32 = 1;
    pub const APPLE_MUSIC: u32 = 1 << 1;
    pub const SPOTIFY: u32 = 1 << 2;
    /// Anywhere else online, such as `YouTube`.
    pub const ONLINE: u32 = 1 << 3;
}

/// Where one path plays from. A song a service's own player plays and a page on the service's site
/// both count as that service.
pub fn place_of(path: &str) -> u32 {
    // Most are files, whose names say so.
    if !path.contains("://") && !path.contains("spotify:") {
        return from::LOCAL;
    }
    let kinds = kinds_of(path);
    if kinds & is::APPLE_MUSIC != 0 || links::is_apple_music_url(path) {
        from::APPLE_MUSIC
    } else if kinds & is::SPOTIFY != 0 || links::try_parse_spotify_url(path).is_some() {
        from::SPOTIFY
    } else if kinds & is::STREAM != 0 {
        from::ONLINE
    } else {
        from::LOCAL
    }
}

/// Whether playlists can have it. A station never ends, and is named after the song that is on. Of
/// the links to a service's pages, only an artist's is no list of songs.
pub fn can_keep(path: &str) -> bool {
    actions_for(kinds_of(path)) & can::ADD_TO_PLAYLIST != 0
        && link::station_id_of(path).is_none()
        && (!is_collection_link(path) || is_service_music(path))
}

/// Whether Smart queue can be told to play it more or less: discs and radio have no songs that it
/// could come up with.
pub fn can_suggest(path: &str) -> bool {
    let kinds = kinds_of(path);
    let is_known = is::APPLE_MUSIC | is::SPOTIFY | is::YOUTUBE;
    kinds & is::DISC == 0
        && link::station_id_of(path).is_none()
        && (kinds & is::ONLINE == 0 || kinds & is_known != 0 || is_service_music(path))
}

/// Whether it is a link to a song, album, playlist or music video on a streaming service.
pub fn is_service_music(path: &str) -> bool {
    if let Some(item) = item_ref::parse(path) {
        return item.kind != RefKind::Artist;
    }
    match Link::parse(path) {
        Some(link) => matches!(link.kind, LinkKind::Playlist | LinkKind::MusicVideo),
        None => links::try_parse_spotify_url(path).is_some(),
    }
}

/// What may be done with a path of these kinds, in the bits of [`can`].
pub fn actions_for(kinds: u32) -> u32 {
    if kinds & is::ONLINE != 0 {
        can::ONLINE
    } else if kinds & is::DISC != 0 {
        can::DISC
    } else {
        can::FILE
    }
}

/// Why an address cannot be opened as a stream.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum StreamProblem {
    NotAnAddress,
    /// It holds a user name or password, which would be kept with the history.
    HasCredentials,
}

/// The address of a stream the user typed, tidied up.
pub fn validate_stream(address: &str) -> Result<String, StreamProblem> {
    let address = address.trim();
    if kinds_of(address) & is::STREAM == 0 {
        return Err(StreamProblem::NotAnAddress);
    }
    let url = Url::parse(address).map_err(|_| StreamProblem::NotAnAddress)?;
    if !url.username().is_empty() || url.password().is_some() {
        return Err(StreamProblem::HasCredentials);
    }
    Ok(url.into())
}

/// What to call an item whose title is not known.
pub fn display_name(path: &str) -> String {
    let kinds = kinds_of(path);
    if kinds & is::APPLE_MUSIC != 0 {
        return "Apple Music".into();
    }
    if kinds & is::SPOTIFY != 0 {
        return "Spotify".into();
    }
    if kinds & is::DISC != 0 {
        let scheme = path.split("://").next().unwrap_or("");
        let name = match scheme.trim().to_ascii_lowercase().as_str() {
            "cdda" => "Audio CD",
            "bd" => "Blu-ray",
            _ => "DVD Video",
        };
        return match disc_of(path).device {
            // The files of a disc in a folder.
            Some(device) if drive_name(&device).is_none() => file_name(&device).to_owned(),
            Some(device) => format!("{name} ({device})"),
            None => name.into(),
        };
    }
    if kinds & is::STREAM != 0 {
        // An address can carry private tokens in its query.
        if let Ok(mut url) = Url::parse(path.trim()) {
            url.set_query(None);
            url.set_fragment(None);
            return url.into();
        }
    }
    file_name(path).to_owned()
}

fn file_name(path: &str) -> &str {
    let is_separator = |c| c == '/' || (cfg!(windows) && c == '\\');
    path.rsplit(is_separator).next().unwrap_or(path)
}

/// The scheme that plays the image of a disc.
pub fn image_scheme(path: &str) -> &'static str {
    if disc_image::is_blu_ray(path) {
        "bd"
    } else {
        "dvd"
    }
}

/// A disc's own name as a title: `THE_LONG_FILM` is The Long Film.
pub fn title_of_label(label: &str) -> String {
    let is_shouted = !label.contains(char::is_lowercase);
    let word = |word: &str| {
        let mut letters = word.chars();
        match letters.next() {
            // Numbers and the like stay as they are, as do parts such as D1.
            Some(first) if is_shouted && word.chars().all(char::is_alphabetic) => {
                first.to_string() + &letters.as_str().to_lowercase()
            }
            _ => word.to_owned(),
        }
    };
    let words = label.split(['_', ' ']).filter(|word| !word.is_empty());
    words.map(word).collect::<Vec<_>>().join(" ")
}

/// A page anyone can open for an online item: the song's on its service, or its YouTube link.
/// `None` for files, and for other streams, whose addresses can carry private tokens.
pub fn public_link(path: &str) -> Option<String> {
    if let Some(id) = link::song_id_of(path) {
        return Some(link::song_url(id, DEFAULT_STOREFRONT));
    }
    if let Some(page) = web_page_of(path) {
        return Some(page);
    }
    let is_public = links::is_apple_music_url(path)
        || links::try_parse_spotify_url(path).is_some()
        || kinds_of(path) & is::YOUTUBE != 0;
    is_public.then(|| path.to_owned())
}

/// What a disc's address says: `cdda://?device=E:&track=3`.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Disc {
    /// The address without the rest, as mpv takes it.
    pub address: String,
    pub device: Option<String>,
    pub track: Option<u32>,
}

pub fn disc_of(address: &str) -> Disc {
    let (address, query) = address.split_once('?').unwrap_or((address, ""));
    let mut disc = Disc {
        address: address.to_owned(),
        device: None,
        track: None,
    };
    for part in query.split('&') {
        let Some((name, value)) = part.split_once('=') else {
            continue;
        };
        let value = decode_component(value);
        match decode_component(name).to_ascii_lowercase().as_str() {
            "device" => {
                let device = drive_name(&value).unwrap_or_else(|| value.trim().to_owned());
                disc.device = (!device.is_empty()).then_some(device);
            }
            "track" => {
                let number = value.trim().parse().ok();
                disc.track = number.filter(|n| (1..=99).contains(n)).or(disc.track);
            }
            _ => {}
        }
    }
    disc
}

/// The address of a disc, or of one track on it. The device can be a folder with the disc's files.
pub fn disc_address(scheme: &str, device: &str, track: Option<u32>) -> String {
    let device =
        drive_name(device).unwrap_or_else(|| device.trim().trim_end_matches('\\').to_owned());
    // What would end the device's name, or be decoded in it.
    let device = device.replace('%', "%25").replace('&', "%26");
    let track = track.map_or(String::new(), |track| format!("&track={track}"));
    format!("{scheme}://?device={device}{track}")
}

/// A drive as each system names it: `E:` on Windows, however it was written, or `/dev/sr0`.
pub fn drive_name(name: &str) -> Option<String> {
    let name = name.trim();
    if name.starts_with("/dev/") {
        return Some(name.to_owned());
    }
    let name = name.strip_prefix(r"\\.\").unwrap_or(name);
    let mut letters = name.trim_end_matches('\\').chars();
    let letter = letters.next().filter(char::is_ascii_alphabetic)?;
    matches!(letters.as_str(), "" | ":").then(|| format!("{}:", letter.to_ascii_uppercase()))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_path_is_known_by_its_look() {
        let id = "4uLU6hMCjMI75M1A2tKUQC";
        for (path, kinds) in [
            ("applemusic://song/123", is::APPLE_MUSIC | is::SUPPORTED),
            ("applemusic://station/ra.1", is::APPLE_MUSIC | is::SUPPORTED),
            (&*format!("spotify:track:{id}"), is::SPOTIFY | is::SUPPORTED),
            ("https://example.com/a.mp3", is::STREAM | is::SUPPORTED),
            (
                "https://music.youtube.com/watch?v=1",
                is::STREAM | is::SUPPORTED | is::YOUTUBE | is::YOUTUBE_MUSIC,
            ),
            (
                "https://youtu.be/1",
                is::STREAM | is::SUPPORTED | is::YOUTUBE,
            ),
            ("https://notyoutube.com/1", is::STREAM | is::SUPPORTED),
            ("CDDA://?device=E:", is::DISC | is::SUPPORTED),
            (r"C:\Music\a.FLAC", is::SUPPORTED),
            ("/home/me/a.mid", is::SUPPORTED | is::MIDI),
            ("/home/me/a.txt", 0),
        ] {
            assert_eq!(kinds_of(path), kinds, "{path}");
        }
    }

    #[test]
    fn what_can_be_done_follows_from_where_it_is() {
        let actions = |path: &str| actions_for(kinds_of(path));
        assert_eq!(actions("a.mp3") & can::DELETE, can::DELETE);
        assert_eq!(actions("https://example.com/a") & can::DELETE, 0);
        assert_eq!(actions("applemusic://song/1") & can::DETAILS, can::DETAILS);
        assert_ne!(actions("https://youtu.be/1") & can::ADD_TO_PLAYLIST, 0);
        assert_eq!(actions("dvd://?device=E:"), can::PLAY | can::QUEUE);
    }

    #[test]
    fn a_path_is_from_one_place() {
        for (path, place) in [
            (r"C:\Music\a.flac", from::LOCAL),
            ("cdda://?device=E:", from::LOCAL),
            ("applemusic://song/1", from::APPLE_MUSIC),
            ("https://music.apple.com/us/album/a/1", from::APPLE_MUSIC),
            ("https://open.spotify.com/album/1", from::SPOTIFY),
            ("https://youtu.be/1", from::ONLINE),
        ] {
            assert_eq!(place_of(path), place, "{path}");
        }
    }

    #[test]
    fn stations_discs_and_artists_are_no_songs() {
        for (path, keeps, suggests) in [
            ("a.mp3", true, true),
            ("cdda://?device=E:&track=1", false, false),
            ("applemusic://station/ra.1", false, false),
            ("https://example.com/radio", true, false),
            ("https://youtu.be/1", true, true),
            ("https://music.apple.com/us/artist/a/1", false, false),
            ("https://music.apple.com/us/album/a/1", true, true),
            ("https://open.spotify.com/playlist/1", true, true),
        ] {
            assert_eq!(
                (can_keep(path), can_suggest(path)),
                (keeps, suggests),
                "{path}"
            );
        }
    }

    #[test]
    fn a_typed_address_is_tidied_or_refused() {
        assert_eq!(
            validate_stream("  HTTPS://Example.com/a b "),
            Ok("https://example.com/a%20b".into())
        );
        assert_eq!(
            validate_stream("example.com/a"),
            Err(StreamProblem::NotAnAddress)
        );
        assert_eq!(
            validate_stream("https://me:secret@example.com/a"),
            Err(StreamProblem::HasCredentials)
        );
    }

    #[test]
    fn an_untitled_item_still_has_a_name() {
        for (path, name) in [
            ("applemusic://song/123", "Apple Music"),
            ("cdda://?device=e&track=2", "Audio CD (E:)"),
            ("bd://", "Blu-ray"),
            (
                "https://example.com/live?token=1",
                "https://example.com/live",
            ),
            ("/home/me/a.mp3", "a.mp3"),
        ] {
            assert_eq!(display_name(path), name);
        }
    }

    #[test]
    fn only_public_pages_are_shared() {
        assert_eq!(
            public_link("applemusic://song/i.abc").as_deref(),
            Some("https://music.apple.com/library/song/i.abc")
        );
        assert_eq!(
            public_link("applemusic://song/12").as_deref(),
            Some("https://music.apple.com/us/song/12")
        );
        assert!(public_link("https://youtu.be/1").is_some());
        assert_eq!(public_link("https://example.com/live?token=1"), None);
        assert_eq!(public_link("a.mp3"), None);
    }

    #[test]
    fn disc_addresses_go_there_and_back() {
        let address = disc_address("cdda", r"\\.\e:\", Some(3));
        assert_eq!(address, "cdda://?device=E:&track=3");
        let disc = disc_of(&address);
        assert_eq!((disc.device.as_deref(), disc.track), (Some("E:"), Some(3)));
        assert_eq!(disc.address, "cdda://");
        let disc = disc_of(&disc_address("dvd", "/dev/sr0", None));
        assert_eq!(disc.device.as_deref(), Some("/dev/sr0"));
        assert_eq!(disc_of("cdda://?track=100&device=E%3A").track, None);
        for folder in ["/films/You & Me 100%", "/films/a?b=c"] {
            let disc = disc_of(&disc_address("dvd", folder, None));
            assert_eq!(disc.device.as_deref(), Some(folder));
        }
    }

    #[test]
    fn a_disc_is_named_after_its_label() {
        for (label, title) in [
            ("THE_LONG_FILM", "The Long Film"),
            ("FILM_D1", "Film D1"),
            ("My film_2", "My film 2"),
            ("", ""),
        ] {
            assert_eq!(title_of_label(label), title);
        }
        assert_eq!(display_name("dvd://?device=/films/Holiday"), "Holiday");
        assert_eq!(drive_name("Drive"), None);
    }
}
