//! The public iTunes lookup and search, which need no sign-in.

use super::link::{self, Link, LinkKind};
use super::resource::scale_square;
use super::COVER_SIZE;
use crate::error::CoreResult;
use crate::streaming::matching::album_match_key;
use crate::streaming::model::{ArtistRef, CatalogAlbum, Origin, Provider, Track};
use crate::streaming::node::{parse, read_or_default, Node};
use crate::text::{ends_with_ignoring_case, same_ignoring_case, year_of};

fn id_of(result: Node<'_>, name: &str) -> Option<String> {
    result
        .long(name)
        .filter(|id| *id > 0)
        .map(|id| id.to_string())
}

/// The album and artist named by the first result of a lookup. The album's link is built in
/// `storefront`, because the link a song's result carries points at the song.
pub fn parse_lookup_origin(json: &[u8], storefront: &str) -> Option<Origin> {
    read_or_default(json, |root| {
        let result = root.first("results");
        let artist_name = result.text("artistName").trim();
        let title = result.text("collectionName").trim();
        // A compilation names its own artist apart from each song's.
        let album_artist = result.text("collectionArtistName").trim();
        let album = id_of(result, "collectionId")
            .filter(|_| !title.is_empty())
            .map(|id| CatalogAlbum {
                title: title.to_owned(),
                artist: if album_artist.is_empty() {
                    artist_name
                } else {
                    album_artist
                }
                .to_owned(),
                url: format!("https://music.apple.com/{storefront}/album/{id}"),
                artwork_url: scale_square(result.text("artworkUrl100"), COVER_SIZE),
                year: year_of(result.text("releaseDate")),
                track_count: result.int("trackCount"),
                is_single: false,
                is_clean: false,
                id,
            });
        let artist = id_of(result, "artistId")
            .filter(|_| !artist_name.is_empty())
            .map(|id| ArtistRef {
                provider: Provider::AppleMusic,
                id,
                name: artist_name.to_owned(),
            });
        Origin::new(album, artist)
    })
}

/// The albums by exactly this artist in a search's answer: every edition, without singles and EPs.
pub fn parse_album_search(json: &[u8], artist_name: &str) -> CoreResult<Vec<CatalogAlbum>> {
    let root = parse(json)?;
    Ok(Node::of(&root)
        .list("results")
        .filter_map(|item| {
            let kind = item.text("collectionType");
            let artist = item.text("artistName").trim();
            let title = item.text("collectionName").trim();
            let url = item.text("collectionViewUrl");
            let track_count = item.int("trackCount");
            if (!kind.is_empty() && !same_ignoring_case(kind, "Album"))
                || title.is_empty()
                || url.is_empty()
                || !same_ignoring_case(artist, artist_name.trim())
                || is_single_or_ep(title, track_count)
            {
                return None;
            }
            Some(CatalogAlbum {
                id: id_of(item, "collectionId").unwrap_or_else(|| url.to_owned()),
                title: title.to_owned(),
                artist: artist.to_owned(),
                url: url.to_owned(),
                artwork_url: scale_square(item.text("artworkUrl100"), COVER_SIZE),
                year: year_of(item.text("releaseDate")),
                track_count,
                is_single: false,
                is_clean: item.text("collectionExplicitness") == "cleaned",
            })
        })
        .collect())
}

// iTunes marks most of them in the title; the rest are told by how short they are.
fn is_single_or_ep(title: &str, track_count: i32) -> bool {
    [" - Single", " - EP", " (Single)", " (EP)"]
        .iter()
        .any(|ending| ends_with_ignoring_case(title, ending))
        || (1..5).contains(&track_count)
}

/// Whether a track has this title and artist, ignoring case and surrounding spaces.
pub fn is_same_song(track: &Track, title: &str, artist: &str) -> bool {
    same_ignoring_case(track.title.trim(), title.trim())
        && same_ignoring_case(track.artist.trim(), artist.trim())
}

/// The place of the search result that best matches a title and artist. Exact matches win; otherwise
/// letters and digits are compared, so the suffixes of YouTube titles do not break matching.
pub fn find_best_match(tracks: &[Track], title: &str, artist: &str) -> Option<usize> {
    let title_key = album_match_key(title);
    let artist_key = album_match_key(artist);
    let mut best = None;
    let mut best_score = 0;
    for (index, track) in tracks.iter().enumerate() {
        let score = if is_same_song(track, title, artist) {
            1000
        } else {
            let Some(for_title) = likeness(&album_match_key(&track.title), &title_key, 100, 40)
            else {
                continue;
            };
            let found_artist = album_match_key(&track.artist);
            for_title
                + if found_artist.is_empty() || artist_key.is_empty() {
                    0
                } else {
                    likeness(&found_artist, &artist_key, 80, 50).unwrap_or(-20)
                }
        };
        if score > best_score {
            best_score = score;
            best = Some(index);
        }
    }
    best
}

fn likeness(found: &str, wanted: &str, same: i32, part: i32) -> Option<i32> {
    if found.is_empty() || wanted.is_empty() {
        None
    } else if found == wanted {
        Some(same)
    } else {
        (found.contains(wanted) || wanted.contains(found)).then_some(part)
    }
}

/// The song an Apple Music queue path or link plays, and the storefront when the link names one.
pub fn song_of(path: &str) -> Option<(String, Option<String>)> {
    if let Some(id) = link::song_id_of(path) {
        return Some((id.to_owned(), None));
    }
    let link = Link::parse(path).filter(|link| link.kind == LinkKind::Song)?;
    // A library link names no storefront, so its default says nothing about the listener's.
    let storefront = (!link.is_library()).then_some(link.storefront);
    Some((link.id, storefront))
}

/// A song's page in the iTunes Store, from the lookup of its id. The store has no pages for songs
/// alone: a song is shown on its album's. An itmss link opens in the iTunes app itself.
pub fn store_link(json: &[u8], song_id: &str, storefront: &str) -> CoreResult<Option<String>> {
    let root = parse(json)?;
    let album = Node::of(&root)
        .list("results")
        .filter(|result| {
            result
                .long("trackId")
                .is_some_and(|id| id.to_string() == song_id)
        })
        .find_map(|result| result.long("collectionId"));
    Ok(album.map(|album| {
        format!("itmss://itunes.apple.com/{storefront}/album/id{album}?i={song_id}&app=itunes")
    }))
}
