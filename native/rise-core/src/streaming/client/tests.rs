use std::collections::{HashSet, VecDeque};
use std::fs;
use std::future::Future;
use std::path::Path;
use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering};

use serde_json::{json, Value};

use super::*;
use crate::streaming::model::{ArtistRef, ItemKind};
use crate::streaming::spotify::account::Plan;
use crate::tasks::{lock, Task};

type Reply = Box<dyn Fn(&Request) -> Option<(u16, String)> + Send>;

#[derive(Default)]
pub(super) struct World {
    replies: Mutex<Vec<Reply>>,
    pub asked: Mutex<Vec<Request>>,
    pub waiting: Mutex<VecDeque<(u64, Option<Request>)>>,
    pauses: AtomicUsize,
    abandoned: AtomicUsize,
    changes: Mutex<Vec<Provider>>,
    pub library_changes: AtomicUsize,
    pub status_changes: AtomicUsize,
    pub waits: Mutex<Vec<(u64, u64)>>,
    pub orders: Mutex<Vec<(u64, Provider, Order)>>,
    pub soloist: Mutex<Vec<(u64, SoloistOrder)>>,
    pub channel: Mutex<Vec<ChannelOrder>>,
    pub has_direct: AtomicBool,
    pub direct: Mutex<Vec<DirectOrder>>,
    pub events: Mutex<Vec<(Provider, PlayerEvent)>>,
    log: Mutex<Vec<String>>,
}

struct FakeShell(Arc<World>);

impl Shell for FakeShell {
    fn send(&self, id: u64, request: &Request) {
        lock(&self.0.asked).push(request.clone());
        lock(&self.0.waiting).push_back((id, Some(request.clone())));
    }
    fn wait(&self, id: u64, ms: u64) {
        lock(&self.0.waits).push((id, ms));
        self.0.pauses.fetch_add(1, Ordering::SeqCst);
        lock(&self.0.waiting).push_back((id, None));
    }
    fn abandon(&self, _: u64) {
        self.0.abandoned.fetch_add(1, Ordering::SeqCst);
    }
    fn protect(&self, plain: &[u8]) -> Option<Vec<u8>> {
        Some(plain.iter().map(|b| b ^ 0x5A).collect())
    }
    fn unprotect(&self, secret: &[u8]) -> Option<Vec<u8>> {
        self.protect(secret)
    }
    fn session_changed(&self, provider: Provider) {
        lock(&self.0.changes).push(provider);
    }
    fn library_changed(&self) {
        self.0.library_changes.fetch_add(1, Ordering::SeqCst);
    }
    fn library_status_changed(&self) {
        self.0.status_changes.fetch_add(1, Ordering::SeqCst);
    }
    fn player_order(&self, id: u64, provider: Provider, order: &Order) {
        lock(&self.0.orders).push((id, provider, order.clone()));
    }
    fn soloist_order(&self, id: u64, order: &SoloistOrder) {
        lock(&self.0.soloist).push((id, order.clone()));
    }
    fn channel_order(&self, order: &ChannelOrder) {
        lock(&self.0.channel).push(order.clone());
    }
    fn has_direct_player(&self) -> bool {
        self.0.has_direct.load(Ordering::SeqCst)
    }
    fn direct_order(&self, order: &DirectOrder) {
        lock(&self.0.direct).push(order.clone());
    }
    fn player_event(&self, provider: Provider, event: &PlayerEvent) {
        lock(&self.0.events).push((provider, event.clone()));
    }
    fn log(&self, line: &str) {
        lock(&self.0.log).push(line.to_owned());
    }
}

pub(super) struct Stage {
    pub client: Arc<Client>,
    pub world: Arc<World>,
    pub folder: PathBuf,
}

impl Drop for Stage {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.folder);
    }
}

/// The real one would search the internet, where the answer is another each day.
fn no_yt_dlp(folder: PathBuf) -> YtDlp {
    YtDlp::fake(folder, Arc::new(|_, _, _| Err("there is none".to_owned())))
}

impl Stage {
    pub fn new() -> Self {
        Self::with(no_yt_dlp)
    }

    /// The next start of the app, with what `other` kept.
    pub fn reopen(other: &Self) -> Self {
        Self::at(other.folder.clone(), no_yt_dlp)
    }

    /// `yt_dlp` makes one for the folder it is given.
    pub fn with(yt_dlp: impl FnOnce(PathBuf) -> YtDlp) -> Self {
        static COUNT: AtomicUsize = AtomicUsize::new(0);
        let folder = std::env::temp_dir().join(format!(
            "rise-client-{}-{}",
            std::process::id(),
            COUNT.fetch_add(1, Ordering::SeqCst)
        ));
        Self::at(folder, yt_dlp)
    }

    fn at(folder: PathBuf, yt_dlp: impl FnOnce(PathBuf) -> YtDlp) -> Self {
        let world = Arc::new(World::default());
        let client = Client::with_yt_dlp(
            folder.clone(),
            folder.join("cache"),
            Box::new(FakeShell(Arc::clone(&world))),
            yt_dlp(folder.join("cache").join("yt-dlp")),
        );
        Self {
            client,
            world,
            folder,
        }
    }

    pub fn apple() -> Self {
        let stage = Self::new();
        stage.client.sign_in(apple_session());
        stage
    }

    pub fn spotify() -> Self {
        let stage = Self::new();
        stage.client.sign_in(spotify_session());
        stage
    }

    /// Answers requests whose address (and query, for Spotify) contains `part`. The latest wins.
    pub fn reply(&self, part: &str, status: u16, body: impl std::fmt::Display) -> &Self {
        let (part, body) = (part.to_owned(), body.to_string());
        self.reply_with(move |request| {
            let text = format!("{} {}", request.url, String::from_utf8_lossy(&request.body));
            text.contains(&part).then(|| (status, body.clone()))
        })
    }

    pub fn reply_with(
        &self,
        reply: impl Fn(&Request) -> Option<(u16, String)> + Send + 'static,
    ) -> &Self {
        lock(&self.world.replies).insert(0, Box::new(reply));
        self
    }

    pub fn start<T: Send + 'static>(
        &self,
        work: impl Future<Output = T> + Send + 'static,
    ) -> (Arc<Task>, Arc<Mutex<Option<T>>>) {
        let answer = Arc::new(Mutex::new(None));
        let out = Arc::clone(&answer);
        let task = Task::start(async move {
            let value = work.await;
            *lock(&out) = Some(value);
        });
        (task, answer)
    }

    /// Answers whatever is waiting until nothing is. What has no reply gets no answer.
    pub fn serve(&self) {
        while self.serve_one() {}
    }

    fn serve_one(&self) -> bool {
        let Some((id, request)) = lock(&self.world.waiting).pop_front() else {
            return false;
        };
        let reply = request.and_then(|request| {
            let replies = lock(&self.world.replies);
            replies.iter().find_map(|reply| reply(&request))
        });
        let (status, body) = reply.unwrap_or_default();
        self.client.answer(
            id,
            Response {
                status,
                body: body.into_bytes(),
                ..Response::default()
            },
        );
        true
    }

    /// Answers the requests that are waiting, and leaves the pauses.
    pub fn serve_requests(&self) {
        let mut pauses = Vec::new();
        loop {
            let Some((id, request)) = lock(&self.world.waiting).pop_front() else {
                break;
            };
            if request.is_some() {
                lock(&self.world.waiting).push_front((id, request));
                self.serve_one();
            } else {
                pauses.push((id, None));
            }
        }
        lock(&self.world.waiting).extend(pauses);
    }

    pub fn run<T: Send + 'static>(&self, work: impl Future<Output = T> + Send + 'static) -> T {
        let (_, answer) = self.start(work);
        // yt-dlp is waited for on a thread of its own.
        let started = Instant::now();
        while started.elapsed().as_secs() < 10 {
            self.serve();
            if let Some(value) = lock(&answer).take() {
                return value;
            }
            std::thread::sleep(std::time::Duration::from_millis(1));
        }
        panic!("it did not finish");
    }

    pub fn asked(&self, part: &str) -> usize {
        let asked = lock(&self.world.asked);
        asked.iter().filter(|r| r.url.contains(part)).count()
    }

    pub fn log(&self) -> String {
        lock(&self.world.log).join("\n")
    }
}

/// Calls a method on a stage's client and waits for it.
macro_rules! run {
    ($stage:expr, |$client:ident| $work:expr) => {{
        let $client = Arc::clone(&$stage.client);
        $stage.run(async move { $work.await })
    }};
}
pub(super) use run;

pub(super) fn apple_session() -> Session {
    Session {
        provider: Provider::AppleMusic,
        access_token: "dev".into(),
        secondary_token: Some("user".into()),
        storefront: Some("gb".into()),
        expires_at: None,
    }
}

pub(super) fn spotify_session() -> Session {
    Session {
        provider: Provider::Spotify,
        access_token: "bearer".into(),
        secondary_token: Some("client".into()),
        storefront: None,
        expires_at: Some(now_ms() + 3_000_000),
    }
}

fn songs(ids: std::ops::Range<usize>, next: Option<&str>) -> Value {
    let data: Vec<Value> = ids
        .map(|id| {
            json!({ "id": id.to_string(), "type": "songs", "attributes": {
                "name": format!("Song {id}"), "artistName": "Band", "albumName": "Record",
                "durationInMillis": 1000, "playParams": { "id": id.to_string() } } })
        })
        .collect();
    json!({ "data": data, "next": next })
}

fn write_store(folder: &Path, name: &str, text: &str, is_secret: bool) {
    let mask = if is_secret { 0x5A } else { 0 };
    let bytes: Vec<u8> = text.bytes().map(|b| b ^ mask).collect();
    fs::create_dir_all(folder).expect("folder");
    fs::write(folder.join(name), bytes).expect("write");
}

const RELEASED: &str = r#"{"AppleMusic":{"Provider":0,"AccessToken":"dev","SecondaryToken":"user","Storefront":"gb","ExpiresAt":null,"IsExpired":false},"Spotify":{"Provider":1,"AccessToken":"bearer","SecondaryToken":null,"Storefront":null,"ExpiresAt":"2020-01-01T00:00:00.1234567+00:00","IsExpired":true}}"#;

#[test]
fn a_sign_in_saved_by_a_released_version_still_works() {
    let stage = Stage::new();
    write_store(&stage.folder, "streaming-sessions.bin", RELEASED, true);
    assert_eq!(
        stage.client.session(Provider::AppleMusic),
        Some(apple_session())
    );
    // It has run out, so it cannot be used, but the listener is still signed in.
    assert_eq!(stage.client.session(Provider::Spotify), None);
    assert!(stage.client.has_signed_in(Provider::Spotify));

    let both = [Provider::AppleMusic, Provider::Spotify];
    assert_eq!(stage.client.signed_in_providers(), both);
    stage.client.put_first(Some(Provider::Spotify));
    assert_eq!(
        stage.client.signed_in_providers(),
        [Provider::Spotify, Provider::AppleMusic]
    );
}

#[test]
fn a_sign_in_is_written_the_way_released_versions_read_it() {
    let stage = Stage::new();
    let mut session = spotify_session();
    session.expires_at = Some(4_102_444_800_000);
    stage.client.sign_in(session.clone());
    let secret = fs::read(stage.folder.join("streaming-sessions.bin")).expect("file");
    let plain: Vec<u8> = secret.iter().map(|b| b ^ 0x5A).collect();
    let saved: Value = serde_json::from_slice(&plain).expect("json");
    assert_eq!(
        saved,
        json!({ "Spotify": {
            "Provider": 1, "AccessToken": "bearer", "SecondaryToken": "client",
            "Storefront": null, "ExpiresAt": "2100-01-01T00:00:00.000+00:00" } })
    );
    // Another process sees it, and one that signs out is seen here.
    let other = Client::new(
        stage.folder.clone(),
        stage.folder.join("cache"),
        Box::new(FakeShell(Arc::clone(&stage.world))),
    );
    assert_eq!(other.session(Provider::Spotify), Some(session));
    std::thread::sleep(std::time::Duration::from_millis(20));
    other.sign_out(Provider::Spotify);
    assert_eq!(stage.client.signed_in_provider(), None);
}

#[test]
fn a_plain_store_of_an_early_version_is_encrypted_and_deleted() {
    let stage = Stage::new();
    write_store(&stage.folder, "streaming-sessions.json", RELEASED, false);
    assert!(stage.client.session(Provider::AppleMusic).is_some());
    assert!(!stage.folder.join("streaming-sessions.json").exists());
    assert!(stage.folder.join("streaming-sessions.bin").exists());
    assert!(stage.client.session(Provider::AppleMusic).is_some());
}

#[test]
fn a_damaged_store_means_signing_in_again() {
    let stage = Stage::new();
    write_store(&stage.folder, "streaming-sessions.bin", "nonsense", false);
    assert_eq!(stage.client.signed_in_provider(), None);
    assert!(stage.log().contains("Could not read streaming sessions"));
    stage.client.sign_in(apple_session());
    assert!(stage.client.session(Provider::AppleMusic).is_some());
}

#[test]
fn a_renewed_token_tells_nobody_and_is_ignored_after_signing_out() {
    let stage = Stage::apple();
    lock(&stage.world.changes).clear();
    let mut renewed = apple_session();
    renewed.access_token = "newer".into();
    stage.client.renew(renewed.clone());
    assert_eq!(
        stage.client.session(Provider::AppleMusic),
        Some(renewed.clone())
    );
    assert!(lock(&stage.world.changes).is_empty());
    stage.client.sign_out(Provider::AppleMusic);
    stage.client.renew(renewed);
    assert_eq!(stage.client.signed_in_provider(), None);
    assert_eq!(*lock(&stage.world.changes), [Provider::AppleMusic]);
    // Signing out twice is one change.
    stage.client.sign_out(Provider::AppleMusic);
    assert_eq!(lock(&stage.world.changes).len(), 1);
}

#[test]
fn tokens_are_not_in_debug_text() {
    let text = format!("{:?}", apple_session());
    assert!(!text.contains("dev") && !text.contains("user"), "{text}");
}

#[test]
fn an_apple_album_is_read_page_by_page_with_the_sign_in() {
    let stage = Stage::apple();
    stage
        .reply(
            "/albums/7/tracks?limit=100",
            200,
            songs(0..100, Some("/v1/catalog/gb/albums/7/tracks?offset=100")),
        )
        .reply("offset=100", 200, songs(100..130, None));
    let link = "https://music.apple.com/gb/album/record/7";
    let found = run!(stage, |client| client.resolve_apple(link));
    assert_eq!(found.problem, None);
    assert_eq!(found.tracks.len(), 130);
    assert_eq!(found.tracks[129].apple_music_id.as_deref(), Some("129"));

    let asked = lock(&stage.world.asked);
    assert_eq!(
        asked[0].url,
        "https://amp-api.music.apple.com/v1/catalog/gb/albums/7/tracks?limit=100"
    );
    let header = |name: &str| {
        let found = asked[0].headers.iter().find(|(key, _)| key == name);
        found.map(|(_, value)| value.as_str())
    };
    assert_eq!(header("Authorization"), Some("Bearer dev"));
    assert_eq!(header("Music-User-Token"), Some("user"));
    assert_eq!(header("Origin"), Some("https://music.apple.com"));
}

#[test]
fn a_refused_sign_in_leaves_itunes_and_is_said_when_that_has_nothing() {
    let stage = Stage::apple();
    stage.reply("amp-api", 401, "").reply(
        "itunes.apple.com/lookup",
        200,
        json!({ "results": [
            { "wrapperType": "collection" },
            { "wrapperType": "track", "trackId": 5, "trackName": "Song", "artistName": "Band",
              "collectionName": "Record", "trackTimeMillis": 1500 } ] }),
    );
    let found = run!(stage, |client| client
        .resolve_apple("https://music.apple.com/us/album/record/7"));
    assert_eq!(found.tracks.len(), 1);
    assert_eq!(found.tracks[0].apple_music_id.as_deref(), Some("5"));
    assert_eq!(found.tracks[0].duration, 1500);

    let found = run!(stage, |client| client
        .resolve_apple("https://music.apple.com/us/playlist/mix/pl.1"));
    assert_eq!(found.problem, Some(Problem::SessionExpired));
}

#[test]
fn links_among_other_items_become_songs() {
    let stage = Stage::new();
    let playlist = "https://music.apple.com/library/playlist/p.abc";
    let paths = vec!["C:/own.mp3".to_owned(), playlist.into(), "C:/b.mp3".into()];
    let all = run!(stage, |client| client.expand(paths));
    assert_eq!(all.paths, ["C:/own.mp3", "C:/b.mp3"]);
    let left_out = all.left_out.expect("a reason");
    assert_eq!(left_out.link, playlist);
    assert_eq!(left_out.problem, Some(Problem::SignIn));
}

#[test]
fn signed_out_links_say_what_to_do() {
    let stage = Stage::new();
    let problem = |url: &'static str| {
        let found = run!(stage, |client| client.resolve_apple(url));
        found.problem
    };
    assert_eq!(
        problem("https://music.apple.com/us/playlist/mix/pl.1"),
        Some(Problem::SignIn)
    );
    assert_eq!(
        problem("https://music.apple.com/us/station/hits/ra.1"),
        Some(Problem::SignInForStation)
    );
    assert_eq!(
        problem("https://music.apple.com/us/music-video/clip/1"),
        Some(Problem::SignInForVideo)
    );
    assert_eq!(
        problem("https://music.apple.com/us/album/record/7"),
        Some(Problem::NoTracks)
    );
    assert_eq!(problem("https://example.com"), Some(Problem::NotSupported));
}

#[test]
fn spotify_playlists_are_read_page_by_page() {
    let stage = Stage::spotify();
    stage.reply_with(|request| {
        let body: Value = serde_json::from_slice(&request.body).ok()?;
        if body["operationName"] != "libraryV3" {
            return None;
        }
        let offset = body["variables"]["offset"].as_u64()?;
        let ids = if offset == 0 { 0..50 } else { 50..53 };
        let items: Vec<Value> = ids
            .map(|id| {
                json!({ "item": {
                    "__typename": "PlaylistResponseWrapper",
                    "_uri": format!("spotify:playlist:{id:022}"),
                    "data": { "name": format!("Mix {id}"), "ownerV2": { "data": { "name": "Me" } } },
                } })
            })
            .collect();
        Some((200, json!({ "data": { "me": { "libraryV3": { "items": items } } } }).to_string()))
    });
    let client = Arc::clone(&stage.client);
    let playlists = stage
        .run(async move { client.library_playlists().await })
        .expect("an answer");
    assert_eq!(playlists.len(), 53);
    assert_eq!(playlists[52].title, "Mix 52");
}

#[test]
fn apples_favourites_are_read_from_their_playlist() {
    let stage = Stage::apple();
    let playlists = json!({ "data": [
        { "id": "p.one", "attributes": { "name": "Mine" } },
        { "id": "p.two", "attributes": { "name": "Any name", "tags": ["favorited"] } },
    ] });
    let songs = json!({ "data": [{ "id": "i.1", "type": "library-songs", "attributes": {
        "name": "Loved", "artistName": "Sky", "albumName": "Blue", "durationInMillis": 1000,
        "playParams": { "id": "i.1", "kind": "song", "catalogId": "123" },
    } }] });
    stage.reply("tags", 200, playlists);
    stage.reply("p.two/tracks", 200, songs);
    let client = Arc::clone(&stage.client);
    let liked = stage.run(async move { client.liked_on_services().await });
    assert!(liked.unknown.is_empty());
    let liked = liked.songs;
    assert_eq!(liked.len(), 1);
    assert_eq!(
        (liked[0].path.as_str(), liked[0].title.as_str()),
        ("applemusic://song/123", "Loved")
    );

    // Without an answer nothing is known, which is not the same as no favourites.
    stage.reply("p.two/tracks", 500, "");
    let client = Arc::clone(&stage.client);
    let liked = stage.run(async move { client.liked_on_services().await });
    assert_eq!(liked.unknown, [Provider::AppleMusic]);
    let nobody = Stage::new();
    let client = Arc::clone(&nobody.client);
    assert_eq!(
        nobody.run(async move { client.liked_on_services().await }),
        LikedSongs::default()
    );
}

#[test]
fn a_dropped_question_abandons_its_request() {
    let stage = Stage::apple();
    let client = Arc::clone(&stage.client);
    let (task, answer) = stage.start(async move { client.library_playlists().await });
    assert_eq!(lock(&stage.world.waiting).len(), 1);
    task.cancel();
    assert_eq!(stage.world.abandoned.load(Ordering::SeqCst), 1);
    // The answer still comes; nobody wants it.
    stage.serve();
    assert!(lock(&answer).is_none());
}

#[test]
fn a_query_spotify_no_longer_knows_is_named_again_once_for_all() {
    let stage = Stage::spotify();
    let newer = "a".repeat(64);
    let script = format!(r#"x("getAlbum","query","{newer}");y("getTrack","query","{newer}")"#);
    let known = newer.clone();
    stage
        .reply_with(move |request| {
            request.url.contains("pathfinder").then(|| {
                let body = String::from_utf8_lossy(&request.body).into_owned();
                let answer = if body.contains(&known) {
                    json!({ "data": { "albumUnion": {} } })
                } else {
                    json!({ "errors": [{ "message": "PersistedQueryNotFound" }] })
                };
                (200, answer.to_string())
            })
        })
        .reply("web-player.abc.js", 200, script)
        .reply_with(|request| {
            (request.url == "https://open.spotify.com/").then(|| {
                let url = "https://open.spotifycdn.com/cdn/build/web-player/web-player.abc.js";
                (200, format!("<script src=\"{url}\">"))
            })
        });
    let client = Arc::clone(&stage.client);
    stage.run(async move {
        let session = spotify_session();
        let ask = |name| {
            let (client, session) = (Arc::clone(&client), session.clone());
            async move { client.spotify(&session, name, &json!({})).await }
        };
        let answers = crate::tasks::at_once(3, ["getAlbum", "getTrack", "home"].map(ask)).await;
        assert!(answers[0].as_ref().is_ok_and(Option::is_some));
        assert!(answers[1].as_ref().is_ok_and(Option::is_some));
        // The scripts say nothing about this one.
        assert_eq!(answers[2], Ok(None));
    });
    assert_eq!(stage.asked("web-player.abc.js"), 1);
    assert_eq!(stage.asked("pathfinder"), 5);
    assert!(stage.log().contains("no longer knows the home query"));
    let asked = lock(&stage.world.asked);
    let first: Value = serde_json::from_slice(&asked[0].body).expect("json");
    assert_eq!(first["operationName"], "getAlbum");
    assert_eq!(first["extensions"]["persistedQuery"]["version"], 1);
    let headers: HashSet<_> = asked[0].headers.iter().cloned().collect();
    assert!(headers.contains(&("client-token".into(), "client".into())));
}

#[test]
fn a_spotify_track_gets_apples_details_and_keeps_both_ids() {
    let stage = Stage::new();
    let id = "4uLU6hMCjMI75M1A2tKUQC";
    let page = json!({ "props": { "pageProps": { "state": { "data": { "entity": {
        "type": "track", "name": "Song", "title": "Song", "artists": [{ "name": "Band" }],
        "duration": 1000 } } } } } });
    stage
        .reply(
            "/embed/track/",
            200,
            format!(r#"<script id="__NEXT_DATA__" type="application/json">{page}</script>"#),
        )
        .reply(
            "itunes.apple.com/search",
            200,
            json!({ "results": [{ "wrapperType": "track", "trackId": 9, "trackName": "Song",
                "artistName": "Band", "collectionName": "Record", "trackTimeMillis": 2000,
                "artworkUrl100": "https://a/100x100bb.jpg" }] }),
        );
    let url = format!("https://open.spotify.com/track/{id}");
    let again = url.clone();
    let found = run!(stage, |client| client.resolve_spotify(&url));
    let track = &found.tracks[0];
    assert_eq!(track.spotify_id.as_deref(), Some(id));
    assert_eq!(track.apple_music_id.as_deref(), Some("9"));
    assert_eq!(track.album, "Record");
    assert_eq!(track.duration, 2000);
    assert_eq!(
        track.artwork_url.as_deref(),
        Some("https://a/600x600bb.jpg")
    );
    // The match is remembered.
    run!(stage, |client| client.resolve_spotify(&again));
    assert_eq!(stage.asked("itunes.apple.com/search"), 1);
}

#[test]
fn an_unreadable_spotify_track_still_has_its_title() {
    let stage = Stage::new();
    stage.reply("/embed/", 403, "").reply(
        "/oembed?url=https%3A%2F%2Fopen",
        200,
        json!({ "title": " Song ", "thumbnail_url": "https://a/b.jpg" }),
    );
    let found = run!(stage, |client| client
        .resolve_spotify("https://open.spotify.com/track/4uLU6hMCjMI75M1A2tKUQC"));
    assert_eq!(found.tracks[0].title, "Song");
    let found = run!(stage, |client| client
        .resolve_spotify("https://open.spotify.com/album/4uLU6hMCjMI75M1A2tKUQC"));
    assert_eq!(found.problem, Some(Problem::NoTracks));
}

#[test]
fn an_embed_code_needs_a_public_page() {
    let stage = Stage::apple();
    stage
        .reply(
            "me/library/songs/i.1",
            200,
            json!({ "data": [{ "id": "i.1", "type": "library-songs",
                "attributes": { "name": "Song", "artistName": "Band" },
                "relationships": { "catalog": { "data": [{ "id": "77", "type": "songs" }] } } }] }),
        )
        .reply(
            "me/library/playlists/p.1",
            200,
            json!({ "data": [{ "id": "p.1" }] }),
        );
    let code = |item: &'static str| {
        run!(stage, |client| client.embed_code(item, false, None)).expect("answered")
    };
    let song = code("applemusic://song/i.1").expect("the song's page");
    assert!(song.contains("/song/77") && song.starts_with("<iframe"));
    assert!(code("applemusic://station/ra.5")
        .expect("a station")
        .contains("ra.5"));
    // This one was never shared.
    assert_eq!(code("https://music.apple.com/library/playlist/p.1"), None);
    assert_eq!(code("https://music.apple.com/gb/artist/band/5"), None);
    assert_eq!(code("C:\\song.mp3"), None);
}

fn album(id: &str, name: &str) -> Value {
    json!({ "id": id, "type": "albums", "attributes": { "name": name, "artistName": "Band" } })
}

#[test]
fn an_artist_starts_with_one_request_and_is_read_to_the_end() {
    let stage = Stage::apple();
    stage
        .reply(
            "search?types=artists",
            200,
            json!({ "results": { "artists": { "data": [
            { "id": "9", "type": "artists", "attributes": { "name": "Band" } } ] } } }),
        )
        .reply(
            "artists/9?views=",
            200,
            json!({ "data": [{ "id": "9", "type": "artists", "views": {
            "full-albums": { "next": "/v1/more?page=2", "data": [album("1", "One")] },
            "top-songs": { "next": "/v1/songs", "data": [] } } }] }),
        )
        .reply(
            "more?page=2",
            200,
            json!({ "data": [album("2", "Two")], "next": "/v1/more?page=3" }),
        );
    let start = run!(stage, |client| client.artist("Band", None)).expect("artist");
    assert_eq!(start.start.albums.len(), 1);
    assert!(start.has_more);
    let whole = run!(stage, |client| client.artist_whole(&start.key)).expect("whole");
    // The third page cannot be read, which ends the list.
    let names: Vec<_> = whole.albums.iter().map(|a| a.title.as_str()).collect();
    assert_eq!(names, ["One", "Two"]);
    assert_eq!(stage.asked("/v1/songs"), 0);
    // Going back to the artist asks nothing.
    let asked = lock(&stage.world.asked).len();
    run!(stage, |client| client.artist(" band ", None)).expect("artist");
    assert_eq!(lock(&stage.world.asked).len(), asked);
}

#[test]
fn a_spotify_artist_joins_every_section() {
    let stage = Stage::spotify();
    stage.reply(
        "queryArtistOverview",
        200,
        json!({ "data": { "artistUnion": {
        "profile": { "name": "Band" }, "discography": {} } } }),
    );
    let artist = ArtistRef {
        provider: Provider::Spotify,
        id: "4uLU6hMCjMI75M1A2tKUQC".into(),
        name: "Band".into(),
    };
    let start = run!(stage, |client| client.artist("Band", Some(artist))).expect("artist");
    assert!(start.has_more);
    let whole = run!(stage, |client| client.artist_whole(&start.key)).expect("whole");
    // No section answered, so the start stands.
    assert_eq!(whole, start.start);
    assert_eq!(stage.asked("pathfinder"), 5);
}

#[test]
fn a_search_goes_on_without_repeats() {
    let stage = Stage::apple();
    let page = |ids: &[&str]| {
        let data: Vec<Value> = ids.iter().map(|id| album(id, "Album")).collect();
        json!({ "results": { "albums": { "data": data } } })
    };
    stage
        .reply("offset=0", 200, page(&["1", "2"]))
        .reply("offset=25", 200, page(&["2", "3"]))
        .reply("offset=75", 200, page(&["3", "4"]));
    let first = run!(stage, |client| client.search("band")).expect("results");
    let known = first.albums.iter().map(|a| a.id.clone()).collect();
    let more = run!(stage, |client| client.search_further(
        "band",
        SearchCategory::Albums,
        known
    ))
    .expect("more");
    let ids: Vec<_> = more.iter().map(|a| a.id.as_str()).collect();
    assert_eq!(ids, ["3", "4"]);
    // The same search again, however it is written, is not a request.
    let asked = lock(&stage.world.asked).len();
    run!(stage, |client| client.search("BAND")).expect("results");
    assert_eq!(lock(&stage.world.asked).len(), asked);
}

#[test]
fn nothing_is_searched_while_signed_out() {
    let stage = Stage::new();
    assert_eq!(run!(stage, |client| client.search("band")), None);
    assert!(lock(&stage.world.asked).is_empty());
}

fn titles() -> HomeTitles {
    serde_json::from_value(json!({ "featured": "Featured", "liveRadio": "Live",
        "radioEpisodes": "Episodes", "yourStation": "Your station" }))
    .expect("titles")
}

#[test]
fn a_home_page_that_refuses_the_sign_in_signs_out() {
    let stage = Stage::apple();
    stage.reply("amp-api", 401, "").reply(
        "albums.json",
        200,
        json!({ "feed": { "results": (1..=8).map(|id| json!({ "id": id.to_string(),
            "name": format!("Album {id}"), "artistName": "Band" })).collect::<Vec<_>>() } }),
    );
    let feed = run!(stage, |client| async move {
        client
            .home(Provider::AppleMusic, Tab::ListenNow, "", "gb", &titles())
            .await
    })
    .expect("feed");
    assert_eq!(feed.notice, Some(Notice::SessionExpired));
    assert!(!feed.is_personalized);
    let shelves: Vec<_> = feed
        .sections
        .iter()
        .map(|s| (s.title.as_str(), s.items.len()))
        .collect();
    assert_eq!(shelves, [("Top Picks", 6), ("Top Albums", 8)]);
    assert_eq!(stage.client.signed_in_provider(), None);
}

#[test]
fn a_shelf_that_is_refused_only_leaves_a_gap() {
    let stage = Stage::apple();
    stage
        .reply(
            "me/recent/played?limit=10",
            200,
            json!({ "data": [{ "id": "p.1",
            "type": "library-playlists", "attributes": { "name": "Mine" } }] }),
        )
        .reply("me/history/heavy-rotation", 403, "");
    let feed = run!(stage, |client| async move {
        client
            .home(Provider::AppleMusic, Tab::ListenNow, "", "gb", &titles())
            .await
    })
    .expect("feed");
    assert_eq!(feed.sections.len(), 1);
    assert_eq!(feed.sections[0].items[0].kind, ItemKind::Playlist);
    assert_eq!(feed.notice, None);
    assert!(stage.client.has_signed_in(Provider::AppleMusic));
}

#[test]
fn a_page_of_both_services_says_which_part_is_missing() {
    let stage = Stage::apple();
    stage.client.sign_in(spotify_session());
    let mine = json!({ "data": [{ "id": "p.1", "type": "library-playlists",
        "attributes": { "name": "Mine" } }] });
    stage
        .reply("spotify.com", 401, "")
        .reply("me/recent/played?limit=10", 200, mine);
    let feed = run!(stage, |client| async move {
        client
            .home(Provider::AppleMusic, Tab::Together, "", "gb", &titles())
            .await
    })
    .expect("feed");
    assert_eq!(feed.provider, Provider::Spotify);
    assert_eq!(feed.notice, Some(Notice::PartMissing));
    assert_eq!(feed.sections.len(), 1);
    let subtitle = feed.sections[0].subtitle.as_deref();
    assert!(subtitle.is_some_and(|text| text.contains("Apple Music")));
}

#[test]
fn public_pages_are_read_as_pages_and_fall_back_to_the_us() {
    let stage = Stage::new();
    let feed = run!(stage, |client| async move {
        client
            .home(Provider::AppleMusic, Tab::New, "", "gb", &titles())
            .await
    })
    .expect("feed");
    assert_eq!(feed.notice, Some(Notice::Unavailable));
    let asked = lock(&stage.world.asked);
    assert_eq!(asked[0].url, "https://music.apple.com/gb/new");
    assert_eq!(asked[1].url, "https://music.apple.com/us/new");
    assert!(asked.iter().all(|request| request.is_extra));
}

#[test]
fn a_library_is_read_whole_or_not_at_all() {
    let stage = Stage::apple();
    let page = |ids: std::ops::Range<usize>, next: Option<&str>| {
        let mut page = songs(ids, next);
        page["meta"] = json!({ "total": 150 });
        page
    };
    stage
        .reply("offset=0", 200, page(0..100, Some("/v1/next")))
        .reply("offset=100", 200, page(99..150, None));
    let told = Arc::new(Mutex::new(Vec::new()));
    let tell = Arc::clone(&told);
    let songs = run!(stage, |client| async move {
        client
            .library(Provider::AppleMusic, move |count, total| {
                lock(&tell).push((count, total));
            })
            .await
    });
    assert_eq!(songs.expect("answer").expect("songs").len(), 150);
    assert_eq!(*lock(&told), [(100, 150), (151, 150)]);

    stage.reply("offset=100", 500, "");
    let songs = run!(stage, |client| async move {
        client.library(Provider::AppleMusic, |_, _| {}).await
    });
    assert_eq!(songs, Ok(None));
}

#[test]
fn a_library_song_finds_its_catalog_song_by_what_is_known_of_it() {
    let stage = Stage::apple();
    stage.reply("me/library/songs/i.1", 404, "").reply(
        "search?types=songs",
        200,
        json!({ "results": { "songs": songs(7..8, None) } }),
    );
    let known = KnownSong {
        title: "Song 7".into(),
        artist: "Band".into(),
        album: "Record".into(),
    };
    let id = run!(stage, |client| client.catalog_song_id("i.1", Some(known)));
    assert_eq!(id, Ok(Some("7".into())));
    // It is kept, even for a caller that knows nothing of the song.
    let id = run!(stage, |client| client.catalog_song_id("i.1", None));
    assert_eq!(id, Ok(Some("7".into())));
    assert_eq!(stage.asked("search?types=songs"), 1);
}

#[test]
fn a_service_that_is_busy_is_asked_again() {
    let song = |id: &str| json!({ "data": [{ "id": id, "type": "library-songs", "attributes": { "name": "Song", "playParams": { "id": id, "catalogId": "7" } } }] });
    let stage = Stage::apple();
    let turned_away = AtomicUsize::new(0);
    stage
        .reply("me/library/songs/i.1", 200, song("i.1"))
        .reply_with(move |request| {
            let is_early = turned_away.load(Ordering::SeqCst) < 2;
            (is_early && request.url.contains("i.1")).then(|| {
                turned_away.fetch_add(1, Ordering::SeqCst);
                (429, String::new())
            })
        });
    let id = run!(stage, |client| client.catalog_song_id("i.1", None));
    assert_eq!(id, Ok(Some("7".into())));
    assert_eq!(stage.asked("me/library/songs/i.1"), 3);

    // It is left alone in the end, and nothing is made of its silence.
    stage.reply("me/library/songs/i.2", 429, "");
    let id = run!(stage, |client| client.catalog_song_id("i.2", None));
    assert_eq!(id, Ok(None));
    assert_eq!(stage.asked("me/library/songs/i.2"), 4);
}

#[test]
fn an_albums_videos_play_without_another_request() {
    let stage = Stage::apple();
    stage.reply(
        "albums/7?include=artists&views=related-videos",
        200,
        json!({ "data": [{
        "id": "7", "type": "albums",
        "relationships": { "artists": { "data": [{ "id": "9" }] } },
        "views": { "related-videos": { "data": [{ "id": "55", "type": "music-videos",
            "attributes": { "name": "Clip", "artistName": "Band" } }] } } }] }),
    );
    let paths = vec!["https://music.apple.com/gb/album/record/7".to_owned()];
    let videos = run!(stage, |client| client
        .album_videos("Record", "Band", &paths, None));
    assert_eq!(videos.len(), 1);
    let asked = lock(&stage.world.asked).len();
    let found = run!(stage, |client| client
        .resolve_apple("https://music.apple.com/gb/music-video/clip/55"));
    assert!(found.tracks[0].is_video);
    assert_eq!(found.tracks[0].apple_music_id, None);
    assert_eq!(lock(&stage.world.asked).len(), asked);

    // A Spotify album has none of Apple's.
    let paths = vec!["https://open.spotify.com/album/4uLU6hMCjMI75M1A2tKUQC".to_owned()];
    let videos = run!(stage, |client| client
        .album_videos("Record", "Band", &paths, None));
    assert!(videos.is_empty());
}

#[test]
fn similar_artists_songs_follow_a_song() {
    let stage = Stage::apple();
    stage
        .reply(
            "songs/1?include=artists",
            200,
            json!({ "data": [{ "id": "1", "relationships": {
            "artists": { "data": [{ "id": "9" }] } } }] }),
        )
        .reply(
            "similar-artists",
            200,
            json!({ "data": [{ "id": "20" }, { "id": "30" }] }),
        )
        .reply("artists/9/view/top-songs", 200, songs(1..2, None))
        .reply("artists/20/view/top-songs", 200, songs(200..205, None))
        .reply("artists/30/view/top-songs", 200, songs(300..305, None));
    let seed = Seed {
        path: "applemusic://song/1".into(),
        title: "Song 1".into(),
        artist: "Band".into(),
    };
    let exclude: HashSet<String> = ["song200|band".to_owned()].into();
    let songs = run!(stage, |client| async move {
        let taste = r#"{ "never": ["song201|band"], "favourites": ["song304|band"] }"#;
        let taste = serde_json::from_str(taste).expect("taste");
        client.recommend(&seed, &exclude, &taste, 4).await
    });
    assert_eq!(songs.len(), 4);
    let ids: Vec<u32> = songs
        .iter()
        .map(|s| {
            s.apple_music_id
                .as_deref()
                .unwrap_or("0")
                .parse()
                .expect("id")
        })
        .collect();
    assert!(ids.iter().all(|id| *id > 201), "{ids:?}");
    assert!(ids.iter().any(|id| *id < 300) && ids.iter().any(|id| *id >= 300));
}

#[test]
fn a_plan_is_asked_of_the_public_api_only_when_needed() {
    let stage = Stage::new();
    stage.reply("product_state", 200, "{}").reply(
        "api.spotify.com/v1/me",
        200,
        json!({ "product": "premium" }),
    );
    let plan = run!(stage, |client| async move {
        client.spotify_plan(&spotify_session()).await
    });
    assert_eq!(plan, Plan::Premium);
    stage.reply("product_state", 200, json!({ "product": "free" }));
    let plan = run!(stage, |client| async move {
        client.spotify_plan(&spotify_session()).await
    });
    assert_eq!(plan, Plan::Free);
    assert_eq!(stage.asked("v1/me"), 1);
}

#[test]
fn files_come_whole_or_not_at_all() {
    let stage = Stage::new();
    let playlist = "https://a.example/art/loop.m3u8";
    let list = "#EXTM3U\n#EXT-X-MAP:URI=\"a.mp4\"\na.mp4\n";
    stage
        .reply("front-500", 200, "cover")
        .reply("loop.m3u8", 200, list)
        .reply("art/a.mp4", 200, "video");
    let cover = run!(stage, |client| client.disc_cover("a/b"));
    assert_eq!(cover.as_deref(), Some(&b"cover"[..]));
    assert_eq!(stage.asked("release/a%2Fb/front-500"), 1);
    let url = || "https://a.example/art/a.mp4".to_owned();
    let file = run!(stage, |client| client.download(url(), 5));
    assert_eq!(file.as_deref(), Some(&b"video"[..]));
    assert_eq!(run!(stage, |client| client.download(url(), 4)), None);

    let video = run!(stage, |client| client.artwork_file(playlist));
    assert_eq!(video.as_deref(), Ok(&b"video"[..]));
    let file = run!(stage, |client| client
        .artwork_file("https://a.example/art/a.mp4?t=1"));
    assert_eq!(file.as_deref(), Ok(&b"video"[..]));
    stage.reply("loop.m3u8", 200, "#EXTM3U\na.ts\nb.ts\n");
    let several = run!(stage, |client| client.artwork_file(playlist));
    assert!(several.is_err());
    stage.reply("loop.m3u8", 404, "");
    let missing = run!(stage, |client| client.artwork_file(playlist));
    assert!(missing.is_err());
}

#[test]
fn addresses_in_the_log_have_no_query() {
    let stage = Stage::apple();
    stage.reply("search?types", 500, "");
    run!(stage, |client| client.search("something private"));
    assert!(stage.log().contains("HTTP 500"));
    assert!(!stage.log().contains("private"));
}

fn moving_page(colour: &str) -> String {
    let artwork = json!({ "bgColor": colour });
    json!({ "artwork": artwork }).to_string()
}

#[test]
fn a_page_without_motion_or_colour_has_no_hero() {
    let stage = Stage::new();
    stage.reply("/album/x/1", 200, moving_page("none"));
    let url = Some("https://music.apple.com/gb/album/x/1".to_owned());
    let hero = run!(stage, |client| client.album_hero(
        "",
        "",
        url,
        None,
        Some(640)
    ));
    assert_eq!(hero, None);
    let songs = [
        ("A", "x", false),
        ("A", "x", false),
        ("", "x", false),
        ("V", "x", true),
    ];
    let songs = songs.map(|(album, artist, is_video)| OnAlbum {
        album: album.into(),
        artist: artist.into(),
        is_video,
    });
    let found = run!(stage, |client| async move {
        client.first_moving_album(&songs, None, 640).await
    });
    assert_eq!(found, None);
    // The album is looked up once, however many of its songs there are.
    assert_eq!(stage.asked("itunes.apple.com"), 1);
}

#[test]
fn a_still_is_asked_for_again_while_it_is_being_made() {
    static ASKED: AtomicUsize = AtomicUsize::new(0);
    let stage = Stage::new();
    let video = stage.folder.join("a.mkv");
    fs::create_dir_all(&stage.folder).expect("folder");
    fs::write(&video, b"1").expect("write");
    let reader = StillReader(|_| match ASKED.fetch_add(1, Ordering::SeqCst) {
        0 | 1 => Err(NoStill::NotYet),
        _ => Ok(b"still".to_vec()),
    });
    let path = video.to_string_lossy().into_owned();
    let folder = stage.folder.join("stills");
    for _ in 0..2 {
        let (path, folder) = (path.clone(), folder.clone());
        let still = run!(stage, |client| async move {
            client.video_still(&path, folder, reader).await
        });
        assert_eq!(fs::read(still.expect("a still")).expect("read"), b"still");
    }
    assert_eq!(ASKED.load(Ordering::SeqCst), 3);

    // One that has none is not asked about again, until that is forgotten.
    static NEVER: AtomicUsize = AtomicUsize::new(0);
    let none = StillReader(|_| {
        NEVER.fetch_add(1, Ordering::SeqCst);
        Err(NoStill::Never)
    });
    let other = stage.folder.join("b.mkv");
    fs::write(&other, b"1").expect("write");
    let look = || {
        let path = other.to_string_lossy().into_owned();
        let folder = folder.clone();
        run!(stage, |client| async move {
            client.video_still(&path, folder, none).await
        })
    };
    assert_eq!((look(), look()), (None, None));
    assert_eq!(NEVER.load(Ordering::SeqCst), 1);
    stage.client.forget_stills();
    assert_eq!(look(), None);
    assert_eq!(NEVER.load(Ordering::SeqCst), 2);
}

fn entry(paths: &[&str]) -> Entry {
    Entry {
        paths: paths.iter().map(|path| (*path).to_owned()).collect(),
        title: "Card".into(),
        artist: "Band".into(),
        artwork_url: Some("https://a.example/1.jpg".into()),
        ..Entry::default()
    }
}

#[test]
fn a_menu_knows_the_songs_it_need_not_ask_about() {
    let stage = Stage::new();
    let known = |paths: &[&str]| stage.client.known_songs(&None, &entry(paths));
    let one = known(&["https://music.apple.com/gb/song/x/5"]).expect("known");
    assert_eq!(
        (&*one[0].path, &*one[0].title),
        ("applemusic://song/5", "Card")
    );
    let two = known(&["C:/a.mp3", "C:/b.mp3"]).expect("known");
    assert_eq!((two.len(), &*two[1].title), (2, "b.mp3"));
    assert_eq!(known(&["https://music.apple.com/gb/album/x/7"]), None);

    // What was noted of a song goes first; the card fills in the cover.
    let noted = TrackDetails {
        title: "Noted".into(),
        ..TrackDetails::default()
    };
    stage.client.set_track_details("applemusic://song/5", noted);
    let one = known(&["https://music.apple.com/gb/song/x/5"]).expect("known");
    assert_eq!(one[0].title, "Noted");
    assert_eq!(
        one[0].artwork_url.as_deref(),
        Some("https://a.example/1.jpg")
    );
}

#[test]
fn an_albums_songs_are_asked_for_once() {
    let stage = Stage::apple();
    stage.reply("/albums/7/tracks", 200, songs(1..4, None));
    let album = entry(&["https://music.apple.com/gb/album/x/7"]);
    let wanted = album.clone();
    let found = run!(stage, |client| client.songs_behind(None, wanted, false));
    assert_eq!(found.problem, None);
    let paths: Vec<_> = found.songs.iter().map(|song| &*song.path).collect();
    let expected = [
        "applemusic://song/1",
        "applemusic://song/2",
        "applemusic://song/3",
    ];
    assert_eq!(paths, expected);
    assert_eq!(stage.client.known_songs(&None, &album), Some(found.songs));
}

#[test]
fn a_menu_says_why_there_are_no_songs() {
    let stage = Stage::new();
    let link = "https://music.apple.com/gb/playlist/x/pl.u-1";
    let found = run!(stage, |client| client.songs_behind(
        None,
        entry(&[link]),
        true
    ));
    assert!(found.songs.is_empty());
    assert!(
        matches!(&found.problem, Some(NoSongs::Service { link: from, .. }) if from == link),
        "{found:?}"
    );
    let video = Entry {
        is_video: true,
        ..entry(&["https://music.apple.com/gb/music-video/x/9"])
    };
    let found = run!(stage, |client| client.songs_behind(None, video, true));
    assert_eq!(found.problem, Some(NoSongs::VideoNotFound));
}

#[test]
fn a_pictures_colour_is_found_by_its_address() {
    let stage = Stage::new();
    let grey = u32::from(crate::colour::Colour(crate::imaging::Rgb {
        r: 32,
        g: 32,
        b: 32,
    }));
    let gone = "https://a.example/gone.jpg";
    let page = run!(stage, |client| client
        .picture_colour(gone, crate::pictures::ColourFor::Page));
    assert_eq!(page.map(u32::from), Some(grey));
    let accent = run!(stage, |client| client
        .picture_colour("C:/none.jpg", crate::pictures::ColourFor::Accent));
    assert_eq!(accent, None);
}
