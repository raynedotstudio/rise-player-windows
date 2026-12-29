//! One playlist, album, artist or track object from the web player's responses. Every query
//! describes them the same way, whatever it wraps them in.

use crate::streaming::model::{Item, ItemKind, Provider};
use crate::streaming::node::Node;
use crate::text::{filled, is_blank, year_of};

/// What an item is besides its name and link.
struct Details {
    subtitle: String,
    artwork: Option<String>,
    track_count: i32,
    year: u32,
    duration: i32,
}

/// Reads a playlist. `uri` is used when the object has none itself.
pub fn read_playlist(playlist: Node<'_>, uri: &str) -> Option<Item> {
    let owner = playlist
        .path(&["ownerV2", "data"])
        .filled("name")
        .unwrap_or("Spotify");
    create(
        ItemKind::Playlist,
        "playlist",
        playlist,
        uri,
        playlist.text("name"),
        Details {
            subtitle: owner.to_owned(),
            artwork: playlist.object("images").list("items").find_map(read_image),
            track_count: playlist.object("content").int("totalCount"),
            year: 0,
            duration: 0,
        },
    )
}

/// Reads an album, single or EP. An artist's own releases do not repeat the artist, so `artist`
/// names them.
pub fn read_album(album: Node<'_>, uri: &str, artist: &str) -> Option<Item> {
    let artists = artist_names(album);
    let tracks = album
        .object("tracksV2")
        .present()
        .unwrap_or_else(|| album.object("tracks"));
    create(
        ItemKind::Album,
        "album",
        album,
        uri,
        album.text("name"),
        Details {
            subtitle: if artists.is_empty() {
                artist.to_owned()
            } else {
                artists
            },
            artwork: read_image(album.object("coverArt")),
            track_count: tracks.int("totalCount"),
            year: read_year(album.object("date")),
            duration: 0,
        },
    )
}

pub fn read_artist(artist: Node<'_>, uri: &str) -> Option<Item> {
    create(
        ItemKind::Artist,
        "artist",
        artist,
        uri,
        artist.object("profile").text("name"),
        Details {
            subtitle: "Artist".to_owned(),
            artwork: read_image(artist.path(&["visuals", "avatarImage"])),
            track_count: 0,
            year: 0,
            duration: 0,
        },
    )
}

/// Reads a podcast or an audiobook, which is opened as a playlist is.
pub fn read_show(show: Node<'_>, uri: &str) -> Option<Item> {
    let authors: Vec<&str> = show
        .list("authorsV2")
        .filter_map(|author| author.filled("name"))
        .collect();
    create(
        ItemKind::Playlist,
        "show",
        show,
        uri,
        show.text("name"),
        Details {
            subtitle: if authors.is_empty() {
                show.object("publisher").text("name").to_owned()
            } else {
                authors.join(", ")
            },
            artwork: read_image(show.object("coverArt")),
            track_count: 0,
            year: 0,
            duration: 0,
        },
    )
}

/// Reads an episode of a podcast, or a chapter of an audiobook, which plays as a song does.
pub fn read_episode(episode: Node<'_>, uri: &str) -> Option<Item> {
    let show = [["podcastV2", "data"], ["audiobookV2", "data"]]
        .iter()
        .find_map(|path| episode.path(path).present());
    let name = show.map_or("", |show| show.text("name"));
    let artwork = read_image(episode.object("coverArt"))
        .or_else(|| show.and_then(|show| read_image(show.object("coverArt"))));
    let item = create(
        ItemKind::Track,
        "episode",
        episode,
        uri,
        episode.text("name"),
        Details {
            subtitle: name.to_owned(),
            artwork,
            track_count: 0,
            year: read_year(episode.object("releaseDate")),
            duration: episode.object("duration").int("totalMilliseconds"),
        },
    )?;
    Some(Item {
        id: super::episode_id(&item.id),
        album: name.to_owned(),
        ..item
    })
}

pub fn read_track(track: Node<'_>, uri: &str) -> Option<Item> {
    let album = track.object("albumOfTrack");
    let artists = artist_names(track);
    let duration = track
        .object("duration")
        .present()
        .unwrap_or_else(|| track.object("trackDuration"));
    let song = create(
        ItemKind::Track,
        "track",
        track,
        uri,
        track.text("name"),
        Details {
            subtitle: if artists.is_empty() {
                album.text("name").to_owned()
            } else {
                artists
            },
            artwork: read_image(album.object("coverArt")),
            track_count: 1,
            year: 0,
            duration: duration.int("totalMilliseconds"),
        },
    )?;
    Some(Item {
        album: album.text("name").to_owned(),
        ..song
    })
}

/// False only for a song Spotify says this account cannot play.
pub fn is_playable(track: Node<'_>) -> bool {
    !track.object("playability").is_false("playable")
}

/// The widest picture of an image.
pub fn read_image(image: Node<'_>) -> Option<String> {
    let mut best: Option<(&str, i32)> = None;
    for source in image.list("sources") {
        let Some(url) = source.filled("url") else {
            continue;
        };
        let width = source.int("width");
        if best.map_or(true, |(_, widest)| width > widest) {
            best = Some((url, width));
        }
    }
    best.map(|(url, _)| url.to_owned())
}

/// A release date's year: some queries give the whole date and others only the year.
pub fn read_year(date: Node<'_>) -> u32 {
    match year_of(date.text("isoString")) {
        0 => date.count("year") as u32,
        year => year,
    }
}

/// The names of an object's artists, joined as a credit.
pub fn artist_names(element: Node<'_>) -> String {
    element
        .object("artists")
        .list("items")
        .map(|artist| artist.object("profile").text("name"))
        .filter(|name| !is_blank(name))
        .collect::<Vec<_>>()
        .join(", ")
}

fn create(
    kind: ItemKind,
    link: &str,
    element: Node<'_>,
    uri: &str,
    title: &str,
    details: Details,
) -> Option<Item> {
    let title = filled(title)?;
    let uri = element.filled("uri").unwrap_or(uri);
    // The id is a URI's last part: spotify:album:{id}.
    let id = if is_blank(uri) {
        ""
    } else {
        uri.rsplit(':').next().unwrap_or("")
    };
    Some(Item {
        id: id.to_owned(),
        title: title.to_owned(),
        subtitle: details.subtitle,
        artwork_url: details.artwork,
        external_url: (!id.is_empty()).then(|| format!("https://open.spotify.com/{link}/{id}")),
        preview_url: None,
        duration: i64::from(details.duration.max(0)),
        track_count: details.track_count,
        year: details.year,
        kind,
        provider: Provider::Spotify,
        album: String::new(),
    })
}
