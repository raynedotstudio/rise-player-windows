//! Songs, albums and playlists from the web player's `getTrack`, `getAlbum` and `fetchPlaylist`.

use super::entity::{read_image, read_track, read_year};
use super::id_of;
use crate::streaming::model::{ArtistRef, CatalogAlbum, Item, Origin, PlaylistDetails, Provider};
use crate::streaming::node::{read_or_default, Node};
use crate::text::{decode_html, strip_tags};

fn read_union<T: Default>(json: &[u8], union: &str, read: impl FnOnce(Node<'_>) -> T) -> T {
    read_or_default(json, |root| {
        root.path(&["data", union])
            .present()
            .map(read)
            .unwrap_or_default()
    })
}

/// The album and first artist of a song.
pub fn parse_track_origin(json: &[u8]) -> Option<Origin> {
    read_union(json, "trackUnion", |track| {
        let album = track.object("albumOfTrack");
        let artist = first_artist(track.object("firstArtist"))
            .or_else(|| first_artist(track.object("artists")))
            .or_else(|| first_artist(album.object("artists")));
        Origin::new(read_album(album, "tracks", artist.as_ref()), artist)
    })
}

/// An album itself and its first artist.
pub fn parse_album_origin(json: &[u8]) -> Option<Origin> {
    read_union(json, "albumUnion", |album| {
        let artist = first_artist(album.object("artists"));
        Origin::new(read_album(album, "tracksV2", artist.as_ref()), artist)
    })
}

/// The songs of an album, in order. They do not repeat their album or its cover, so each is given
/// them. Songs Spotify cannot play here are included: they can still be found elsewhere.
pub fn parse_album_songs(json: &[u8]) -> Vec<Item> {
    read_union(json, "albumUnion", |album| {
        let cover = read_image(album.object("coverArt"));
        album
            .object("tracksV2")
            .list("items")
            .filter_map(|item| read_track(item.object("track"), ""))
            .map(|mut song| {
                if song.album.is_empty() {
                    album.text("name").clone_into(&mut song.album);
                }
                song.artwork_url = song.artwork_url.or_else(|| cover.clone());
                song
            })
            .collect()
    })
}

/// The songs of a playlist, in order.
pub fn parse_playlist_songs(json: &[u8]) -> Vec<Item> {
    read_union(json, "playlistV2", |playlist| {
        playlist
            .object("content")
            .list("items")
            .filter_map(|item| read_track(item.path(&["itemV2", "data"]), ""))
            .collect()
    })
}

/// What a playlist says about itself. Its description can carry links as HTML; only their text is
/// kept.
pub fn parse_playlist_details(json: &[u8]) -> Option<PlaylistDetails> {
    read_union(json, "playlistV2", |playlist| {
        Some(PlaylistDetails {
            name: playlist.filled("name")?.to_owned(),
            curator: playlist.path(&["ownerV2", "data"]).text("name").to_owned(),
            description: decode_html(&strip_tags(playlist.text("description"))),
            artwork_url: read_image(playlist.object("images").first("items")),
        })
    })
}

fn read_album(album: Node<'_>, tracks: &str, artist: Option<&ArtistRef>) -> Option<CatalogAlbum> {
    let id = id_of(album.text("uri"), "spotify:album:")?;
    let title = album.filled("name")?.trim();
    Some(CatalogAlbum {
        id: id.to_owned(),
        title: title.to_owned(),
        artist: artist.map(|artist| artist.name.clone()).unwrap_or_default(),
        url: format!("https://open.spotify.com/album/{id}"),
        artwork_url: read_image(album.object("coverArt")),
        year: read_year(album.object("date")),
        track_count: album.object(tracks).int("totalCount"),
        is_single: false,
        is_clean: false,
    })
}

fn first_artist(artists: Node<'_>) -> Option<ArtistRef> {
    let first = artists.first("items");
    Some(ArtistRef {
        provider: Provider::Spotify,
        id: id_of(first.text("uri"), "spotify:artist:")?.to_owned(),
        name: first.object("profile").filled("name")?.trim().to_owned(),
    })
}
