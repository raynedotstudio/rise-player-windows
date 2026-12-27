//! Apple Music: the signed-in API, and iTunes' public lookup and search for everyone else.

use std::sync::Arc;

use super::net::Request;
use super::{Answer, Client, Failure, KnownSong, Problem, Resolution, Session};
use crate::streaming::apple::api::{self, CatalogAlbumDetails};
use crate::streaming::apple::link::{self, is_library_id, is_numeric, Link, LinkKind};
use crate::streaming::apple::{home, itunes, matcher};
use crate::streaming::item_ref::{self, ItemRef, RefKind};
use crate::streaming::matching::{album_match_key, strip_edition};
use crate::streaming::model::{
    CatalogAlbum, Item, ItemKind, Origin, PlaylistDetails, Provider, Track,
};
use crate::streaming::{albums, catalog, deezer};
use crate::tasks::lock;
use crate::text::{case_key, encode_component, filled, is_blank};

const HOST: &str = "https://amp-api.music.apple.com";
const BASE: &str = "/v1/";
const LOOKUP: &str = "https://itunes.apple.com/lookup";
const SEARCH: &str = "https://itunes.apple.com/search";

/// A personal playlist can run to thousands of songs; the queue stops well before that becomes
/// unwieldy.
const MOST_TRACKS: usize = 1000;
const MOST_ARTIST_ALBUM_PAGES: usize = 3;
const MOST_ALBUM_VIDEOS: usize = 24;
const MOST_KNOWN_VIDEOS: usize = 2048;
const PLAYLISTS_PER_PAGE: usize = 100;
const MOST_PLAYLISTS: usize = 1000;
const MOST_FAVOURITES: usize = 10_000;

/// The country's catalogue to ask: the account's, since that is what it can play. Without one,
/// `fallback` (what a link names, say) or the default.
pub(super) fn storefront_of(session: Option<&Session>, fallback: Option<&str>) -> String {
    session
        .and_then(|session| session.storefront.as_deref())
        .and_then(filled)
        .or_else(|| fallback.and_then(filled))
        .unwrap_or(link::DEFAULT_STOREFRONT)
        .to_owned()
}

/// The id iTunes' public lookup understands; `None` when the link needs the signed-in API.
fn lookup_id(link: &Link) -> Option<&str> {
    let is_listed = matches!(
        link.kind,
        LinkKind::Song | LinkKind::Album | LinkKind::Artist
    );
    (is_listed && is_numeric(&link.id)).then_some(link.id.as_str())
}

fn itunes_tracks(json: &[u8]) -> Vec<Track> {
    catalog::parse_apple_music_tracks(&String::from_utf8_lossy(json))
        .into_iter()
        .map(|track| Track {
            // What iTunes calls a track is a song of Apple Music's catalogue.
            apple_music_id: track.track_id.clone().filter(|id| link::is_song_id(id)),
            ..Track::from(track)
        })
        .collect()
}

fn name_key(title: &str, artist: &str) -> String {
    case_key(&format!("{}\n{}", artist.trim(), title.trim()))
}

/// What says which Apple Music album an album shown in the app is, strongest first: its own link,
/// one of its songs, then its title and artist.
struct AlbumQuery {
    album: Option<Link>,
    song: Option<ItemRef>,
}

impl AlbumQuery {
    /// `None` for a Spotify album, which is Spotify's to describe.
    fn of(paths: &[String]) -> Option<Self> {
        let mut query = Self {
            album: None,
            song: None,
        };
        for path in paths {
            let Some(item) = item_ref::parse(path) else {
                continue;
            };
            if item.provider == Provider::Spotify {
                return None;
            }
            match item.kind {
                RefKind::Album if query.album.is_none() => query.album = Link::parse(path),
                RefKind::Song if query.song.is_none() => query.song = Some(item),
                _ => {}
            }
        }
        if query.album.is_some() {
            query.song = None;
        }
        Some(query)
    }

    /// An album known by name is the same album in any edition.
    fn key(&self, title: &str, artist: &str) -> String {
        match (&self.album, &self.song) {
            (Some(album), _) => format!("album:{}", album.id),
            (_, Some(song)) => format!("song:{}", song.id),
            _ => case_key(&format!("{}\n{}", artist.trim(), albums::base_title(title))),
        }
    }
}

impl Client {
    /// Asks the signed-in API for a path relative to `/v1/`, or an absolute one.
    pub(super) async fn apple(&self, session: &Session, path: &str) -> Answer<Vec<u8>> {
        let base = if path.starts_with(BASE) { "" } else { BASE };
        let user = session.secondary_token.as_deref().unwrap_or_default();
        let request = Request::get(format!("{HOST}{base}{path}"))
            .header("Music-User-Token", user)
            .header("Media-User-Token", user)
            .header("Accept", "application/json")
            .header("Origin", "https://music.apple.com")
            .header("Referer", "https://music.apple.com/");
        self.net.authorized(session, request).await
    }

    /// The catalogue id of a song or album in the listener's library. `None` when the request fails
    /// or there is none, as for an upload.
    async fn catalog_id(&self, session: &Session, list: &str, id: &str) -> Answer<String> {
        let found = self
            .apple(session, &format!("me/library/{list}/{id}/catalog"))
            .await?;
        Ok(found.and_then(|json| api::parse_resource_ids(&json).into_iter().next()))
    }

    /// The id of the artist with exactly this name.
    pub(super) async fn apple_artist_id(
        &self,
        session: &Session,
        storefront: &str,
        name: &str,
    ) -> Answer<String> {
        let term = encode_component(name.trim());
        let found = self
            .apple(
                session,
                &format!("catalog/{storefront}/search?types=artists&limit=5&term={term}"),
            )
            .await?;
        Ok(found.and_then(|json| api::parse_artist_search(&json, name)))
    }

    async fn all_tracks(&self, session: &Session, path: &str) -> Result<Vec<Track>, Failure> {
        // Song lists default to small pages; 100 is the largest they all accept.
        let limit = if path.ends_with("/tracks") {
            "?limit=100"
        } else {
            ""
        };
        let mut next = Some(format!("{path}{limit}"));
        let mut tracks = Vec::new();
        while let Some(path) = next.filter(|_| tracks.len() < MOST_TRACKS) {
            let Some(json) = self.apple(session, &path).await? else {
                break;
            };
            let page = api::parse_tracks(&json);
            tracks.extend(page.tracks);
            next = page.next;
        }
        tracks.truncate(MOST_TRACKS);
        Ok(tracks)
    }

    /// What an Apple Music link plays. Signed in, every kind of link is read from the API and its
    /// songs play in full; signed out, songs, albums and artists are read from iTunes.
    pub async fn resolve_apple(self: &Arc<Self>, url: &str) -> Resolution {
        let Some(link) = Link::parse(url) else {
            return Resolution::failed(Problem::NotSupported);
        };
        let session = self.usable(Provider::AppleMusic);
        let paths = link.paths();
        if let Some(path) = paths.station {
            return self.resolve_station(session.as_ref(), &path).await;
        }
        if link.kind == LinkKind::MusicVideo {
            return self.resolve_video(session.as_ref(), &link).await;
        }
        let Some(path) = paths.tracks else {
            return Resolution::failed(Problem::NoTracks);
        };

        let mut expired = false;
        if let Some(session) = &session {
            match self.all_tracks(session, &path).await {
                Ok(tracks) if !tracks.is_empty() => return Resolution::of(tracks),
                Err(Failure::SignedOut(_)) => expired = true,
                _ => {}
            }
        }
        if let Some(id) = lookup_id(&link) {
            let tracks = self.itunes_lookup(id, &link.storefront).await;
            if !tracks.is_empty() {
                return Resolution::of(tracks);
            }
        }
        self.net.log(format!(
            "Apple Music {:?} {} gave no songs (signed in: {}, expired: {expired}).",
            link.kind,
            link.id,
            session.is_some()
        ));
        Resolution::failed(if expired {
            Problem::SessionExpired
        } else if self.session(Provider::AppleMusic).is_none() && lookup_id(&link).is_none() {
            Problem::SignIn
        } else {
            Problem::NoTracks
        })
    }

    /// A station is one endless item: Apple Music's own player picks each song.
    async fn resolve_station(&self, session: Option<&Session>, path: &str) -> Resolution {
        let Some(session) = session else {
            return Resolution::failed(Problem::SignInForStation);
        };
        match self.apple(session, path).await {
            Ok(Some(json)) => {
                if let Some(station) = api::parse_station(&json) {
                    return Resolution::of(vec![station]);
                }
            }
            Err(Failure::SignedOut(_)) => return Resolution::failed(Problem::SessionExpired),
            _ => {}
        }
        self.net
            .log(format!("Apple Music station {path} could not be read."));
        Resolution::failed(Problem::StationUnavailable)
    }

    /// A music video is one item to watch. One that a card lists already needs no request and no
    /// sign-in; any other is read from the catalogue.
    async fn resolve_video(&self, session: Option<&Session>, link: &Link) -> Resolution {
        let known = lock(&self.videos).get(&link.id).cloned();
        if let Some(video) = known {
            return Resolution::of(vec![video.to_track()]);
        }
        let Some(session) = session else {
            return Resolution::failed(Problem::SignInForVideo);
        };
        if let Some(path) = link.paths().video {
            match self.apple(session, &path).await {
                Ok(Some(json)) => {
                    let videos = api::parse_music_videos(&json, &link.storefront);
                    if let Some(video) = videos.into_iter().next() {
                        self.remember_videos([&video]);
                        return Resolution::of(vec![video.to_track()]);
                    }
                }
                Err(Failure::SignedOut(_)) => return Resolution::failed(Problem::SessionExpired),
                _ => {}
            }
        }
        self.net
            .log(format!("Apple Music video {} could not be read.", link.id));
        Resolution::failed(Problem::VideoNotFound)
    }

    /// Notes the videos a page lists. A full list is emptied, not trimmed: a video dropped from it
    /// only costs one request when it is played.
    pub(super) fn remember_videos<'a>(&self, videos: impl IntoIterator<Item = &'a Item>) {
        let mut known = lock(&self.videos);
        for video in videos {
            if known.len() >= MOST_KNOWN_VIDEOS {
                known.clear();
            }
            known.insert(video.id.clone(), video.clone());
        }
    }

    /// A catalogue album's first artist and music videos, from one request.
    async fn catalog_album(
        self: &Arc<Self>,
        session: &Session,
        storefront: &str,
        id: &str,
    ) -> Answer<Arc<CatalogAlbumDetails>> {
        let (client, session) = (Arc::clone(self), session.clone());
        let (country, album) = (storefront.to_owned(), id.to_owned());
        self.catalog_albums
            .get(format!("{storefront}/{id}"), || async move {
                let path = format!(
                    "catalog/{country}/albums/{album}?include=artists&views=related-videos"
                );
                let json = client.apple(&session, &path).await?;
                Ok(json
                    .and_then(|json| api::parse_catalog_album(&json, &country))
                    .map(Arc::new))
            })
            .await
    }

    /// The artist's albums, all editions included; `None` when Apple Music is not signed in, so that
    /// another source can be used. The artist is taken from `album_url` when that is an Apple Music
    /// album, which tells artists of the same name apart.
    pub async fn artist_albums(
        self: &Arc<Self>,
        artist: &str,
        album_url: Option<&str>,
    ) -> Option<Vec<CatalogAlbum>> {
        let session = self.usable(Provider::AppleMusic)?;
        self.read_artist_albums(&session, artist, album_url)
            .await
            .ok()
    }

    async fn read_artist_albums(
        self: &Arc<Self>,
        session: &Session,
        artist: &str,
        album_url: Option<&str>,
    ) -> Result<Vec<CatalogAlbum>, Failure> {
        let storefront = storefront_of(Some(session), None);
        let mut id = None;
        let album = album_url
            .and_then(Link::parse)
            .filter(|link| link.kind == LinkKind::Album);
        if let Some(album) = album.as_ref().and_then(lookup_id) {
            let details = self.catalog_album(session, &storefront, album).await?;
            id = details.and_then(|details| details.artist_id.clone());
        }
        if id.is_none() {
            id = self.apple_artist_id(session, &storefront, artist).await?;
        }
        let Some(id) = id else {
            return Ok(Vec::new());
        };
        let mut found = Vec::new();
        let mut next = Some(format!(
            "catalog/{storefront}/artists/{id}/albums?limit=100"
        ));
        for _ in 0..MOST_ARTIST_ALBUM_PAGES {
            let Some(path) = next else { break };
            let Some(json) = self.apple(session, &path).await? else {
                break;
            };
            let page = api::parse_albums(&json);
            found.extend(page.albums);
            next = page.next;
        }
        Ok(found)
    }

    pub(super) async fn apple_playlist_details(&self, url: &str) -> Option<PlaylistDetails> {
        let path = Link::parse(url)?.paths().playlist?;
        let session = self.usable(Provider::AppleMusic)?;
        let json = self.apple(&session, &path).await.ok()??;
        api::parse_playlist(&json)
    }

    /// Every playlist in the listener's library, in Apple's order; `None` when there was no answer.
    pub(super) async fn apple_library_playlists(&self) -> Option<Vec<Item>> {
        let session = self.usable(Provider::AppleMusic)?;
        let storefront = storefront_of(Some(&session), None);
        let mut playlists = Vec::new();
        for offset in (0..MOST_PLAYLISTS).step_by(PLAYLISTS_PER_PAGE) {
            let path = format!("me/library/playlists?limit={PLAYLISTS_PER_PAGE}&offset={offset}");
            let json = match self.apple(&session, &path).await {
                Ok(Some(json)) => json,
                // Asking past the last playlist fails, so a later page that does is the end.
                Ok(None) if offset > 0 => break,
                Ok(None) => return None,
                Err(error) => {
                    self.net
                        .log(format!("Could not read the Apple Music playlists: {error}"));
                    return None;
                }
            };
            let page = home::parse_resources(&json, Some(ItemKind::Playlist), &storefront);
            let page = page.unwrap_or_default();
            let is_last = page.len() < PLAYLISTS_PER_PAGE;
            playlists.extend(page);
            if is_last {
                break;
            }
        }
        Some(playlists)
    }

    /// The songs the listener has made favourites, in Apple's order; `None` when there was no
    /// complete answer.
    pub(super) async fn apple_favourites(&self) -> Option<Vec<Track>> {
        let session = self.usable(Provider::AppleMusic)?;
        let mut playlist = None;
        for offset in (0..MOST_PLAYLISTS).step_by(PLAYLISTS_PER_PAGE) {
            let path = format!(
                "me/library/playlists?limit={PLAYLISTS_PER_PAGE}&offset={offset}&extend%5Blibrary-playlists%5D=tags"
            );
            let json = match self.apple(&session, &path).await {
                Ok(Some(json)) => json,
                // Asking past the last playlist fails.
                Ok(None) if offset > 0 => break,
                _ => return None,
            };
            let (found, count) = api::parse_favourites_playlist(&json);
            playlist = found;
            if playlist.is_some() || count < PLAYLISTS_PER_PAGE {
                break;
            }
        }
        // There is no such playlist before the first favourite.
        let Some(playlist) = playlist else {
            return Some(Vec::new());
        };
        let mut songs = Vec::new();
        let mut next = Some(format!("me/library/playlists/{playlist}/tracks?limit=100"));
        while let Some(path) = next.filter(|_| songs.len() < MOST_FAVOURITES) {
            let page = api::parse_tracks(&self.apple(&session, &path).await.ok()??);
            songs.extend(page.tracks);
            next = page.next;
        }
        Some(songs)
    }

    /// The catalogue id of a song in the listener's library: the one Apple names, or else the same
    /// recording found by searching. `None` when there is none, as for the listener's own upload.
    pub async fn catalog_song_id(
        self: &Arc<Self>,
        library_id: &str,
        known: Option<KnownSong>,
    ) -> Answer<String> {
        let Some(session) = self.usable(Provider::AppleMusic) else {
            return Ok(None);
        };
        let (client, id) = (Arc::clone(self), library_id.to_owned());
        self.catalog_songs
            .get(library_id.to_owned(), || async move {
                client.find_catalog_song(&session, &id, known).await
            })
            .await
    }

    async fn find_catalog_song(
        &self,
        session: &Session,
        id: &str,
        known: Option<KnownSong>,
    ) -> Answer<String> {
        let json = self
            .apple(session, &format!("me/library/songs/{id}?include=catalog"))
            .await?;
        let song = json.and_then(|json| matcher::parse_library_song(&json));
        if let Some(named) = song.as_ref().and_then(|song| song.apple_music_id.as_ref()) {
            if is_numeric(named) {
                return Ok(Some(named.clone()));
            }
        }
        // A song in a playlist but not added to the library has an id the library does not answer
        // to; what the playlist said about it is enough to search with.
        let song = song.or_else(|| {
            known.map(|known| Track {
                title: known.title,
                artist: known.artist,
                album: known.album,
                ..Track::default()
            })
        });
        let Some(song) = song else { return Ok(None) };
        let storefront = storefront_of(Some(session), None);
        let term = encode_component(&matcher::search_term(&song.title, &song.artist));
        let results = self
            .apple(
                session,
                &format!("catalog/{storefront}/search?types=songs&limit=25&term={term}"),
            )
            .await?;
        let found =
            results.and_then(|json| matcher::find_same(&song, &matcher::parse_song_search(&json)));
        self.net.log(match &found {
            Some(found) => format!("Library song {id} plays as catalog song {found}."),
            None => format!("Library song {id} has no match in the catalog."),
        });
        Ok(found)
    }

    /// The music videos Apple Music lists for an album. The album is found by its own link, then by
    /// one of its songs (`paths` holds either), then by title and artist, so an album of local files
    /// has its videos too.
    pub async fn album_videos(
        self: &Arc<Self>,
        title: &str,
        artist: &str,
        paths: &[String],
        known: Option<KnownSong>,
    ) -> Vec<Item> {
        let (Some(query), Some(session)) =
            (AlbumQuery::of(paths), self.usable(Provider::AppleMusic))
        else {
            return Vec::new();
        };
        let storefront = storefront_of(Some(&session), None);
        let key = format!("{storefront}\n{}", query.key(title, artist));
        let client = Arc::clone(self);
        let (title, artist) = (title.to_owned(), artist.to_owned());
        let found = self
            .album_videos
            .get(key, || async move {
                let Some(id) = client
                    .album_id(&session, &storefront, &query, &title, &artist, known)
                    .await?
                else {
                    return Ok(None);
                };
                let Some(id) = id else {
                    return Ok(Some(Arc::default()));
                };
                let album = client.catalog_album(&session, &storefront, &id).await?;
                Ok(album.map(|album| {
                    let videos: Vec<Item> = album
                        .videos
                        .iter()
                        .take(MOST_ALBUM_VIDEOS)
                        .cloned()
                        .collect();
                    client.remember_videos(&videos);
                    Arc::new(videos)
                }))
            })
            .await;
        match found {
            Ok(videos) => videos.map_or_else(Vec::new, Arc::unwrap_or_clone),
            Err(error) => {
                self.net
                    .log(format!("Album music videos could not be read: {error}"));
                Vec::new()
            }
        }
    }

    /// The id of an album; `Some(None)` is an album Apple Music does not have, and `None` a request
    /// that did not go through.
    async fn album_id(
        self: &Arc<Self>,
        session: &Session,
        storefront: &str,
        query: &AlbumQuery,
        title: &str,
        artist: &str,
        known: Option<KnownSong>,
    ) -> Answer<Option<String>> {
        if let Some(album) = &query.album {
            if !album.is_library() {
                return Ok(Some(Some(album.id.clone())));
            }
            // An upload has no match in the catalogue, which cannot be told from a request that
            // failed, so it is asked about again next time.
            let id = self.catalog_id(session, "albums", &album.id).await?;
            return Ok(id.map(Some));
        }
        // A song names its own album exactly, where a search by name could find a namesake.
        if let Some(song) = &query.song {
            let album = self.origin_of(song.clone(), known).await;
            if let Some(album) = album.and_then(|origin| origin.album) {
                if is_numeric(&album.id) {
                    return Ok(Some(Some(album.id)));
                }
            }
        }
        // Without an artist, a title alone ("Greatest Hits") would bring up someone else's album.
        if is_blank(title) || is_blank(artist) {
            return Ok(Some(None));
        }
        let term = encode_component(format!("{artist} {title}").trim());
        let results = self
            .apple(
                session,
                &format!("catalog/{storefront}/search?types=albums&limit=10&term={term}"),
            )
            .await?;
        Ok(results.map(|json| api::parse_album_search(&json, title, artist)))
    }

    /// The album and artist a song or album belongs to. `None` when its service cannot say.
    pub async fn origin(
        self: &Arc<Self>,
        path_or_url: &str,
        known: Option<KnownSong>,
    ) -> Option<Origin> {
        let item = item_ref::parse(path_or_url)?;
        self.origin_of(item, known).await
    }

    async fn origin_of(
        self: &Arc<Self>,
        item: ItemRef,
        known: Option<KnownSong>,
    ) -> Option<Origin> {
        // An artist is not part of anything further.
        if item.kind == RefKind::Artist {
            return None;
        }
        let client = Arc::clone(self);
        let key = format!("{:?}:{:?}:{}", item.provider, item.kind, item.id);
        self.origins
            .get(key, || async move {
                Ok(match item.provider {
                    Provider::AppleMusic => client.apple_origin(&item, known).await,
                    Provider::Spotify => client.spotify_origin(&item).await,
                })
            })
            .await
            .ok()?
    }

    async fn apple_origin(
        self: &Arc<Self>,
        item: &ItemRef,
        known: Option<KnownSong>,
    ) -> Option<Origin> {
        let session = self.usable(Provider::AppleMusic);
        // The account's country comes before the one the link names: a link can come from another,
        // and a song in a personal playlist is linked under the default whatever the account's is.
        let storefront = storefront_of(session.as_ref(), item.storefront.as_deref());
        if let Some(session) = &session {
            let found = self.apple_api_origin(session, item, &storefront, known);
            if let Ok(Some(origin)) = found.await {
                return Some(origin);
            }
        }
        if is_library_id(&item.id) {
            return None;
        }
        let url = format!("{LOOKUP}?id={}&country={storefront}", item.id);
        let json = self.net.public_json(url).await?;
        itunes::parse_lookup_origin(&json, &storefront)
    }

    async fn apple_api_origin(
        self: &Arc<Self>,
        session: &Session,
        item: &ItemRef,
        storefront: &str,
        known: Option<KnownSong>,
    ) -> Answer<Origin> {
        let is_song = item.kind == RefKind::Song;
        let (list, include) = if is_song {
            ("songs", "albums,artists")
        } else {
            ("albums", "artists")
        };
        let mut id = item.id.clone();
        if is_library_id(&id) {
            let found = if is_song {
                self.catalog_song_id(&id, known).await?
            } else {
                self.catalog_id(session, list, &id).await?
            };
            let Some(found) = found else { return Ok(None) };
            id = found;
        }
        let path = format!("catalog/{storefront}/{list}/{id}?include={include}");
        let json = self.apple(session, &path).await?;
        Ok(json.and_then(|json| api::parse_origin(&json)))
    }

    /// The songs iTunes lists for an id: an album's or an artist's own, not one result.
    async fn itunes_lookup(self: &Arc<Self>, id: &str, storefront: &str) -> Vec<Track> {
        let client = Arc::clone(self);
        let url = format!("{LOOKUP}?id={id}&entity=song&limit=200&country={storefront}");
        let found = self
            .itunes_items
            .get(format!("{storefront}/{id}"), || async move {
                let json = client.net.public_json(url).await;
                let tracks = json.map(|json| itunes_tracks(&json)).unwrap_or_default();
                Ok((!tracks.is_empty()).then(|| Arc::new(tracks)))
            })
            .await;
        found
            .ok()
            .flatten()
            .map_or_else(Vec::new, Arc::unwrap_or_clone)
    }

    /// The Apple Music song that best matches a title and artist from elsewhere.
    pub async fn find_track(self: &Arc<Self>, title: &str, artist: &str) -> Option<Track> {
        if is_blank(title) {
            return None;
        }
        let client = Arc::clone(self);
        let (wanted, by) = (title.to_owned(), artist.to_owned());
        self.itunes_songs
            .get(name_key(title, artist), || async move {
                let term = encode_component(format!("{by} {wanted}").trim());
                let url = format!("{SEARCH}?term={term}&entity=song&limit=8&country=us");
                let json = client.net.public_json(url).await;
                Ok(json.map(|json| {
                    let mut tracks = itunes_tracks(&json);
                    itunes::find_best_match(&tracks, &wanted, &by)
                        .map(|place| tracks.swap_remove(place))
                }))
            })
            .await
            .ok()??
    }

    /// The songs of an album, found in one request by its title and artist, so that the songs of a
    /// link from elsewhere share details and artwork.
    pub(super) async fn find_album_tracks(
        self: &Arc<Self>,
        artist: &str,
        album: &str,
    ) -> Vec<Track> {
        if is_blank(album) {
            return Vec::new();
        }
        let client = Arc::clone(self);
        let (wanted, by) = (album.to_owned(), artist.to_owned());
        let found = self
            .itunes_albums
            .get(name_key(album, artist), || async move {
                let term = encode_component(format!("{by} {wanted}").trim());
                let url = format!("{SEARCH}?term={term}&entity=song&limit=50&country=us");
                let json = client.net.public_json(url).await;
                Ok(json.map(|json| {
                    let mut tracks = itunes_tracks(&json);
                    let key = album_match_key(strip_edition(&wanted));
                    let is_same =
                        |track: &Track| album_match_key(strip_edition(&track.album)) == key;
                    if !key.is_empty() && tracks.iter().any(is_same) {
                        tracks.retain(is_same);
                    }
                    Arc::new(tracks)
                }))
            })
            .await;
        found
            .ok()
            .flatten()
            .map_or_else(Vec::new, Arc::unwrap_or_clone)
    }

    /// A song's page in the iTunes Store.
    pub async fn store_page(
        self: &Arc<Self>,
        path: &str,
        known: Option<KnownSong>,
    ) -> Answer<String> {
        let Some((mut id, link_storefront)) = itunes::song_of(path) else {
            return Ok(None);
        };
        let session = self.session(Provider::AppleMusic);
        if is_library_id(&id) {
            // The store knows only the catalogue's ids.
            let Some(found) = self.catalog_song_id(&id, known).await? else {
                return Ok(None);
            };
            id = found;
        }
        let storefront = link_storefront.unwrap_or_else(|| storefront_of(session.as_ref(), None));
        let mut request = Request::get(format!("{LOOKUP}?id={id}&country={storefront}"));
        request.timeout_ms = Some(10_000);
        let Some(json) = self.net.public(request).await else {
            return Ok(None);
        };
        Ok(itunes::store_link(&json, &id, &storefront)?)
    }

    /// The HTML that shows an item of Apple Music on a web page. `item` is its link or queue path, or
    /// for `of_album` that of any song on the album. `None` when Apple has no public page for it, as
    /// for a playlist that is not shared.
    pub async fn embed_code(
        self: &Arc<Self>,
        item: &str,
        of_album: bool,
        known: Option<KnownSong>,
    ) -> Answer<String> {
        let session = self.usable(Provider::AppleMusic);
        let of_kind = |kind: LinkKind, id: &str| Link {
            kind,
            id: id.to_owned(),
            storefront: storefront_of(session.as_ref(), None),
        };
        let song = link::song_id_of(item).map(|id| of_kind(LinkKind::Song, id));
        let station = link::station_id_of(item).map(|id| of_kind(LinkKind::Station, id));
        let Some(mut link) = song.or(station).or_else(|| Link::parse(item)) else {
            return Ok(None);
        };
        if of_album && link.kind == LinkKind::Song {
            let origin = self.origin(item, known.clone()).await;
            let Some(album) = origin.and_then(|origin| Link::parse(&origin.album?.url)) else {
                return Ok(None);
            };
            link = album;
        }
        if link.is_library() {
            let Some(session) = &session else {
                return Ok(None);
            };
            let id = match link.kind {
                LinkKind::Song => self.catalog_song_id(&link.id, known).await?,
                LinkKind::Album => self.catalog_id(session, "albums", &link.id).await?,
                LinkKind::Playlist => self.catalog_id(session, "playlists", &link.id).await?,
                _ => None,
            };
            let Some(id) = id else { return Ok(None) };
            link = of_kind(link.kind, &id);
        }
        Ok(link.embed_code())
    }

    /// The page of a song, album or artist on Deezer, to share. `None` when Deezer does not have it
    /// or does not answer soon: a link to its search will do instead.
    pub async fn deezer_page(
        &self,
        kind: deezer::DeezerKind,
        title: &str,
        artist: &str,
    ) -> Option<String> {
        if is_blank(title) {
            return None;
        }
        let mut request = Request::get(deezer::api_url(kind, title, artist)).at_most(1024 * 1024);
        request.timeout_ms = Some(5000);
        let json = self.net.public(request).await?;
        deezer::find(&json, kind, title, artist)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn key(title: &str, paths: &[&str]) -> Option<String> {
        let paths: Vec<_> = paths.iter().map(ToString::to_string).collect();
        AlbumQuery::of(&paths).map(|query| query.key(title, " Fleetwood Mac "))
    }

    #[test]
    fn an_album_is_known_by_its_link_then_a_song_then_its_name() {
        const FILE: &str = r"C:\Music\Rumours\01 Second Hand News.flac";
        for (paths, known) in [
            (
                &["https://music.apple.com/gb/album/rumours/594061854"][..],
                "album:594061854",
            ),
            (
                &["https://music.apple.com/library/albums/l.XyZ789"],
                "album:l.XyZ789",
            ),
            (
                &["https://music.apple.com/us/album/rumours/594061854?i=594061860"],
                "song:594061860",
            ),
            (&["applemusic://song/i.AbC123"], "song:i.AbC123"),
            (
                &[
                    FILE,
                    "applemusic://song/594061860",
                    "applemusic://song/594061861",
                ],
                "song:594061860",
            ),
        ] {
            assert_eq!(key("Rumours", paths).as_deref(), Some(known));
        }
        let by_name = key("Rumours (Deluxe Edition)", &[FILE]);
        assert!(by_name.is_some() && by_name == key("rumours", &[]));
    }

    #[test]
    fn a_spotify_album_is_not_asked_of_apple() {
        for path in [
            "spotify:track:4cOdK2wGLETKBW3PvgPWqT",
            "https://open.spotify.com/album/6eUW0wxWtzkFdaEFsTJto6",
        ] {
            assert_eq!(key("Rumours", &[path]), None);
            assert_eq!(key("Rumours", &["C:\\a.flac", path]), None);
        }
    }
}
