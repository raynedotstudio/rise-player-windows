//! The songs saved in the listener's library on a service, which the app can add to its own.

use std::collections::HashSet;
use std::sync::Arc;

use serde::{Deserialize, Serialize};
use serde_json::json;
use url::Url;

use super::net::Request;
use super::{Answer, Client, Failure, SearchCategory};
use crate::cd_metadata::{parse_disc_lookup, LookupRelease};
use crate::playback::smart::song_key;
use crate::playlists::service::PlaylistSong;
use crate::streaming::apple::library as apple;
use crate::streaming::apple::link::queue_path;
use crate::streaming::covers::{self, CoverSource};
use crate::streaming::model::{Item, LibrarySong, Provider, Track};
use crate::streaming::quality::single_file_of;
use crate::streaming::spotify::home as spotify;
use crate::tasks::at_once;
use crate::text::encode_component;

const MOST_SONGS: usize = 20_000;
const APPLE_PAGE: usize = 100;
const SPOTIFY_PAGE: usize = 50;
const MOST_PLAYLISTS: usize = 1000;
/// Spotify limits how fast the web player's token may ask; this keeps well inside it.
const SPOTIFY_PAUSE_MS: u64 = 250;

/// What a search for an album's cover gave.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
pub struct CoverAnswer {
    /// Whether the service could be asked at all.
    pub answered: bool,
    pub cover: Option<String>,
}

/// What the services have as liked, or as favourites.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct LikedSongs {
    pub songs: Vec<PlaylistSong>,
    /// The services that did not say, whose songs are then left as they were.
    #[serde(default)]
    pub unknown: Vec<Provider>,
}

fn as_liked(song: &LibrarySong) -> PlaylistSong {
    PlaylistSong {
        path: song.path.clone(),
        title: song.title.clone(),
        artist: song.artist.clone(),
        album: song.album.clone(),
        artwork_url: song.artwork_url.clone(),
        duration_ms: song.duration_ms,
    }
}

fn as_favourite(song: Track) -> Option<PlaylistSong> {
    Some(PlaylistSong {
        path: queue_path(song.apple_music_id.as_deref()?)?,
        title: song.title,
        artist: song.artist,
        album: song.album,
        artwork_url: song.artwork_url,
        duration_ms: song.duration,
    })
}

impl Client {
    /// Every song in the listener's library on a service; `None` when any part could not be read.
    /// `progress` is told how many songs there are so far, and in all (0 while that is not known).
    pub async fn library(
        self: &Arc<Self>,
        provider: Provider,
        progress: impl Fn(usize, usize) + Send,
    ) -> Answer<Vec<LibrarySong>> {
        let Some(session) = self.usable(provider) else {
            return Ok(None);
        };
        let size = match provider {
            Provider::AppleMusic => APPLE_PAGE,
            Provider::Spotify => SPOTIFY_PAGE,
        };
        let mut songs: Vec<LibrarySong> = Vec::new();
        let mut offset = 0;
        while songs.len() < MOST_SONGS {
            let page = match provider {
                Provider::AppleMusic => {
                    let path =
                        format!("me/library/songs?limit={size}&offset={offset}&include=catalog");
                    let Some(json) = self.apple(&session, &path).await? else {
                        return Ok(None);
                    };
                    apple::parse_songs(&json)?
                }
                Provider::Spotify => {
                    if offset > 0 {
                        self.net.pause(SPOTIFY_PAUSE_MS).await;
                    }
                    let variables = json!({ "offset": offset, "limit": size });
                    let answer = self.spotify_or_none(&session, "fetchLibraryTracks", variables);
                    let Some(json) = answer.await else {
                        return Ok(None);
                    };
                    spotify::parse_liked_songs(&json, i64::try_from(offset).unwrap_or(0))?
                }
            };
            songs.extend(page.songs);
            let total = usize::try_from(page.total).unwrap_or(0);
            progress(songs.len(), total.min(MOST_SONGS));
            if !page.has_more {
                break;
            }
            offset += size;
        }
        let mut known = HashSet::new();
        songs.retain(|song| known.insert(song.path.clone()));
        songs.truncate(MOST_SONGS);
        Ok(Some(songs))
    }

    /// Every playlist in the libraries of the services the listener is signed in to; `None` when none
    /// of them answered.
    pub async fn library_playlists(self: &Arc<Self>) -> Option<Vec<Item>> {
        let services = self.signed_in_providers().into_iter();
        let lists = services.map(|provider| async move {
            match provider {
                Provider::AppleMusic => self.apple_library_playlists().await,
                Provider::Spotify => self.spotify_library_playlists().await,
            }
        });
        let lists: Vec<_> = at_once(usize::MAX, lists).await;
        let mut lists = lists.into_iter().flatten().peekable();
        lists.peek()?;
        Some(lists.flatten().collect())
    }

    /// The songs the listener has marked as liked on the services they are signed in to: Spotify's
    /// Liked Songs, and Apple Music's favourites. A song liked on both is there once.
    pub async fn liked_on_services(self: &Arc<Self>) -> LikedSongs {
        let mut liked = LikedSongs::default();
        let mut known = HashSet::new();
        for provider in self.signed_in_providers() {
            let songs: Option<Vec<PlaylistSong>> = match provider {
                // Spotify's library is its Liked Songs, which are here already.
                Provider::Spotify => self
                    .fused_songs_of(provider)
                    .map(|songs| songs.songs.iter().map(as_liked).collect()),
                Provider::AppleMusic => self
                    .apple_favourites()
                    .await
                    .map(|songs| songs.into_iter().filter_map(as_favourite).collect()),
            };
            let Some(songs) = songs else {
                liked.unknown.push(provider);
                continue;
            };
            // Only the services are compared: one may well have a song twice.
            let new: Vec<PlaylistSong> = songs
                .into_iter()
                .filter(|song| !known.contains(&song_key(&song.title, &song.artist)))
                .collect();
            known.extend(new.iter().map(|song| song_key(&song.title, &song.artist)));
            liked.songs.extend(new);
        }
        liked
    }

    async fn spotify_library_playlists(self: &Arc<Self>) -> Option<Vec<Item>> {
        let session = self.renewed_session(Provider::Spotify).await?;
        let mut playlists: Vec<Item> = Vec::new();
        for offset in (0..MOST_PLAYLISTS).step_by(SPOTIFY_PAGE) {
            if offset > 0 {
                self.net.pause(SPOTIFY_PAUSE_MS).await;
            }
            // The playlists inside folders are listed with the rest. The folders are too, and skipped.
            let variables = json!({
                "filters": ["Playlists"],
                "order": null,
                "textFilter": "",
                "features": [],
                "limit": SPOTIFY_PAGE,
                "offset": offset,
                "flatten": true,
                "expandedFolders": [],
                "folderUri": null,
                "includeFoldersWhenFlattening": true,
            });
            let answer = self.spotify_or_none(&session, "libraryV3", variables).await;
            let page = answer.and_then(|json| spotify::parse_playlists(&json));
            let Some(page) = page else {
                self.net.log("Could not read the Spotify playlists.");
                return None;
            };
            playlists.extend(page.playlists);
            if page.count < SPOTIFY_PAGE {
                break;
            }
        }
        let mut known = HashSet::new();
        playlists.retain(|playlist| known.insert(playlist.id.clone()));
        Some(playlists)
    }

    /// Looks up an album's cover in Apple Music's catalogue, for a song whose service gave none that
    /// lasts.
    pub async fn album_cover(self: &Arc<Self>, title: &str, artist: &str) -> CoverAnswer {
        let Some(session) = self.usable(Provider::AppleMusic) else {
            return CoverAnswer::default();
        };
        let term = format!("{artist} {title}");
        let results = self
            .search_page(&session, term.trim(), SearchCategory::Albums, 0)
            .await;
        let Ok(Some(results)) = results else {
            return CoverAnswer::default();
        };
        let albums: Vec<CoverSource> = results
            .albums
            .into_iter()
            .map(|album| CoverSource {
                album: album.title,
                artist: album.subtitle,
                artwork_url: album.artwork_url,
            })
            .collect();
        CoverAnswer {
            answered: true,
            cover: covers::cover_among(&albums, title, artist),
        }
    }
}

/// A disc is worth waiting for only so long: its tracks play without names meanwhile.
const DISC_PATIENCE_MS: u64 = 2_500;
const COVER_PATIENCE_MS: u64 = 2_500;
const MOST_COVER_BYTES: usize = 8 * 1024 * 1024;
const MOST_PLAYLIST_BYTES: usize = 256 * 1024;
const MOST_VIDEO_BYTES: usize = 16 * 1024 * 1024;

impl Client {
    /// What MusicBrainz knows of the audio CD with this disc id.
    pub async fn disc_release(
        self: &Arc<Self>,
        disc_id: &str,
        track_count: usize,
    ) -> Option<LookupRelease> {
        let (client, id) = (Arc::clone(self), disc_id.to_owned());
        let found = self.discs.get(disc_id.to_owned(), || async move {
            let url = format!(
                "https://musicbrainz.org/ws/2/discid/{}?fmt=json&inc=recordings+artists+release-groups+genres",
                encode_component(&id)
            );
            let mut request = Request::get(url).at_most(8 * 1024 * 1024);
            request.timeout_ms = Some(DISC_PATIENCE_MS);
            request.is_extra = true;
            let json = client.net.public(request).await;
            Ok(json.and_then(|json| parse_disc_lookup(&json, &id, track_count).ok()?))
        });
        found.await.ok().flatten()
    }

    /// The front cover of a release on MusicBrainz.
    pub async fn disc_cover(&self, release_id: &str) -> Option<Vec<u8>> {
        let id = encode_component(release_id);
        let mut request = Request::get(format!(
            "https://coverartarchive.org/release/{id}/front-500"
        ));
        request.timeout_ms = Some(COVER_PATIENCE_MS);
        self.file(request, MOST_COVER_BYTES).await
    }

    /// A file at a public address; `None` when there is none, or it is larger than `most` bytes.
    pub async fn download(&self, url: String, most: usize) -> Option<Vec<u8>> {
        self.file(Request::get(url), most).await
    }

    async fn file(&self, request: Request, most: usize) -> Option<Vec<u8>> {
        // One byte more tells a file that is too large from one that just fits.
        let request = request.at_most(most.saturating_add(1));
        let file = self.net.public(request).await?;
        (file.len() <= most).then_some(file)
    }

    /// The whole video of a motion cover, from the playlist of one of its streams or its own address.
    pub async fn artwork_file(&self, playlist: &str) -> Result<Vec<u8>, Failure> {
        let missing = || Failure::Unreadable("The video could not be downloaded.".into());
        if is_video_file(playlist) {
            let video = self.download(playlist.to_owned(), MOST_VIDEO_BYTES).await;
            return video.ok_or_else(missing);
        }
        let request = Request::get(playlist).at_most(MOST_PLAYLIST_BYTES);
        let list = self.net.public(request).await.ok_or_else(missing)?;
        let list = String::from_utf8_lossy(&list);
        let url = single_file_of(&list, playlist)
            .ok_or_else(|| Failure::Unreadable("The video is in several files.".into()))?;
        let video = self.download(url, MOST_VIDEO_BYTES).await;
        video.ok_or_else(missing)
    }
}

/// Spotify gives its videos as files, where Apple gives playlists.
fn is_video_file(url: &str) -> bool {
    Url::parse(url).is_ok_and(|url| url.path().ends_with(".mp4"))
}
