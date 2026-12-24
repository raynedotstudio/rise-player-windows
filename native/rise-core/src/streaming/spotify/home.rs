//! The signed-in home page and library: Spotify's public Web API and the web player's own queries.

use std::collections::HashSet;

use serde::Serialize;

use super::entity::{self, read_track};
use super::{id_of, TRACK_PREFIX};
use crate::error::CoreResult;
use crate::streaming::model::{
    AccountProfile, CardSize, Item, ItemKind, LibraryPage, LibrarySong, Provider, Section,
    SectionLayout,
};
use crate::streaming::node::{parse, Node};
use crate::text::{is_blank, owned, time_ms, year_of};

const MOST_SECTIONS: usize = 12;

/// The listener's library, by kind.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
pub struct Library {
    pub playlists: Vec<Item>,
    pub albums: Vec<Item>,
    pub artists: Vec<Item>,
}

fn first_image(element: Node<'_>) -> Option<String> {
    element
        .list("images")
        .find_map(|image| owned(image.text("url")))
}

fn profile(name: &str, subtitle: String, avatar_url: Option<String>) -> AccountProfile {
    AccountProfile {
        provider: Provider::Spotify,
        is_signed_in: true,
        display_name: name.to_owned(),
        subtitle: Some(subtitle),
        avatar_url,
    }
}

/// The songs of a Web API list, each once. A play history wraps each in an object of its own.
pub fn parse_tracks(json: &[u8], in_play_history: bool) -> CoreResult<Vec<Item>> {
    let root = parse(json)?;
    let mut seen = HashSet::new();
    Ok(Node::of(&root)
        .list("items")
        .map(|raw| {
            if in_play_history {
                raw.object("track")
            } else {
                raw
            }
        })
        .filter_map(|track| {
            let id = track.text("id");
            let title = track.filled("name")?;
            if !is_blank(id) && !seen.insert(id.to_owned()) {
                return None;
            }
            let artists: Vec<&str> = track
                .list("artists")
                .filter_map(|artist| artist.filled("name"))
                .collect();
            let album = track.object("album");
            Some(Item {
                id: id.to_owned(),
                title: title.to_owned(),
                subtitle: if artists.is_empty() {
                    album.text("name").to_owned()
                } else {
                    artists.join(", ")
                },
                artwork_url: first_image(album),
                external_url: owned(track.object("external_urls").text("spotify")).or_else(|| {
                    (!is_blank(id)).then(|| format!("https://open.spotify.com/track/{id}"))
                }),
                preview_url: owned(track.text("preview_url")),
                duration: i64::from(track.count("duration_ms")),
                track_count: 1,
                year: year_of(album.text("release_date")),
                kind: ItemKind::Track,
                provider: Provider::Spotify,
                album: String::new(),
            })
        })
        .collect())
}

/// The account in the web player's profile query.
pub fn parse_player_profile(json: &[u8]) -> CoreResult<Option<AccountProfile>> {
    let root = parse(json)?;
    let account = Node::of(&root).path(&["data", "me", "profile"]);
    let username = account.text("username");
    Ok(account
        .filled("name")
        .or_else(|| account.filled("username"))
        .map(|name| {
            let subtitle = if is_blank(username) {
                "Spotify".to_owned()
            } else {
                format!("Spotify • {username}")
            };
            profile(name, subtitle, entity::read_image(account.object("avatar")))
        }))
}

/// The shelves of the web player's home page.
pub fn parse_sections(json: &[u8]) -> CoreResult<Vec<Section>> {
    let root = parse(json)?;
    let mut sections: Vec<Section> = Vec::new();
    for shelf in Node::of(&root)
        .path(&["data", "home", "sectionContainer", "sections"])
        .list("items")
    {
        let data = shelf.object("data");
        let kind = data.text("__typename");
        let is_shortcuts = kind == "HomeShortsSectionData";
        let Some(title) = data
            .object("title")
            .filled("transformedLabel")
            .or_else(|| is_shortcuts.then_some("Jump back in"))
        else {
            continue;
        };
        let items: Vec<Item> = shelf
            .object("sectionItems")
            .list("items")
            .filter_map(|entry| read_wrapped(entry.object("content")))
            .collect();
        // A shelf of one card is a promotion, not worth a row once there are proper shelves.
        let is_promotion =
            kind == "HomeFeedBaselineSectionData" && items.len() == 1 && sections.len() >= 4;
        if items.is_empty() || is_promotion {
            continue;
        }
        let (layout, card_size) = if is_shortcuts {
            (SectionLayout::Grid, CardSize::Small)
        } else {
            (SectionLayout::HorizontalCards, CardSize::Medium)
        };
        sections.push(Section {
            title: title.to_owned(),
            subtitle: None,
            layout,
            items,
            card_size,
        });
        if sections.len() >= MOST_SECTIONS {
            break;
        }
    }
    Ok(sections)
}

/// The playlists, albums and artists the listener has saved.
pub fn parse_library(json: &[u8]) -> CoreResult<Library> {
    let root = parse(json)?;
    let mut library = Library::default();
    for item in Node::of(&root)
        .path(&["data", "me", "libraryV3"])
        .list("items")
        .filter_map(|entry| read_wrapped(entry.object("item")))
    {
        match item.kind {
            ItemKind::Playlist => library.playlists.push(item),
            ItemKind::Album => library.albums.push(item),
            _ => library.artists.push(item),
        }
    }
    Ok(library)
}

/// Liked Songs as items, each once.
pub fn parse_library_tracks(json: &[u8]) -> CoreResult<Vec<Item>> {
    let root = parse(json)?;
    let mut seen = HashSet::new();
    Ok(library_tracks(Node::of(&root))
        .list("items")
        .filter_map(|entry| {
            let wrapper = entry.object("track");
            read_track(wrapper.object("data"), wrapper.text("_uri"))
        })
        .filter(|track| track.id.is_empty() || seen.insert(track.id.clone()))
        .collect())
}

fn library_tracks(root: Node<'_>) -> Node<'_> {
    root.path(&["data", "me", "library", "tracks"])
}

// Home and library lists wrap each item in an object that says what it is.
fn read_wrapped(wrapper: Node<'_>) -> Option<Item> {
    let data = wrapper.object("data").present()?;
    let uri = wrapper.text("_uri");
    match wrapper.text("__typename") {
        "PlaylistResponseWrapper" => entity::read_playlist(data, uri),
        "AlbumResponseWrapper" => entity::read_album(data, uri, ""),
        "ArtistResponseWrapper" => entity::read_artist(data, uri),
        _ => None,
    }
}

/// A page of Liked Songs that began at `offset`, as library songs. A song's artist is its album's
/// main artist, so its album and artist pages group as on Spotify.
pub fn parse_liked_songs(json: &[u8], offset: i64) -> CoreResult<LibraryPage> {
    let root = parse(json)?;
    let Some(library) = library_tracks(Node::of(&root)).present() else {
        return Ok(LibraryPage::default());
    };
    let count = library.list("items").count() as i64;
    let total = library
        .has("totalCount")
        .then(|| i64::from(library.int("totalCount")));
    Ok(LibraryPage {
        songs: library.list("items").filter_map(read_liked_song).collect(),
        has_more: count > 0 && total.map_or(true, |total| total < 0 || offset + count < total),
        total: library.count("totalCount"),
    })
}

fn read_liked_song(entry: Node<'_>) -> Option<LibrarySong> {
    let wrapper = entry.object("track");
    let track = wrapper.object("data");
    let id = id_of(
        wrapper.filled("_uri").unwrap_or_else(|| track.text("uri")),
        TRACK_PREFIX,
    )?;
    let album = track.object("albumOfTrack");
    Some(LibrarySong {
        path: format!("{TRACK_PREFIX}{id}"),
        title: track.filled("name")?.to_owned(),
        album: album.text("name").to_owned(),
        artist: first_artist(album)
            .or_else(|| first_artist(track))
            .unwrap_or("")
            .to_owned(),
        genre: String::new(),
        year: year_of(album.object("date").text("isoString")),
        track_number: track.count("trackNumber") as u32,
        duration_ms: i64::from(track.object("duration").count("totalMilliseconds")),
        added_ms: time_ms(entry.object("addedAt").text("isoString")),
        artwork_url: entity::read_image(album.object("coverArt")),
    })
}

fn first_artist(element: Node<'_>) -> Option<&str> {
    element
        .object("artists")
        .list("items")
        .map(|artist| artist.object("profile").text("name"))
        .find(|name| !name.is_empty())
}
