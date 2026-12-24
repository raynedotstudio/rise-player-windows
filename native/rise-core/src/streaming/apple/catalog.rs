//! Searches, artist pages and album songs of the Apple Music catalogue.

use serde::Serialize;

use super::resource::read_item;
use crate::streaming::model::{Item, ItemKind, ItemPage, SearchResults};
use crate::streaming::node::{read_or_default, Node};
use crate::text::owned;

/// A list and what it is called: a view of an artist by name, or an album's songs by album id.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Named<T> {
    pub name: String,
    pub value: T,
}

/// The results of a search. Songs the storefront lists but cannot play are left out.
pub fn parse_search(json: &[u8], storefront: &str) -> SearchResults {
    read_or_default(json, |root| {
        let results = root.object("results");
        let read = |list: &str| read_items(results.object(list), storefront);
        SearchResults {
            songs: read("songs"),
            albums: read("albums"),
            artists: read("artists"),
            videos: read("music-videos"),
            playlists: read("playlists"),
        }
    })
}

/// The views of an artist read with `?views=…`. `None` when the response holds no artist.
pub fn parse_artist_views(json: &[u8], storefront: &str) -> Option<Vec<Named<ItemPage>>> {
    read_or_default(json, |root| {
        let artist = root.first("data").present()?;
        Some(
            artist
                .object("views")
                .members()
                .map(|(name, view)| Named {
                    name: name.to_owned(),
                    value: read_page(view, storefront),
                })
                .collect(),
        )
    })
}

/// One further page of a view or list.
pub fn parse_page(json: &[u8], storefront: &str) -> ItemPage {
    read_or_default(json, |root| read_page(root, storefront))
}

/// The songs of each album in an `albums?ids=…` response, by album id.
pub fn parse_album_songs(json: &[u8], storefront: &str) -> Vec<Named<Vec<Item>>> {
    read_or_default(json, |root| {
        root.list("data")
            .map(|album| {
                let mut songs = read_items(album.path(&["relationships", "tracks"]), storefront);
                // A deluxe album can list its videos among its songs; they have a section of their own.
                songs.retain(|item| item.kind == ItemKind::Track);
                Named {
                    name: album.text("id").to_owned(),
                    value: songs,
                }
            })
            .collect()
    })
}

fn read_page(list: Node<'_>, storefront: &str) -> ItemPage {
    ItemPage {
        items: read_items(list, storefront),
        next: owned(list.text("next")),
    }
}

fn read_items(list: Node<'_>, storefront: &str) -> Vec<Item> {
    list.list("data")
        .filter_map(|resource| {
            read_item(resource, None, storefront).filter(|item| {
                // A song without play parameters is not available in the storefront. A video never
                // needs them: it plays from wherever it is found.
                item.kind != ItemKind::Track
                    || resource.path(&["attributes", "playParams"]).is_object()
            })
        })
        .collect()
}
