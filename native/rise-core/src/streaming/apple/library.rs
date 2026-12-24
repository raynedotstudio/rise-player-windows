//! The songs saved in an Apple Music library.

use super::link::{is_song_id, queue_path};
use super::resource::scale_square;
use super::COVER_SIZE;
use crate::error::CoreResult;
use crate::streaming::covers;
use crate::streaming::model::{LibraryPage, LibrarySong};
use crate::streaming::node::{parse, Node};
use crate::text::{is_blank, time_ms, year_of};

/// A page of `me/library/songs`, requested with `include=catalog`. A library song often lacks its
/// release date, genre and catalogue id, so each is read from the matching catalogue song when the
/// library copy has none. Songs play by their catalogue id when Apple has one, otherwise by their
/// library id (an upload, or a song no longer in the catalogue).
pub fn parse_songs(json: &[u8]) -> CoreResult<LibraryPage> {
    let root = parse(json)?;
    let root = Node::of(&root);
    Ok(LibraryPage {
        songs: root.list("data").filter_map(read_song).collect(),
        has_more: !is_blank(root.text("next")),
        total: root.object("meta").count("total"),
    })
}

fn read_song(resource: Node<'_>) -> Option<LibrarySong> {
    let attributes = resource.object("attributes");
    let title = attributes.filled("name")?;
    let catalog = resource.path(&["relationships", "catalog"]).first("data");
    let catalog_attributes = catalog.object("attributes");
    let id = [
        attributes.object("playParams").text("catalogId"),
        catalog.text("id"),
        resource.text("id"),
    ]
    .into_iter()
    .find(|id| is_song_id(id))?;

    let read = |name: &str| match attributes.text(name) {
        "" => catalog_attributes.text(name),
        text => text,
    };
    let library_cover = attributes.object("artwork").text("url");
    let catalog_cover = catalog_attributes.object("artwork").text("url");
    // A library song can carry a link that stops working after a day, so the catalogue's is better
    // even when both are there.
    let cover = if covers::lasts(library_cover) || is_blank(catalog_cover) {
        library_cover
    } else {
        catalog_cover
    };

    Some(LibrarySong {
        path: queue_path(id)?,
        title: title.to_owned(),
        album: read("albumName").to_owned(),
        artist: read("artistName").to_owned(),
        genre: first_genre(attributes)
            .or_else(|| first_genre(catalog_attributes))
            .unwrap_or("")
            .to_owned(),
        year: year_of(read("releaseDate")),
        track_number: attributes.count("trackNumber") as u32,
        duration_ms: i64::from(attributes.count("durationInMillis")),
        added_ms: time_ms(attributes.text("dateAdded")),
        artwork_url: scale_square(cover, COVER_SIZE),
    })
}

// Apple lists "Music" after a song's real genres, so the first named genre is the useful one.
fn first_genre(attributes: Node<'_>) -> Option<&str> {
    attributes
        .list("genreNames")
        .filter_map(Node::as_text)
        .find(|genre| !is_blank(genre))
}
