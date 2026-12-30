//! Song, album, playlist, station and video lists of the Apple Music API (`/v1/catalog` and
//! `/v1/me/library`). An unreadable response gives nothing.

use std::sync::LazyLock;

use regex::Regex;
use serde::Serialize;

use super::link::{self, Link, LinkKind};
use super::resource::{cover, read_album, read_item, read_song};
use crate::streaming::albums;
use crate::streaming::model::{
    ArtistRef, CatalogAlbum, Item, ItemKind, Origin, PlaylistDetails, Provider, Track, TrackPage,
};
use crate::streaming::node::{read_or_default, Node};
use crate::text::{decode_html, is_blank, owned, pattern, same_ignoring_case, strip_tags, year_of};

/// What one album request tells the album page.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct CatalogAlbumDetails {
    pub artist_id: Option<String>,
    pub videos: Vec<Item>,
}

#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
pub struct AlbumPage {
    pub albums: Vec<CatalogAlbum>,
    pub next: Option<String>,
}

pub(crate) fn read_tracks(list: Node<'_>) -> TrackPage {
    TrackPage {
        tracks: list.list("data").filter_map(read_song).collect(),
        next: owned(list.text("next")),
    }
}

/// The songs in a resource list. Music videos and entries without a name are skipped.
pub fn parse_tracks(json: &[u8]) -> TrackPage {
    read_or_default(json, read_tracks)
}

/// A playlist resource. The description is the playlist's own text, or Apple's editorial notes for
/// a curated playlist, as plain text.
pub fn parse_playlist(json: &[u8]) -> Option<PlaylistDetails> {
    read_or_default(json, |root| {
        let attributes = root.first("data").object("attributes");
        let description = attributes.object("description");
        let notes = attributes.object("editorialNotes");
        Some(PlaylistDetails {
            name: attributes.filled("name")?.to_owned(),
            curator: attributes.text("curatorName").to_owned(),
            description: plain_text(
                description
                    .filled("standard")
                    .or_else(|| description.filled("short"))
                    .or_else(|| notes.filled("standard"))
                    .or_else(|| notes.filled("short"))
                    .unwrap_or(""),
            ),
            artwork_url: cover(attributes),
        })
    })
}

// Editorial notes carry light HTML (<b>, <i>, <br />); the page shows them as text.
fn plain_text(html: &str) -> String {
    static BREAK: LazyLock<Regex> = LazyLock::new(|| pattern(r"(?i)<br\s*/?>"));
    decode_html(&strip_tags(&BREAK.replace_all(html, "\n")))
        .trim()
        .to_owned()
}

/// The library playlist in which Apple Music keeps the listener's favourite songs, from a page of
/// them read with their tags; `None` when it is not on the page. Also says how many there are.
pub fn parse_favourites_playlist(json: &[u8]) -> (Option<String>, usize) {
    read_or_default(json, |root| {
        let found = root.list("data").find(|playlist| {
            let mut tags = playlist.object("attributes").list("tags");
            tags.any(|tag| tag.as_text() == Some("favorited"))
        });
        let id = found.and_then(|playlist| owned(playlist.text("id")));
        (id, root.list("data").count())
    })
}

/// A radio station, as the single endless item that plays it.
pub fn parse_station(json: &[u8]) -> Option<Track> {
    read_or_default(json, |root| {
        let resource = root.first("data");
        let id = resource.text("id");
        let attributes = resource.object("attributes");
        let name = attributes.filled("name")?;
        link::is_station_id(id).then(|| Track {
            title: name.to_owned(),
            artist: "Apple Music Radio".to_owned(),
            artwork_url: cover(attributes),
            apple_music_id: Some(id.to_owned()),
            ..Track::default()
        })
    })
}

/// The address of a radio station.
pub fn parse_station_url(json: &[u8]) -> Option<String> {
    read_or_default(json, |root| {
        owned(root.first("data").object("attributes").text("url"))
    })
}

/// One page of an artist's albums.
pub fn parse_albums(json: &[u8]) -> AlbumPage {
    read_or_default(json, |root| AlbumPage {
        albums: root.list("data").filter_map(read_album).collect(),
        next: owned(root.text("next")),
    })
}

/// The album and first artist of a song read with `include=albums,artists`, or of an album read
/// with `include=artists`.
pub fn parse_origin(json: &[u8]) -> Option<Origin> {
    read_or_default(json, |root| {
        let resource = root.first("data");
        let attributes = resource.object("attributes").present()?;
        let album = if resource.text("type") == "albums" {
            read_album(resource)
        } else {
            // A song's album can be listed without its details; the song still names it.
            read_album(first_related(resource, "albums")).or_else(|| album_of_song(attributes))
        };

        // The related artist is the main artist alone; the item's own artist name can list several.
        let related = first_related(resource, "artists");
        let id = related.text("id");
        let artist = related
            .object("attributes")
            .filled("name")
            .or_else(|| attributes.filled("artistName"))
            .filter(|_| link::is_numeric(id))
            .map(|name| ArtistRef {
                provider: Provider::AppleMusic,
                id: id.to_owned(),
                name: name.trim().to_owned(),
            });
        Origin::new(album, artist)
    })
}

fn first_related<'a>(resource: Node<'a>, name: &str) -> Node<'a> {
    resource.path(&["relationships", name]).first("data")
}

// A song's link is its album's link with the song added as ?i=.
fn album_of_song(attributes: Node<'_>) -> Option<CatalogAlbum> {
    let title = attributes.filled("albumName")?;
    let url = attributes.text("url").split('?').next()?;
    let link = Link::parse(url).filter(|link| link.kind == LinkKind::Album)?;
    Some(CatalogAlbum {
        id: link.id,
        title: title.trim().to_owned(),
        artist: attributes.text("artistName").trim().to_owned(),
        url: url.to_owned(),
        artwork_url: cover(attributes),
        year: year_of(attributes.text("releaseDate")),
        track_count: 0,
        is_single: false,
        is_clean: false,
    })
}

/// The catalogue ids of the resources in a list, in order.
pub fn parse_resource_ids(json: &[u8]) -> Vec<String> {
    read_or_default(json, |root| {
        root.list("data")
            .map(|resource| resource.text("id"))
            .filter(|id| link::is_numeric(id))
            .map(str::to_owned)
            .collect()
    })
}

/// The first artist of an album or song read with `include=artists`.
pub fn parse_artist_id(json: &[u8]) -> Option<String> {
    read_or_default(json, |root| first_artist_id(root.first("data")))
}

fn first_artist_id(resource: Node<'_>) -> Option<String> {
    let id = first_related(resource, "artists").text("id");
    link::is_numeric(id).then(|| id.to_owned())
}

/// An album read with `include=artists&views=related-videos`.
pub fn parse_catalog_album(json: &[u8], storefront: &str) -> Option<CatalogAlbumDetails> {
    read_or_default(json, |root| {
        let album = root.first("data").present()?;
        Some(CatalogAlbumDetails {
            artist_id: first_artist_id(album),
            videos: read_videos(album.path(&["views", "related-videos"]), storefront),
        })
    })
}

/// The music videos in a resource list. Anything else is skipped, as is a video with no catalogue id.
pub fn parse_music_videos(json: &[u8], storefront: &str) -> Vec<Item> {
    read_or_default(json, |root| read_videos(root, storefront))
}

fn read_videos(list: Node<'_>, storefront: &str) -> Vec<Item> {
    list.list("data")
        .filter_map(|resource| read_item(resource, None, storefront))
        .filter(|item| {
            item.kind == ItemKind::MusicVideo
                && link::is_numeric(&item.id)
                && item.external_url.is_some()
        })
        .collect()
}

/// The catalogue id of the album with this title by this artist in an album search. The album with
/// exactly this title wins; failing that, the first other edition of it, since Apple lists an
/// album's videos with every edition.
pub fn parse_album_search(json: &[u8], title: &str, artist: &str) -> Option<String> {
    read_or_default(json, |root| {
        let mut edition = None;
        for album in root.path(&["results", "albums"]).list("data") {
            let id = album.text("id");
            let attributes = album.object("attributes");
            if !link::is_numeric(id)
                || !albums::share_an_artist(attributes.text("artistName"), artist)
            {
                continue;
            }
            let found = attributes.text("name");
            if same_ignoring_case(found.trim(), title.trim()) {
                return Some(id.to_owned());
            }
            if edition.is_none() && albums::is_same_album(found, title) {
                edition = Some(id.to_owned());
            }
        }
        edition
    })
}

/// The catalogue id of the artist with exactly this name in an artist search.
pub fn parse_artist_search(json: &[u8], name: &str) -> Option<String> {
    read_or_default(json, |root| {
        root.path(&["results", "artists"])
            .list("data")
            .find(|artist| {
                let found = artist.object("attributes").text("name");
                link::is_numeric(artist.text("id"))
                    && !is_blank(found)
                    && same_ignoring_case(found.trim(), name.trim())
            })
            .map(|artist| artist.text("id").to_owned())
    })
}
