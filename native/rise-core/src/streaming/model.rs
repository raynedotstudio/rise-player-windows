//! What the streaming code reads services' responses into, the same for every service. Lengths
//! (`duration`) are milliseconds; a link or picture that is not known is `None`.

use serde::{Deserialize, Serialize};

use super::apple::link;
use super::catalog::MusicTrack;
use super::spotify;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Provider {
    AppleMusic,
    Spotify,
}

impl Provider {
    /// What it calls itself, in every language.
    pub fn name(self) -> &'static str {
        match self {
            Self::AppleMusic => "Apple Music",
            Self::Spotify => "Spotify",
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum ItemKind {
    Album,
    Playlist,
    Artist,
    Track,
    /// A radio station: plays songs chosen by the service until stopped.
    Station,
    /// A music video: one item that is watched, never part of a song list.
    MusicVideo,
    /// An upcoming concert: it has a page of its own, with nothing to play.
    Concert,
}

/// Anything a service lists: a card on a shelf, a search result, a song in an album.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Item {
    pub id: String,
    pub title: String,
    pub subtitle: String,
    pub artwork_url: Option<String>,
    pub external_url: Option<String>,
    pub preview_url: Option<String>,
    pub duration: i64,
    pub track_count: i32,
    pub year: u32,
    pub kind: ItemKind,
    pub provider: Provider,
    /// The album a song is on, when its service named it; empty for anything else.
    pub album: String,
}

impl Item {
    /// The path that plays a song in its service's own player; `None` for anything else.
    pub fn queue_path(&self) -> Option<String> {
        match (self.kind, self.provider) {
            (ItemKind::Track, Provider::AppleMusic) if link::is_song_id(&self.id) => {
                link::queue_path(&self.id)
            }
            (ItemKind::Track, Provider::Spotify) => spotify::playable_uri(&self.id),
            _ => None,
        }
    }

    /// A song or music video as the item that plays it. A video carries its id only as a label: it
    /// is not a song a service's player can be handed.
    pub fn to_track(&self) -> Track {
        let can_play = self.queue_path().is_some();
        let id_on = |provider| (can_play && self.provider == provider).then(|| self.id.clone());
        Track {
            title: self.title.clone(),
            artist: self.subtitle.clone(),
            album: self.album.clone(),
            artwork_url: self.artwork_url.clone(),
            preview_url: self.preview_url.clone(),
            duration: self.duration,
            track_id: Some(self.id.clone()),
            apple_music_id: id_on(Provider::AppleMusic),
            spotify_id: id_on(Provider::Spotify),
            is_video: self.kind == ItemKind::MusicVideo,
            library_path: None,
        }
    }
}

/// One page of a list, and the address of the next page when there is one.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
pub struct ItemPage {
    pub items: Vec<Item>,
    pub next: Option<String>,
}

/// What a service's catalogue has for a search, each list in the service's own order.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
pub struct SearchResults {
    pub songs: Vec<Item>,
    pub albums: Vec<Item>,
    pub artists: Vec<Item>,
    pub videos: Vec<Item>,
    pub playlists: Vec<Item>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum SectionLayout {
    Grid,
    HorizontalCards,
    TrackList,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum CardSize {
    Small,
    Medium,
    Large,
}

/// A shelf of a service's home or browse page.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Section {
    pub title: String,
    pub subtitle: Option<String>,
    pub layout: SectionLayout,
    pub items: Vec<Item>,
    pub card_size: CardSize,
}

/// An album as a service lists it, for "more albums by this artist".
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct CatalogAlbum {
    pub id: String,
    pub title: String,
    pub artist: String,
    pub url: String,
    pub artwork_url: Option<String>,
    pub year: u32,
    pub track_count: i32,
    pub is_single: bool,
    pub is_clean: bool,
}

/// An artist on a service: the id the service knows the artist by, and the name there.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct ArtistRef {
    pub provider: Provider,
    pub id: String,
    pub name: String,
}

/// Where a song or album belongs on its service.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Origin {
    pub album: Option<CatalogAlbum>,
    pub artist: Option<ArtistRef>,
}

impl Origin {
    /// `None` when neither is known.
    pub(crate) fn new(album: Option<CatalogAlbum>, artist: Option<ArtistRef>) -> Option<Self> {
        (album.is_some() || artist.is_some()).then_some(Self { album, artist })
    }
}

/// What a playlist page shows besides its songs.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct PlaylistDetails {
    pub name: String,
    pub curator: String,
    pub description: String,
    pub artwork_url: Option<String>,
}

/// A song, station or video in the form the player resolves and plays.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Track {
    pub title: String,
    pub artist: String,
    pub album: String,
    pub artwork_url: Option<String>,
    pub preview_url: Option<String>,
    pub duration: i64,
    pub track_id: Option<String>,
    /// The Apple Music id that plays it: a song or a station.
    pub apple_music_id: Option<String>,
    pub spotify_id: Option<String>,
    pub is_video: bool,
    pub library_path: Option<String>,
}

impl From<MusicTrack> for Track {
    fn from(track: MusicTrack) -> Self {
        Self {
            title: track.title,
            artist: track.artist,
            album: track.album,
            artwork_url: track.artwork_url,
            preview_url: track.preview_url,
            duration: track.duration_ms,
            track_id: track.track_id,
            ..Self::default()
        }
    }
}

#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
pub struct TrackPage {
    pub tracks: Vec<Track>,
    pub next: Option<String>,
}

/// Who is signed in to a service.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct AccountProfile {
    pub name: String,
    /// The name others find them by.
    pub handle: Option<String>,
    pub avatar_url: Option<String>,
}

/// A song saved in a service's library.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct LibrarySong {
    /// The service path the player opens.
    pub path: String,
    pub title: String,
    pub album: String,
    pub artist: String,
    pub genre: String,
    pub year: u32,
    pub track_number: u32,
    pub duration_ms: i64,
    /// When it was saved, in Unix milliseconds.
    pub added_ms: i64,
    pub artwork_url: Option<String>,
}

/// One page of a service's library.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct LibraryPage {
    pub songs: Vec<LibrarySong>,
    pub has_more: bool,
    /// How many songs the whole library has; 0 when the service did not say.
    pub total: i32,
}

/// Everything a service lists for an artist, by section. A section it does not have is empty.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ArtistCatalog {
    pub artist: ArtistRef,
    pub latest_release: Option<Item>,
    pub top_songs: Vec<Item>,
    pub albums: Vec<Item>,
    pub singles: Vec<Item>,
    pub live_albums: Vec<Item>,
    pub compilations: Vec<Item>,
    pub appears_on: Vec<Item>,
    pub playlists: Vec<Item>,
    pub music_videos: Vec<Item>,
}
