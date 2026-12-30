//! The whole catalogue of the service that is signed in to, for search and artist pages. A request
//! that fails gives nothing: the pages always have the listener's library to show.

use std::collections::{HashMap, HashSet};
use std::sync::Arc;

use serde::{Deserialize, Serialize};
use serde_json::json;

use super::apple::storefront_of;
use super::{is_same_name, Answer, ArtistEntry, Client, Failure, Session};
use crate::streaming::apple::catalog as apple_catalog;
use crate::streaming::model::{ArtistCatalog, ArtistRef, Item, ItemPage, Provider, SearchResults};
use crate::streaming::search_page::SearchPage;
use crate::streaming::spotify::artist::{self, Release, ReleasePage, ReleaseType};
use crate::streaming::spotify::search;
use crate::tasks::lock;
use crate::tasks::{at_once, both, Shared};
use crate::text::{case_key, encode_component};

/// How many results of each kind one request gives: the most Apple allows.
const RESULTS_PER_PAGE: usize = 25;
/// Read together when one kind is asked for, which makes 125 results of it. Past that they have
/// little to do with the search.
const FURTHER_PAGES: usize = 4;
const PARALLEL_REQUESTS: usize = 4;
const ALBUMS_PER_REQUEST: usize = 20;
/// Bounds the requests one artist can take, far beyond any real discography.
const MOST_PAGES_PER_VIEW: usize = 20;
/// The page sizes Spotify's web player itself asks for.
const RELEASES_PER_PAGE: usize = 20;
const VIDEOS_PER_PAGE: usize = 20;
const MOST_RELEASES: usize = 500;

const TOP_SONGS: &str = "top-songs";
const LATEST: &str = "latest-release";
const ALBUMS: &str = "full-albums";
const SINGLES: &str = "singles";
const LIVE: &str = "live-albums";
const COMPILATIONS: &str = "compilation-albums";
const APPEARS_ON: &str = "appears-on-albums";
const PLAYLISTS: &str = "featured-playlists";
const VIDEOS: &str = "top-music-videos";
const VIEWS: [&str; 9] = [
    TOP_SONGS,
    LATEST,
    ALBUMS,
    SINGLES,
    LIVE,
    COMPILATIONS,
    APPEARS_ON,
    PLAYLISTS,
    VIDEOS,
];

/// What a search is narrowed to.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum SearchCategory {
    All,
    Songs,
    Albums,
    Artists,
    Videos,
    Playlists,
}

/// An artist as far as one request tells; `Client::artist_whole` has the rest.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ArtistStart {
    /// Names the artist to `Client::artist_whole`.
    pub key: String,
    pub start: ArtistCatalog,
    /// Whether there is more than the start.
    pub has_more: bool,
}

/// A release and its songs, in track order.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct AlbumSongs {
    pub album: Item,
    pub songs: Vec<Item>,
}

fn of(mut results: SearchResults, category: SearchCategory) -> Vec<Item> {
    match category {
        SearchCategory::All => Vec::new(),
        SearchCategory::Songs => std::mem::take(&mut results.songs),
        SearchCategory::Albums => std::mem::take(&mut results.albums),
        SearchCategory::Artists => std::mem::take(&mut results.artists),
        SearchCategory::Videos => std::mem::take(&mut results.videos),
        SearchCategory::Playlists => std::mem::take(&mut results.playlists),
    }
}

/// Names a catalogue, so that answers from one country's are not kept for another's.
fn catalog_key(session: &Session) -> String {
    match session.provider {
        Provider::AppleMusic => format!("apple:{}", storefront_of(Some(session), None)),
        Provider::Spotify => "spotify".to_owned(),
    }
}

/// Each release once, though a service may list one in several sections.
fn newest_first(mut releases: Vec<Item>) -> Vec<Item> {
    let mut seen = HashSet::new();
    releases.retain(|release| seen.insert(release.id.clone()));
    releases.sort_by_key(|release| std::cmp::Reverse(release.year));
    releases
}

impl Client {
    /// The session of the service whose catalogue to ask.
    fn catalog_session(&self) -> Option<Session> {
        self.usable(self.signed_in_provider()?)
    }

    fn log_catalog(&self, error: &Failure) {
        self.net.log(format!(
            "The service's catalogue could not be read: {error}"
        ));
    }

    /// A page to search from. It is closed with [`Client::close_search_page`].
    pub fn open_search_page(&self) -> u64 {
        let mut pages = lock(&self.search_pages);
        let id = pages.0;
        pages.0 += 1;
        pages.1.insert(id, SearchPage::default());
        id
    }

    pub fn close_search_page(&self, page: u64) {
        lock(&self.search_pages).1.remove(&page);
    }

    /// What `change` does with an open page.
    pub fn with_search_page<T>(
        &self,
        page: u64,
        change: impl FnOnce(&mut SearchPage) -> T,
    ) -> Option<T> {
        lock(&self.search_pages).1.get_mut(&page).map(change)
    }

    /// Searches the whole catalogue; `None` when there is none to search or the search failed.
    pub async fn search(self: &Arc<Self>, term: &str) -> Option<Arc<SearchResults>> {
        let session = self.catalog_session()?;
        let key = case_key(&format!("{}\n{term}", catalog_key(&session)));
        let (client, wanted) = (Arc::clone(self), term.to_owned());
        let found = self.searches.get(key, || async move {
            let results = client
                .search_page(&session, &wanted, SearchCategory::All, 0)
                .await?;
            Ok(results.map(Arc::new))
        });
        found.await.unwrap_or_else(|error| {
            self.log_catalog(&error);
            None
        })
    }

    /// The results of one kind that follow those [`Client::search`] gave, whose ids are `known`;
    /// `None` when they could not be read.
    pub async fn search_further(
        self: &Arc<Self>,
        term: &str,
        category: SearchCategory,
        known: Vec<String>,
    ) -> Option<Vec<Item>> {
        let session = self.catalog_session()?;
        let key = case_key(&format!("{}\n{category:?}\n{term}", catalog_key(&session)));
        let (client, wanted) = (Arc::clone(self), term.to_owned());
        let found = self.further.get(key, || async move {
            let pages = (1..=FURTHER_PAGES).map(|page| {
                client.search_page(&session, &wanted, category, page * RESULTS_PER_PAGE)
            });
            let mut read = Vec::new();
            for page in at_once(FURTHER_PAGES, pages).await {
                // A page that could not be read leaves a gap; those after it are still worth showing.
                read.extend(page?);
            }
            Ok((!read.is_empty()).then(|| Arc::new(read)))
        });
        let pages = found.await.unwrap_or_else(|error| {
            self.log_catalog(&error);
            None
        })?;
        // A service's ranking can move between two requests, so an item may be on two pages.
        let mut known: HashSet<String> = known.into_iter().collect();
        Some(
            Arc::unwrap_or_clone(pages)
                .into_iter()
                .flat_map(|page| of(page, category))
                .filter(|item| known.insert(item.id.clone()))
                .collect(),
        )
    }

    pub(super) async fn search_page(
        self: &Arc<Self>,
        session: &Session,
        term: &str,
        category: SearchCategory,
        offset: usize,
    ) -> Answer<SearchResults> {
        if session.provider == Provider::Spotify {
            let json = self
                .spotify_search(session, term, RESULTS_PER_PAGE, offset)
                .await;
            return Ok(json.map(|json| search::parse_search(&json)));
        }
        let types = match category {
            SearchCategory::All => "songs,albums,artists,music-videos,playlists",
            SearchCategory::Songs => "songs",
            SearchCategory::Albums => "albums",
            SearchCategory::Artists => "artists",
            SearchCategory::Videos => "music-videos",
            SearchCategory::Playlists => "playlists",
        };
        let storefront = storefront_of(Some(session), None);
        let term = encode_component(term);
        let path = format!(
            "catalog/{storefront}/search?types={types}&limit={RESULTS_PER_PAGE}&offset={offset}&term={term}"
        );
        let json = self.apple(session, &path).await?;
        Ok(json.map(|json| {
            let results = apple_catalog::parse_search(&json, &storefront);
            self.remember_videos(&results.videos);
            results
        }))
    }

    /// The catalogue's page for an artist. `known` is the artist a page was opened from; without it,
    /// or when that is on another service, the artist is found by exact name.
    pub async fn artist(
        self: &Arc<Self>,
        name: &str,
        known: Option<ArtistRef>,
    ) -> Option<ArtistStart> {
        let session = self.catalog_session()?;
        let known = known.filter(|artist| artist.provider == session.provider);
        let who = known
            .as_ref()
            .map_or_else(|| case_key(name.trim()), |artist| artist.id.clone());
        let key = format!("{}\n{who}", catalog_key(&session));
        let (client, wanted, kept) = (Arc::clone(self), name.to_owned(), key.clone());
        let found = self.artists.get(key.clone(), || async move {
            let artist = match known {
                Some(artist) => artist,
                None => match client.find_artist(&session, &wanted).await? {
                    Some(artist) => artist,
                    None => return Ok(None),
                },
            };
            let entry = match session.provider {
                Provider::AppleMusic => client.apple_artist(session, artist, kept).await?,
                Provider::Spotify => client.spotify_artist(session, artist).await,
            };
            Ok(entry.map(Arc::new))
        });
        let entry = found.await.unwrap_or_else(|error| {
            self.log_catalog(&error);
            None
        })?;
        Some(ArtistStart {
            key,
            start: entry.start.clone(),
            has_more: entry.whole.is_some(),
        })
    }

    /// All of the artist that [`Client::artist`] gave the start of. A part that could not be read
    /// leaves what there was at the start.
    pub async fn artist_whole(&self, key: &str) -> Option<ArtistCatalog> {
        let entry = self.artists.known(key)?;
        let whole = match &entry.whole {
            Some(whole) => whole.get().await,
            None => None,
        };
        Some(whole.unwrap_or_else(|| entry.start.clone()))
    }

    async fn find_artist(self: &Arc<Self>, session: &Session, name: &str) -> Answer<ArtistRef> {
        if session.provider == Provider::AppleMusic {
            let storefront = storefront_of(Some(session), None);
            let id = self.apple_artist_id(session, &storefront, name).await?;
            return Ok(id.map(|id| ArtistRef {
                provider: Provider::AppleMusic,
                id,
                name: name.to_owned(),
            }));
        }
        let results = self
            .search_page(session, name, SearchCategory::All, 0)
            .await?;
        let mut artists = results.unwrap_or_default().artists.into_iter();
        Ok(artists
            .find(|artist| is_same_name(&artist.title, name))
            .map(|artist| ArtistRef {
                provider: Provider::Spotify,
                id: artist.id,
                name: artist.title,
            }))
    }

    async fn apple_artist(
        self: &Arc<Self>,
        session: Session,
        artist: ArtistRef,
        key: String,
    ) -> Answer<ArtistEntry> {
        let storefront = storefront_of(Some(&session), None);
        let path = format!(
            "catalog/{storefront}/artists/{}?views={}",
            artist.id,
            VIEWS.join(",")
        );
        let json = self.apple(&session, &path).await?;
        let views = json.and_then(|json| apple_catalog::parse_artist_views(&json, &storefront));
        let Some(views) = views else {
            return Ok(None);
        };
        let views: HashMap<String, ItemPage> = views
            .into_iter()
            .map(|view| (view.name, view.value))
            .collect();
        let items = |view: &str| {
            views
                .get(view)
                .map_or_else(Vec::new, |page| page.items.clone())
        };
        let start = ArtistCatalog {
            artist,
            top_songs: items(TOP_SONGS),
            latest_release: items(LATEST).into_iter().next(),
            albums: items(ALBUMS),
            singles: items(SINGLES),
            live_albums: items(LIVE),
            compilations: items(COMPILATIONS),
            appears_on: items(APPEARS_ON),
            playlists: items(PLAYLISTS),
            music_videos: items(VIDEOS),
        };
        self.remember_videos(&start.music_videos);
        // Top songs is a short list by nature, so what it has further on is never read.
        let has_more = views
            .iter()
            .any(|(name, page)| name != TOP_SONGS && name != LATEST && page.next.is_some());
        let whole = has_more.then(|| {
            let (client, start) = (Arc::clone(self), start.clone());
            Shared::start(async move {
                match client
                    .rest_of_views(&session, &storefront, start, views)
                    .await
                {
                    Ok(whole) => Some(whole),
                    Err(error) => {
                        client.log_catalog(&error);
                        client.artists.remove(&key);
                        None
                    }
                }
            })
        });
        Ok(Some(ArtistEntry { start, whole }))
    }

    async fn rest_of_views(
        &self,
        session: &Session,
        storefront: &str,
        start: ArtistCatalog,
        mut views: HashMap<String, ItemPage>,
    ) -> Result<ArtistCatalog, Failure> {
        let wanted = [
            ALBUMS,
            SINGLES,
            LIVE,
            COMPILATIONS,
            APPEARS_ON,
            PLAYLISTS,
            VIDEOS,
        ];
        let pages = wanted.map(|view| {
            let page = views.remove(view).unwrap_or_default();
            self.read_to_end(session, storefront, page)
        });
        let mut lists = Vec::new();
        for list in at_once(wanted.len(), pages).await {
            lists.push(list?);
        }
        let mut lists = lists.into_iter();
        let mut next = || lists.next().unwrap_or_default();
        let whole = ArtistCatalog {
            albums: next(),
            singles: next(),
            live_albums: next(),
            compilations: next(),
            appears_on: next(),
            playlists: next(),
            music_videos: next(),
            ..start
        };
        self.remember_videos(&whole.music_videos);
        Ok(whole)
    }

    /// A page that cannot be read ends the list there: what was read is still worth showing.
    async fn read_to_end(
        &self,
        session: &Session,
        storefront: &str,
        first: ItemPage,
    ) -> Result<Vec<Item>, Failure> {
        let ItemPage {
            mut items,
            mut next,
        } = first;
        for _ in 1..MOST_PAGES_PER_VIEW {
            let Some(path) = next else { break };
            let Some(json) = self.apple(session, &path).await? else {
                break;
            };
            let page = apple_catalog::parse_page(&json, storefront);
            items.extend(page.items);
            next = page.next;
        }
        Ok(items)
    }

    async fn spotify_artist(
        self: &Arc<Self>,
        session: Session,
        artist: ArtistRef,
    ) -> Option<ArtistEntry> {
        let uri = format!("spotify:artist:{}", artist.id);
        // Everything is asked for at the same time; the overview is what the page starts with.
        let sections = {
            let (client, session) = (Arc::clone(self), session.clone());
            let (uri, name) = (uri.clone(), artist.name.clone());
            Shared::start(async move { client.spotify_sections(&session, &uri, &name).await })
        };
        let variables = json!({
            "uri": uri,
            "locale": "",
            "preReleaseV2": false,
            "includeMusicVideoPreviews": false,
        });
        let json = self
            .spotify_or_none(&session, "queryArtistOverview", variables)
            .await?;
        let start = artist::parse_overview(&json, artist)?;
        let first = start.clone();
        let whole = Shared::start(async move { Some(sections.get().await.join(first)) });
        Some(ArtistEntry {
            start,
            whole: Some(whole),
        })
    }

    /// The links of the pictures Spotify has of an artist; none when it is not signed in.
    pub async fn artist_pictures(self: &Arc<Self>, name: &str) -> Vec<String> {
        let Some(session) = self.usable(Provider::Spotify) else {
            return Vec::new();
        };
        let artist = match self.find_artist(&session, name).await {
            Ok(Some(artist)) => artist,
            Ok(None) => return Vec::new(),
            Err(error) => {
                self.log_catalog(&error);
                return Vec::new();
            }
        };
        let variables = json!({
            "uri": format!("spotify:artist:{}", artist.id),
            "locale": "",
            "preReleaseV2": false,
            "includeMusicVideoPreviews": false,
        });
        let json = self
            .spotify_or_none(&session, "queryArtistOverview", variables)
            .await;
        json.map_or_else(Vec::new, |json| artist::parse_pictures(&json))
    }

    async fn spotify_sections(
        self: &Arc<Self>,
        session: &Session,
        uri: &str,
        name: &str,
    ) -> Sections {
        let others = [
            ("queryArtistPlaylists", json!({ "uri": uri })),
            ("queryArtistAppearsOn", json!({ "uri": uri })),
            (
                "queryArtistRelatedVideos",
                json!({
                    "uri": uri,
                    "showMapped": true,
                    "showUnmapped": false,
                    "limit": VIDEOS_PER_PAGE,
                    "offset": 0,
                }),
            ),
        ]
        .map(|(query, variables)| self.spotify_or_none(session, query, variables));
        let (releases, others) = both(
            self.spotify_releases(session, uri, name),
            at_once(others.len(), others),
        )
        .await;
        let mut others = others.into_iter().map(Option::unwrap_or_default);
        let mut next = || others.next().unwrap_or_default();
        Sections {
            releases,
            playlists: artist::parse_playlists(&next()),
            appears_on: artist::parse_appears_on(&next()),
            videos: artist::parse_music_videos(&next()),
        }
    }

    /// The first page says how many releases there are, so the others are read together.
    async fn spotify_releases(
        self: &Arc<Self>,
        session: &Session,
        uri: &str,
        name: &str,
    ) -> Vec<Release> {
        let read = |offset: usize| async move {
            let variables = json!({
                "uri": uri,
                "offset": offset,
                "limit": RELEASES_PER_PAGE,
                "order": "DATE_DESC",
            });
            self.spotify_or_none(session, "queryArtistDiscographyAll", variables)
                .await
                .map_or_else(ReleasePage::default, |json| {
                    artist::parse_releases(&json, name)
                })
        };
        let first = read(0).await;
        let count = usize::try_from(first.total_count).unwrap_or(0);
        let offsets = (RELEASES_PER_PAGE..count.min(MOST_RELEASES)).step_by(RELEASES_PER_PAGE);
        let rest = at_once(PARALLEL_REQUESTS, offsets.map(read)).await;
        let mut releases = first.releases;
        releases.extend(rest.into_iter().flat_map(|page| page.releases));
        releases
    }

    /// The songs of each of an artist's releases, newest first. A release that cannot be read is left
    /// out; `None` when none could be.
    pub async fn songs_of(self: &Arc<Self>, releases: Vec<Item>) -> Option<Vec<AlbumSongs>> {
        let releases = newest_first(releases);
        let session = self.catalog_session()?;
        let found = match session.provider {
            Provider::AppleMusic => self.apple_songs_of(&session, releases).await,
            Provider::Spotify => Ok(self.spotify_songs_of(&session, releases).await),
        };
        match found {
            Ok(albums) => (!albums.is_empty()).then_some(albums),
            Err(error) => {
                self.log_catalog(&error);
                None
            }
        }
    }

    async fn apple_songs_of(
        &self,
        session: &Session,
        releases: Vec<Item>,
    ) -> Result<Vec<AlbumSongs>, Failure> {
        let storefront = storefront_of(Some(session), None);
        let requests = releases.chunks(ALBUMS_PER_REQUEST).map(|chunk| {
            let ids: Vec<&str> = chunk.iter().map(|release| release.id.as_str()).collect();
            let path = format!("catalog/{storefront}/albums?ids={}", ids.join(","));
            async move { self.apple(session, &path).await }
        });
        let mut songs = HashMap::new();
        for answer in at_once(PARALLEL_REQUESTS, requests).await {
            if let Some(json) = answer? {
                for album in apple_catalog::parse_album_songs(&json, &storefront) {
                    songs.insert(album.name, album.value);
                }
            }
        }
        Ok(releases
            .into_iter()
            .filter_map(|album| {
                let songs = songs.remove(&album.id)?;
                Some(AlbumSongs { album, songs })
            })
            .collect())
    }

    async fn spotify_songs_of(
        self: &Arc<Self>,
        session: &Session,
        releases: Vec<Item>,
    ) -> Vec<AlbumSongs> {
        let requests = releases.into_iter().map(|album| async move {
            let songs = self.spotify_album_songs(session, &album.id).await;
            AlbumSongs { album, songs }
        });
        let mut albums = at_once(PARALLEL_REQUESTS, requests).await;
        albums.retain(|album| !album.songs.is_empty());
        albums
    }
}

/// The parts of a Spotify artist that have queries of their own.
#[derive(Debug, Clone, Default)]
struct Sections {
    releases: Vec<Release>,
    playlists: Vec<Item>,
    appears_on: Vec<Item>,
    videos: Vec<Item>,
}

impl Sections {
    fn join(self, start: ArtistCatalog) -> ArtistCatalog {
        // The overview has the start of each section, which stands when the section's own query
        // gives nothing.
        let fuller = |whole: Vec<Item>, first| if whole.is_empty() { first } else { whole };
        let of = |wanted: ReleaseType| {
            let releases = self.releases.iter();
            releases
                .filter(|release| release.release_type == wanted)
                .map(|release| release.item.clone())
                .collect()
        };
        ArtistCatalog {
            albums: of(ReleaseType::Album),
            singles: of(ReleaseType::Single),
            compilations: of(ReleaseType::Compilation),
            playlists: fuller(self.playlists, start.playlists),
            appears_on: fuller(self.appears_on, start.appears_on),
            music_videos: fuller(self.videos, start.music_videos),
            ..start
        }
    }
}

#[cfg(test)]
mod order_tests {
    use super::*;
    use serde_json::json;

    #[test]
    fn releases_are_listed_once_newest_first() {
        let release = |id: &str, year: u32| -> Item {
            serde_json::from_value(json!({
                "id": id, "title": id, "subtitle": "", "duration": 0, "trackCount": 0,
                "year": year, "kind": "album", "provider": "spotify", "album": ""
            }))
            .expect("item")
        };
        let releases = [("a", 2001), ("b", 2020), ("a", 2001), ("c", 2001)];
        let releases = newest_first(releases.map(|(id, year)| release(id, year)).into());
        let ids: Vec<_> = releases.iter().map(|release| &*release.id).collect();
        assert_eq!(ids, ["b", "a", "c"]);
    }
}
