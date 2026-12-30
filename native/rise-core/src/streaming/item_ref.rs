//! A song, album or artist on a streaming service, read from the path or link an item carries.

use serde::{Deserialize, Serialize};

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

impl ItemRef {
    /// The path that plays a song. `None` for an album or artist.
    pub fn queue_path(&self) -> Option<String> {
        match (self.kind, self.provider) {
            (RefKind::Song, Provider::AppleMusic) => link::queue_path(&self.id),
            (RefKind::Song, Provider::Spotify) => spotify::playable_uri(&self.id),
            _ => None,
        }
    }
}

/// The ids a song of an album or playlist has on the services.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct SongIds {
    pub spotify_id: Option<String>,
    pub apple_music_id: Option<String>,
}

/// The page of a song on the album or playlist at `page`, so that its menu acts on that song alone: on
/// Spotify, or on Apple Music in the storefront of `page`. `None` when it has none.
pub fn song_page(song: &SongIds, page: &str) -> Option<String> {
    if links::try_parse_spotify_url(page).is_some() {
        let uri = song.spotify_id.as_deref().and_then(spotify::playable_uri);
        if let Some(uri) = uri {
            return spotify::web_page_of(&uri);
        }
    }
    let id = song.apple_music_id.as_deref();
    let id = id.filter(|id| link::is_song_id(id))?;
    let storefront = Link::parse(page).map(|link| link.storefront);
    let storefront = storefront.as_deref().unwrap_or(link::DEFAULT_STOREFRONT);
    Some(link::song_url(id, storefront))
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

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_song_of_a_collection_has_a_page_of_its_own() {
        let song = |spotify: &str, apple: &str| SongIds {
            spotify_id: Some(spotify.into()),
            apple_music_id: Some(apple.into()),
        };
        let id = "0123456789012345678901";
        let spotify = "https://open.spotify.com/playlist/0123456789012345678902";
        let apple = "https://music.apple.com/gb/album/x/123";
        let page = |ids: &SongIds, of: &str| song_page(ids, of).unwrap_or_default();
        assert_eq!(
            page(&song(id, "1440"), spotify),
            format!("https://open.spotify.com/track/{id}")
        );
        assert_eq!(
            page(&song(id, "1440"), apple),
            "https://music.apple.com/gb/song/1440"
        );
        assert_eq!(
            page(&song("no", "1440"), spotify),
            "https://music.apple.com/us/song/1440"
        );
        assert_eq!(song_page(&song(id, "ra.1"), apple), None);
        assert_eq!(song_page(&SongIds::default(), spotify), None);
    }
}
