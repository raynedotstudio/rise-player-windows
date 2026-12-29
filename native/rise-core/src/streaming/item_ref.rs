//! A song, album or artist on a streaming service, read from the path or link an item carries.

use serde::Serialize;

use super::apple::link::{self, Link, LinkKind};
use super::links::{self, SpotifyLinkKind};
use super::model::Provider;
use super::spotify::{self, id_of, TRACK_PREFIX};

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum RefKind {
    Song,
    Album,
    Artist,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct ItemRef {
    pub provider: Provider,
    pub kind: RefKind,
    pub id: String,
    /// The Apple Music storefront a catalogue link names.
    pub storefront: Option<String>,
}

/// Reads a queue path (`applemusic://song/{id}`, `spotify:track:{id}`) or a service link. Playlists,
/// stations and anything that is not a streaming item give `None`.
pub fn parse(path_or_url: &str) -> Option<ItemRef> {
    let item = |provider, kind, id: &str, storefront| {
        Some(ItemRef {
            provider,
            kind,
            id: id.to_owned(),
            storefront,
        })
    };
    if let Some(id) = link::song_id_of(path_or_url) {
        return item(Provider::AppleMusic, RefKind::Song, id, None);
    }
    if let Some(id) = id_of(path_or_url, TRACK_PREFIX) {
        return item(Provider::Spotify, RefKind::Song, id, None);
    }
    if let Some(link) = Link::parse(path_or_url) {
        let kind = match link.kind {
            LinkKind::Song => RefKind::Song,
            LinkKind::Album => RefKind::Album,
            LinkKind::Artist => RefKind::Artist,
            LinkKind::Playlist | LinkKind::Station | LinkKind::MusicVideo => return None,
        };
        // A library link names no storefront, so the one assumed for it is not passed on.
        let storefront = (!link.is_library()).then_some(link.storefront);
        return Some(ItemRef {
            provider: Provider::AppleMusic,
            kind,
            id: link.id,
            storefront,
        });
    }
    let (kind, id) = links::try_parse_spotify_url(path_or_url)?;
    let kind = match kind {
        SpotifyLinkKind::Track => RefKind::Song,
        SpotifyLinkKind::Album => RefKind::Album,
        SpotifyLinkKind::Artist => RefKind::Artist,
        SpotifyLinkKind::Playlist | SpotifyLinkKind::Show | SpotifyLinkKind::Episode => {
            return None
        }
    };
    if !spotify::is_id(id) {
        return None;
    }
    item(Provider::Spotify, kind, id, None)
}
