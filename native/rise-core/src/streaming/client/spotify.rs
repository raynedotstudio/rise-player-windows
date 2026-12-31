//! Spotify: what its own web player asks, with the signed-in account's session. Each query is named
//! by a hash that changes when Spotify updates the query. A hash Spotify no longer knows is read
//! again from the web player's scripts, so an update there does not need one here.

use std::collections::HashMap;
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

use serde_json::{json, Value};

use super::net::{Request, BROWSER};
use super::{Answer, Client, Problem, Resolution, Session};
use crate::streaming::item_ref::{ItemRef, RefKind};
use crate::streaming::links::{self, SpotifyLinkKind};
use crate::streaming::matching::album_match_key;
use crate::streaming::model::{Item, Origin, PlaylistDetails, Provider, Track};
use crate::streaming::node::{read_or_default, Node};
use crate::streaming::spotify::account::{self, Plan};
use crate::streaming::spotify::{
    canvas, catalog, id_of, is_id, scripts, search, web_page_of, TRACK_PREFIX,
};
use crate::tasks::{at_once, both, lock, Shared};
use crate::text::{case_key, encode_component, filled, is_blank, owned};

const QUERIES: &str = "https://api-partner.spotify.com/pathfinder/v2/query";
const CANVASES: &str = "https://spclient.wg.spotify.com/canvaz-cache/v0/canvases";
/// What Spotify's own clients load to decide what an account may do.
const PRODUCT_STATE: &str = "https://spclient.wg.spotify.com/melody/v1/product_state";
/// Spotify's public API limits the web player's token tightly, so it is only asked second.
const ME: &str = "https://api.spotify.com/v1/me";
const WEB_PLAYER: &str = "https://open.spotify.com/";

const UNKNOWN_QUERY: &str = "PersistedQueryNotFound";

/// The scripts that define the queries the main one does not: those of the search, artist and
/// browse pages.
const PAGE_SCRIPTS: [&str; 3] = ["xpui-routes-search", "xpui-routes-artist", "browse-v2"];

/// The page is small; its script is several megabytes and defines the queries all through it.
const MOST_PAGE_BYTES: usize = 2 * 1024 * 1024;
const MOST_SCRIPT_BYTES: usize = 16 * 1024 * 1024;

/// The scripts are read at most this often, however many queries Spotify turns down meanwhile.
const REFRESH_INTERVAL: Duration = Duration::from_secs(10 * 60);

/// How many of an album's songs are read: enough for nearly every album in one request.
const ALBUM_SONGS: usize = 50;
/// A playlist's songs are matched one by one, so only its first are.
const MOST_MATCHED: usize = 25;
const MATCHED_AT_ONCE: usize = 8;

/// The first songs, episodes or chapters of a list that is not an album.
const LIST_SONGS: usize = 50;

const HASHES: [(&str, &str); 19] = [
    (
        "profileAttributes",
        "08ffb4730af3746e04a8301396f20875dbbce10c75243803091a9274eacc8ac0",
    ),
    (
        "home",
        "b15801631eddd11480e2ffff75f2e7e68678c3f2fa4e9893829ee6b7dff1ff0b",
    ),
    (
        "libraryV3",
        "83c39c86ce0bd2f045ba068154ef1bf7a75483951fa1c7f1bf28a77b9540f38c",
    ),
    (
        "fetchLibraryTracks",
        "087278b20b743578a6262c2b0b4bcd20d879c503cc359a2285baf083ef944240",
    ),
    (
        "getAlbum",
        "0b6ce3511e1b02e4a40fa95440f992acbe85080eb308af9194322d708fc1914f",
    ),
    (
        "getTrack",
        "e7b1bf4e95cb3d733d48b442f93006e9712fd504e8b88d7a82e6e3bac9306a6b",
    ),
    (
        "fetchPlaylist",
        "5c94045b048151be305a86df3e5c339309cbe07082e2f7975dbf14b055b06e6b",
    ),
    (
        "searchDesktop",
        "dd4baf2c2759133c5422531bda654eadd8363589991778e0496abb8b9d9a40bc",
    ),
    (
        "queryArtistOverview",
        "eafb1620d783ece118e72fbfede2b0064483e029d3c1aafafa1c2de0e25a89e7",
    ),
    (
        "queryArtistDiscographyAll",
        "5e07d323febb57b4a56a42abbf781490e58764aa45feb6e3dc0591564fc56599",
    ),
    (
        "queryArtistPlaylists",
        "54f7e5a5a2af05b7dc98526df376a46c6b15c05440c8dfdc8f6cecb1a807eca7",
    ),
    (
        "queryArtistAppearsOn",
        "9a4bb7a20d6720fe52d7b47bc001cfa91940ddf5e7113761460b4a288d18a4c1",
    ),
    (
        "queryArtistRelatedVideos",
        "7c391a047143eff8a698121b8b55e92cdc2c862f92870f10899bd3ed7d1a9f01",
    ),
    (
        "browseAll",
        "dbd8b55e09a58afc52eab438bc228ba28fd72ac2f2148c6c26354980e4579001",
    ),
    (
        "browsePage",
        "b59fec47e2f28e739e0932e3213132c4feea2d7b0c931872d7d636e83f9d4796",
    ),
    (
        "queryPodcastEpisodes",
        "3539d746cf882f3909660de40b4ef472b3f5893a0761d617c282541de5d412c5",
    ),
    (
        "queryBookChapters",
        "8f342d1c624755901657fa65cbb80dd3bacbcca2f6d802f570ae3269d59a403e",
    ),
    (
        "getEpisodeOrChapter",
        "ba44ed60ac53e1dee63e6a9afd961ed14ecfd222fe5a1c0d8864172be1508266",
    ),
    (
        "queryShowMetadataV2",
        "7bf63b90dd8f0390e0973bf9ad40ee340732153ee45d942d251183aaa35d4714",
    ),
];

/// The hashes that name the queries, as far as they are known.
#[derive(Debug)]
pub(super) struct Queries {
    hashes: Mutex<HashMap<String, String>>,
    refresh: Mutex<Refresh>,
}

#[derive(Debug, Default)]
struct Refresh {
    /// The scripts being read, for every query that was turned down meanwhile to wait for.
    running: Option<Arc<Shared<()>>>,
    /// When they were last read successfully.
    done: Option<Instant>,
}

impl Default for Queries {
    fn default() -> Self {
        Self {
            hashes: Mutex::new(HashMap::from(
                HASHES.map(|(name, hash)| (name.to_owned(), hash.to_owned())),
            )),
            refresh: Mutex::default(),
        }
    }
}

impl Queries {
    fn hash(&self, name: &str) -> String {
        lock(&self.hashes).get(name).cloned().unwrap_or_default()
    }
}

/// Adds what Spotify's web player sends with every request, besides its access token.
pub(super) fn as_web_player(request: Request, session: &Session) -> Request {
    let request = request
        .header("app-platform", "WebPlayer")
        .header("Origin", "https://open.spotify.com")
        .header("Referer", "https://open.spotify.com/");
    match session.secondary_token.as_deref().and_then(filled) {
        Some(token) => request.header("client-token", token),
        None => request,
    }
}

impl Client {
    /// The JSON answer to a query; `None` when it could not be asked.
    pub(super) async fn spotify(
        self: &Arc<Self>,
        session: &Session,
        name: &str,
        variables: &Value,
    ) -> Answer<Vec<u8>> {
        let hash = self.queries.hash(name);
        let answer = self.send_query(session, name, variables, &hash).await?;
        let is_unknown = answer
            .as_deref()
            .is_some_and(|json| String::from_utf8_lossy(json).contains(UNKNOWN_QUERY));
        if !is_unknown {
            return Ok(answer);
        }
        self.refresh_queries().await;
        let newer = self.queries.hash(name);
        if newer == hash {
            self.net.log(format!(
                "Spotify no longer knows the {name} query, and its web player gives no newer one."
            ));
            return Ok(None);
        }
        self.send_query(session, name, variables, &newer).await
    }

    /// As [`Client::spotify`], where a sign-in that is turned down is no answer like any other.
    pub(super) async fn spotify_or_none(
        self: &Arc<Self>,
        session: &Session,
        name: &str,
        variables: Value,
    ) -> Option<Vec<u8>> {
        self.spotify(session, name, &variables).await.ok().flatten()
    }

    async fn send_query(
        &self,
        session: &Session,
        name: &str,
        variables: &Value,
        hash: &str,
    ) -> Answer<Vec<u8>> {
        let body = json!({
            "variables": variables,
            "operationName": name,
            "extensions": { "persistedQuery": { "version": 1, "sha256Hash": hash } },
        });
        let request = Request::post(
            QUERIES,
            "application/json; charset=utf-8",
            body.to_string().into_bytes(),
        );
        self.net
            .authorized(session, as_web_player(request, session))
            .await
    }

    async fn refresh_queries(self: &Arc<Self>) {
        // Queries sent together are turned down together: one reading of the scripts does for all.
        let running = {
            let mut refresh = lock(&self.queries.refresh);
            match &refresh.running {
                Some(running) => Arc::clone(running),
                None if refresh
                    .done
                    .is_some_and(|at| at.elapsed() < REFRESH_INTERVAL) =>
                {
                    return
                }
                None => {
                    let running = Shared::empty();
                    refresh.running = Some(Arc::clone(&running));
                    drop(refresh);
                    running.run(Arc::clone(self).read_scripts());
                    running
                }
            }
        };
        running.get().await;
    }

    async fn read_scripts(self: Arc<Self>) {
        if let Some(hashes) = self.current_hashes().await {
            let mut known = lock(&self.queries.hashes);
            for (name, hash) in hashes {
                if let Some(place) = known.get_mut(&name) {
                    *place = hash;
                }
            }
            drop(known);
            lock(&self.queries.refresh).done = Some(Instant::now());
        }
        lock(&self.queries.refresh).running = None;
    }

    async fn current_hashes(&self) -> Option<Vec<(String, String)>> {
        let page = self.web_player_text(WEB_PLAYER, MOST_PAGE_BYTES).await?;
        let main = scripts::find_main_script(&page)?;
        let main = self.web_player_text(main, MOST_SCRIPT_BYTES).await?;
        let pages = scripts::find_page_scripts(&main, &PAGE_SCRIPTS.map(str::to_owned));
        let pages = pages
            .iter()
            .map(|url| self.web_player_text(url, MOST_SCRIPT_BYTES));
        let pages = at_once(PAGE_SCRIPTS.len(), pages).await;
        let mut hashes = Vec::new();
        for script in std::iter::once(main).chain(pages.into_iter().flatten()) {
            hashes.extend(scripts::read_query_hashes(&script));
        }
        Some(hashes)
    }

    async fn web_player_text(&self, url: &str, most: usize) -> Option<String> {
        let request = Request::get(url)
            .header("User-Agent", BROWSER)
            .at_most(most);
        let text = self.net.public(request).await?;
        Some(String::from_utf8_lossy(&text).into_owned())
    }

    pub(super) async fn spotify_search(
        self: &Arc<Self>,
        session: &Session,
        term: &str,
        limit: usize,
        offset: usize,
    ) -> Option<Vec<u8>> {
        let variables = json!({
            "searchTerm": term,
            "offset": offset,
            "limit": limit,
            "numberOfTopResults": 5,
            "includeAudiobooks": false,
            "includeArtistHasConcertsField": false,
            "includePreReleases": false,
            "includeAlbumPreReleases": false,
            "includeLocalConcertsField": false,
            "includeAuthors": false,
            "includeEpisodeContentRatingsV2": false,
        });
        self.spotify_or_none(session, "searchDesktop", variables)
            .await
    }

    async fn album_answer(
        self: &Arc<Self>,
        session: &Session,
        id: &str,
        limit: usize,
    ) -> Option<Vec<u8>> {
        let uri = format!("spotify:album:{id}");
        let variables = json!({ "uri": uri, "locale": "", "offset": 0, "limit": limit });
        self.spotify_or_none(session, "getAlbum", variables).await
    }

    async fn playlist_answer(
        self: &Arc<Self>,
        session: &Session,
        id: &str,
        limit: usize,
    ) -> Option<Vec<u8>> {
        let variables = json!({
            "uri": format!("spotify:playlist:{id}"),
            "offset": 0,
            "limit": limit,
            "enableWatchFeedEntrypoint": false,
            "includeEpisodeContentRatingsV2": false,
        });
        self.spotify_or_none(session, "fetchPlaylist", variables)
            .await
    }

    /// An album's songs, in its order; none when it cannot be read.
    pub(super) async fn spotify_album_songs(
        self: &Arc<Self>,
        session: &Session,
        id: &str,
    ) -> Vec<Item> {
        let answer = self.album_answer(session, id, ALBUM_SONGS).await;
        answer.map_or_else(Vec::new, |json| catalog::parse_album_songs(&json))
    }

    /// What a Spotify link plays: its songs, with Apple's details and artwork, so that they look
    /// like those of an Apple Music link.
    pub async fn resolve_spotify(self: &Arc<Self>, url: &str) -> Resolution {
        let Some((kind, id)) = links::try_parse_spotify_url(url) else {
            return Resolution::failed(Problem::NotSupported);
        };
        // Neither Apple Music nor the page for other sites has these as Spotify does.
        if matches!(kind, SpotifyLinkKind::Show | SpotifyLinkKind::Episode) {
            let tracks = self.linked_songs(kind, id).await;
            return match tracks.is_empty() {
                false => Resolution::of(tracks),
                true if self.usable(Provider::Spotify).is_none() => {
                    Resolution::failed(Problem::SignIn)
                }
                true => Resolution::failed(Problem::NoTracks),
            };
        }
        let mut tracks = self.linked_songs(kind, id).await;
        if tracks.is_empty() {
            tracks = self.embedded_songs(kind, id).await;
        }
        if tracks.is_empty() && kind == SpotifyLinkKind::Track {
            tracks.extend(self.embedded_title(url).await);
        }
        if tracks.is_empty() {
            return Resolution::failed(Problem::NoTracks);
        }
        // Every track keeps the id that plays it in Spotify's own player.
        let only = (kind == SpotifyLinkKind::Track && tracks.len() == 1).then_some(id);
        for track in &mut tracks {
            if track.spotify_id.is_none() {
                let own = track.track_id.as_deref();
                track.spotify_id = own
                    .filter(|id| is_id(id))
                    .or_else(|| id_of(own?, TRACK_PREFIX))
                    .or(only)
                    .map(str::to_owned);
            }
        }
        Resolution::of(self.with_apple_details(tracks).await)
    }

    async fn linked_songs(self: &Arc<Self>, kind: SpotifyLinkKind, id: &str) -> Vec<Track> {
        let Some(session) = self.usable(Provider::Spotify) else {
            return Vec::new();
        };
        let songs = match kind {
            SpotifyLinkKind::Album => self.spotify_album_songs(&session, id).await,
            SpotifyLinkKind::Playlist => self
                .playlist_answer(&session, id, LIST_SONGS)
                .await
                .map_or_else(Vec::new, |json| catalog::parse_playlist_songs(&json)),
            SpotifyLinkKind::Show => self.show_songs(&session, id).await,
            SpotifyLinkKind::Episode => {
                let variables = json!({ "uri": format!("spotify:episode:{id}") });
                let json = self
                    .spotify_or_none(&session, "getEpisodeOrChapter", variables)
                    .await;
                let episode = json.and_then(|json| catalog::parse_episode(&json));
                episode.into_iter().collect()
            }
            SpotifyLinkKind::Track | SpotifyLinkKind::Artist => return Vec::new(),
        };
        songs.iter().map(Item::to_track).collect()
    }

    /// The episodes of a podcast or the chapters of an audiobook. Its link does not say which it is.
    async fn show_songs(self: &Arc<Self>, session: &Session, id: &str) -> Vec<Item> {
        let uri = format!("spotify:show:{id}");
        let variables = json!({ "uri": uri, "offset": 0, "limit": LIST_SONGS });
        let (episodes, chapters) = both(
            self.spotify_or_none(session, "queryPodcastEpisodes", variables.clone()),
            self.spotify_or_none(session, "queryBookChapters", variables),
        )
        .await;
        let lists = [episodes, chapters].into_iter().flatten();
        let mut lists = lists.map(|json| catalog::parse_episodes(&json));
        lists.find(|list| !list.is_empty()).unwrap_or_default()
    }

    /// The songs the page made for other sites lists, which needs no sign-in.
    async fn embedded_songs(&self, kind: SpotifyLinkKind, id: &str) -> Vec<Track> {
        let kind = match kind {
            SpotifyLinkKind::Track => "track",
            SpotifyLinkKind::Album => "album",
            SpotifyLinkKind::Artist => "artist",
            SpotifyLinkKind::Playlist => "playlist",
            SpotifyLinkKind::Show => "show",
            SpotifyLinkKind::Episode => "episode",
        };
        let url = format!("https://open.spotify.com/embed/{kind}/{id}");
        let html = self
            .net
            .public(Request::get(url).at_most(1024 * 1024))
            .await;
        let html = html.unwrap_or_default();
        crate::streaming::catalog::parse_spotify_embed_html(&String::from_utf8_lossy(&html))
            .into_iter()
            .map(Track::from)
            .collect()
    }

    /// What a song or episode is called and its cover, for which nobody has to be signed in.
    pub(super) async fn public_song(&self, uri: &str) -> Option<Track> {
        if let Some(id) = id_of(uri, TRACK_PREFIX) {
            let songs = self.embedded_songs(SpotifyLinkKind::Track, id).await;
            if let Some(song) = songs.into_iter().find(|song| song.artwork_url.is_some()) {
                return Some(song);
            }
        }
        self.embedded_title(&web_page_of(uri)?).await
    }

    /// At least a title and cover, for a track whose page has no songs to read.
    async fn embedded_title(&self, url: &str) -> Option<Track> {
        let url = format!(
            "https://open.spotify.com/oembed?url={}",
            encode_component(url)
        );
        let json = self
            .net
            .public(Request::get(url).at_most(128 * 1024))
            .await?;
        read_or_default(&json, |root: Node<'_>| {
            Some(Track {
                title: root.filled("title")?.trim().to_owned(),
                artwork_url: owned(root.text("thumbnail_url")),
                ..Track::default()
            })
        })
    }

    async fn with_apple_details(self: &Arc<Self>, tracks: Vec<Track>) -> Vec<Track> {
        let (artist, album) = (tracks[0].artist.clone(), tracks[0].album.clone());
        if tracks.len() > 1 && !is_blank(&album) {
            let mut by_title = HashMap::new();
            for track in self.find_album_tracks(&artist, &album).await {
                by_title
                    .entry(album_match_key(&track.title))
                    .or_insert(track);
            }
            return tracks
                .into_iter()
                .map(|track| {
                    let apple = by_title.get(&album_match_key(&track.title)).cloned();
                    merge(track, apple)
                })
                .collect();
        }
        // A playlist has no album to look up in one request.
        let mut rest = tracks;
        let unmatched = rest.split_off(rest.len().min(MOST_MATCHED));
        let matched = rest.into_iter().map(|track| async move {
            let apple = self.find_track(&track.title, &track.artist).await;
            merge(track, apple)
        });
        let mut all = at_once(MATCHED_AT_ONCE, matched).await;
        all.extend(unmatched);
        all
    }

    pub(super) async fn spotify_playlist_details(
        self: &Arc<Self>,
        url: &str,
    ) -> Option<PlaylistDetails> {
        let (kind, id) = links::try_parse_spotify_url(url)?;
        let session = self.usable(Provider::Spotify)?;
        if kind == SpotifyLinkKind::Show {
            let variables = json!({ "uri": format!("spotify:show:{id}") });
            let query = "queryShowMetadataV2";
            let json = self.spotify_or_none(&session, query, variables).await?;
            return catalog::parse_show_details(&json);
        }
        if kind != SpotifyLinkKind::Playlist {
            return None;
        }
        let json = self.playlist_answer(&session, id, 1).await?;
        catalog::parse_playlist_details(&json)
    }

    /// A playlist's name, curator, description and cover, from the service its link is of; `None`
    /// when signed out or the link is not a playlist's.
    pub async fn playlist_details(self: &Arc<Self>, url: &str) -> Option<PlaylistDetails> {
        if links::try_parse_spotify_url(url).is_some() {
            self.spotify_playlist_details(url).await
        } else {
            self.apple_playlist_details(url).await
        }
    }

    pub(super) async fn spotify_origin(self: &Arc<Self>, item: &ItemRef) -> Option<Origin> {
        let session = self.usable(Provider::Spotify)?;
        if item.kind == RefKind::Song {
            let variables = json!({ "uri": format!("{TRACK_PREFIX}{}", item.id) });
            let json = self
                .spotify_or_none(&session, "getTrack", variables)
                .await?;
            return catalog::parse_track_origin(&json);
        }
        let json = self.album_answer(&session, &item.id, 1).await?;
        catalog::parse_album_origin(&json)
    }

    /// The plan the account of a sign-in is on; it need not be saved yet.
    pub async fn spotify_plan(&self, session: &Session) -> Plan {
        let plan = self.plan_from(session, PRODUCT_STATE, true).await;
        if plan == Plan::Unknown {
            self.plan_from(session, ME, false).await
        } else {
            plan
        }
    }

    /// The country of an account, as `gb`.
    pub(super) async fn spotify_country(&self, session: &Session) -> Option<String> {
        for url in [PRODUCT_STATE, ME] {
            let request = as_web_player(Request::get(url), session);
            let answer = self.net.authorized(session, request).await.ok().flatten();
            if let Some(country) = answer.and_then(|json| account::parse_country(&json)) {
                return Some(country);
            }
        }
        None
    }

    async fn plan_from(&self, session: &Session, url: &str, is_product_state: bool) -> Plan {
        let request = as_web_player(Request::get(url), session);
        match self.net.authorized(session, request).await {
            Ok(json) => account::parse_plan(&json.unwrap_or_default(), is_product_state),
            Err(error) => {
                self.net.log(format!("Spotify plan check: {error}"));
                Plan::Unknown
            }
        }
    }

    /// An album's Canvas, the looping video Spotify shows behind a track: that of the first track
    /// that has one. An album from elsewhere is found on Spotify by its title and artist.
    pub async fn canvas(
        self: &Arc<Self>,
        title: &str,
        artist: &str,
        album_url: Option<&str>,
    ) -> Option<String> {
        let session = self.usable(Provider::Spotify)?;
        let id = album_url
            .and_then(links::try_parse_spotify_url)
            .filter(|(kind, _)| *kind == SpotifyLinkKind::Album)
            .map(|(_, id)| id.to_owned());
        if id.is_none() && is_blank(title) {
            return None;
        }
        let key = id
            .clone()
            .unwrap_or_else(|| case_key(&format!("{}\n{}", artist.trim(), title.trim())));
        let client = Arc::clone(self);
        let (title, artist) = (title.to_owned(), artist.to_owned());
        let found = self.canvases.get(key, || async move {
            client.find_canvas(&session, id, &title, &artist).await
        });
        match found.await {
            Ok(found) => found?,
            Err(error) => {
                self.net
                    .log(format!("Spotify Canvas lookup failed: {error}"));
                None
            }
        }
    }

    /// `Some(None)` is an album without a canvas.
    async fn find_canvas(
        self: &Arc<Self>,
        session: &Session,
        id: Option<String>,
        title: &str,
        artist: &str,
    ) -> Answer<Option<String>> {
        let id = match id {
            Some(id) => id,
            None => {
                let term = format!("{title} {artist}");
                let Some(json) = self.spotify_search(session, term.trim(), 10, 0).await else {
                    return Ok(None);
                };
                match search::find_album_id(&json, title, artist) {
                    Some(id) => id,
                    None => return Ok(Some(None)),
                }
            }
        };
        let songs = self.spotify_album_songs(session, &id).await;
        let uris: Vec<String> = songs.iter().filter_map(Item::queue_path).collect();
        // An album always has songs, so none means it could not be read.
        if uris.is_empty() {
            return Ok(None);
        }
        self.canvas_of(session, &uris).await
    }

    /// A song's own Canvas. A song from elsewhere is found on Spotify by its title and artist.
    pub async fn song_canvas(
        self: &Arc<Self>,
        title: &str,
        artist: &str,
        path: Option<&str>,
    ) -> Option<String> {
        let session = self.usable(Provider::Spotify)?;
        let id = path
            .and_then(|path| {
                id_of(path, TRACK_PREFIX).or_else(|| {
                    links::try_parse_spotify_url(path)
                        .filter(|(kind, _)| *kind == SpotifyLinkKind::Track)
                        .map(|(_, id)| id)
                })
            })
            .map(str::to_owned);
        if id.is_none() && is_blank(title) {
            return None;
        }
        // Albums are kept in the same place, by their ids or names.
        let key = match &id {
            Some(id) => format!("{TRACK_PREFIX}{id}"),
            None => format!(
                "{TRACK_PREFIX}{}",
                case_key(&format!("{}\n{}", artist.trim(), title.trim()))
            ),
        };
        let client = Arc::clone(self);
        let (title, artist) = (title.to_owned(), artist.to_owned());
        let found = self.canvases.get(key, || async move {
            let id = match id {
                Some(id) => id,
                None => {
                    let term = format!("{title} {artist}");
                    let Some(json) = client.spotify_search(&session, term.trim(), 10, 0).await
                    else {
                        return Ok(None);
                    };
                    match search::find_track_id(&json, &title, &artist) {
                        Some(id) => id,
                        None => return Ok(Some(None)),
                    }
                }
            };
            client
                .canvas_of(&session, &[format!("{TRACK_PREFIX}{id}")])
                .await
        });
        match found.await {
            Ok(found) => found?,
            Err(error) => {
                self.net
                    .log(format!("Spotify Canvas lookup failed: {error}"));
                None
            }
        }
    }

    /// The Canvas of the first of these songs that has one. `Some(None)` when none does.
    async fn canvas_of(&self, session: &Session, uris: &[String]) -> Answer<Option<String>> {
        let request = Request::post(
            CANVASES,
            "application/x-protobuf",
            canvas::encode_request(uris),
        )
        .header("Accept", "application/protobuf");
        let answer = self
            .net
            .authorized(session, as_web_player(request, session))
            .await?;
        Ok(answer.map(|answer| {
            let videos = canvas::parse_response(&answer);
            uris.iter()
                .find_map(|uri| videos.iter().find(|video| video.track_uri == *uri))
                .map(|video| video.url.clone())
        }))
    }
}

/// Apple's details and artwork, with both services' ids: Spotify's own player plays the track, and
/// the Apple Music song is there when Spotify cannot play it here.
fn merge(own: Track, apple: Option<Track>) -> Track {
    let Some(apple) = apple else { return own };
    let better = |apple: String, own: String| if is_blank(&apple) { own } else { apple };
    Track {
        title: better(apple.title, own.title),
        artist: better(apple.artist, own.artist),
        album: better(apple.album, own.album),
        artwork_url: apple.artwork_url.or(own.artwork_url),
        preview_url: own.preview_url.or(apple.preview_url),
        duration: if apple.duration > 0 {
            apple.duration
        } else {
            own.duration
        },
        track_id: own.track_id,
        apple_music_id: apple.apple_music_id,
        spotify_id: own.spotify_id,
        ..Track::default()
    }
}
