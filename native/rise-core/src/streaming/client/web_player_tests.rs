//! The services' own players, with a page played by the test.

use std::sync::{Arc, Mutex};

use serde_json::{json, Value};

use super::tests::{apple_session, spotify_session, Stage};
use super::*;
use crate::tasks::lock;

const APPLE: Provider = Provider::AppleMusic;
const SPOTIFY: Provider = Provider::Spotify;
const SONG: &str = "applemusic://song/1440";
const TRACK: &str = "spotify:track:0123456789012345678901";
const IDLE_MS: u64 = 40_000;
const LOOK_AGAIN_MS: u64 = 10_000;
const PAUSED_MS: u64 = 300_000;
const WARM_UP_AFTER_MS: u64 = 700;
const OTHER_AFTER_MS: u64 = 5_000;

const SPOTIFY_LIGHT: &str = "start https://open.spotify.com/robots.txt";
/// The same, for a view that is opened with a song waiting for it.
const SPOTIFY_FOR_TRACK: &str = "start https://open.spotify.com/robots.txt#0123456789012345678901";

type Answer = Arc<Mutex<Option<PlayerOpened>>>;

impl Stage {
    fn with_players(self) -> Self {
        self.client.attach_player(APPLE, true);
        self.client.attach_player(SPOTIFY, true);
        self
    }

    fn say(&self, provider: Provider, message: &Value) {
        let page = match provider {
            APPLE => "https://music.apple.com/robots.txt",
            SPOTIFY => "https://open.spotify.com/",
        };
        self.client.player_message(provider, page, message);
    }

    fn open(&self, path: &'static str) -> Answer {
        let client = Arc::clone(&self.client);
        self.start(async move { client.open_in_player(path).await })
            .1
    }

    /// What the shell was told since last asked, in short, and answers what wants an answer.
    fn orders(&self) -> Vec<String> {
        let orders = std::mem::take(&mut *lock(&self.world.orders));
        let said = orders.iter().map(|(_, _, order)| match order {
            Order::Start { url, .. } => format!("start {url}"),
            Order::Go { url } => format!("go {url}"),
            Order::Run { script, .. } => script
                .rsplit("__riseAppleMusic.")
                .next()
                .and_then(|call| call.rsplit("__riseSpotify.").next())
                .map(|call| call.trim_end_matches(';').to_owned())
                .unwrap_or_default(),
            Order::Close => "close".into(),
        });
        let said = said.collect();
        for (id, ..) in orders {
            self.finish(id, 200, "");
        }
        said
    }

    fn finish(&self, id: u64, status: u16, body: &str) {
        let body = body.as_bytes().to_vec();
        let response = Response {
            status,
            body,
            ..Response::default()
        };
        self.client.answer(id, response);
    }

    /// Lets the waits of this length be over.
    fn pass(&self, ms: u64) -> usize {
        let mut waits = lock(&self.world.waits);
        let (over, left) = waits.drain(..).partition::<Vec<_>, _>(|w| w.1 == ms);
        *waits = left;
        drop(waits);
        for (id, _) in &over {
            self.finish(*id, 0, "");
        }
        over.len()
    }

    fn events(&self) -> Vec<PlayerEvent> {
        let events = std::mem::take(&mut *lock(&self.world.events));
        events.into_iter().map(|(_, event)| event).collect()
    }

    /// An Apple song, playing.
    fn playing() -> Self {
        let stage = Self::apple().with_players();
        let opened = stage.open(SONG);
        stage.orders();
        stage.say(APPLE, &json!({ "type": "ready", "authorized": true }));
        stage.orders();
        stage.say(APPLE, &loaded("1"));
        assert_eq!(answer(&opened).problem, None);
        stage
    }

    /// A Spotify song, playing at one minute.
    fn spotify_playing() -> Self {
        let stage = Self::spotify().with_players();
        let opened = stage.open(TRACK);
        stage.orders();
        stage.say(SPOTIFY, &json!({ "type": "ready" }));
        stage.orders();
        stage.say(SPOTIFY, &loaded("1"));
        assert_eq!(answer(&opened).problem, None);
        let report = json!({ "type": "state", "playing": true, "positionMs": 60_000,
            "durationMs": 200_000 });
        stage.say(SPOTIFY, &report);
        stage
    }
}

/// What starts a song in Spotify's page.
fn spotify_load(number: u64, start_at: &str) -> [String; 4] {
    [
        "setVolume(1)".into(),
        "setCrossfade(0)".into(),
        "setSmartVolume(false)".into(),
        format!(r#"load("{number}", "0123456789012345678901"{start_at})"#),
    ]
}

fn answer(answer: &Answer) -> PlayerOpened {
    lock(answer).take().expect("an answer")
}

fn loaded(request: &str) -> Value {
    json!({ "type": "loaded", "requestId": request, "title": "Song", "artist": "Band",
        "album": "Record", "artworkUrl": "https://a/1.jpg",
        "catalogDurationMs": 200_000, "durationMs": 200_000 })
}

#[test]
fn a_song_waits_for_the_view_the_page_and_the_load() {
    let stage = Stage::apple().with_players();
    let settings = PlayerSettings {
        volume: Some(50),
        crossfade_seconds: Some(4),
        smart_volume: Some(true),
        ..PlayerSettings::default()
    };
    stage.client.set_up_player(APPLE, &settings);
    assert!(stage.orders().is_empty(), "there is no page yet");

    let opened = stage.open(SONG);
    let script = match &lock(&stage.world.orders)[0].2 {
        Order::Start { script, .. } => script.clone(),
        other => panic!("{other:?}"),
    };
    assert!(script.contains("adoptedStyleSheets") && script.contains("__riseAppleMusic"));
    let light = "https://music.apple.com/robots.txt";
    assert_eq!(stage.orders(), [format!("start {light}")]);
    stage
        .client
        .player_page_loaded(APPLE, "https://music.apple.com/other");
    stage.client.player_page_loaded(APPLE, light);
    assert_eq!(
        stage.orders(),
        [r#"configure("dev", "user", "gb", "1440")"#]
    );

    // Another site's page is not listened to.
    let ready = json!({ "type": "ready", "authorized": true });
    let elsewhere = "https://music.apple.com.evil.example/";
    stage.client.player_message(APPLE, elsewhere, &ready);
    assert!(stage.orders().is_empty());
    stage.say(APPLE, &ready);
    assert_eq!(
        stage.orders(),
        [
            "setVolume(0.125)",
            "setCrossfade(4)",
            "setSmartVolume(true)",
            r#"load("1", 'song', "1440")"#
        ]
    );
    stage.say(APPLE, &loaded("0"));
    assert!(lock(&opened).is_none(), "that was another load");
    stage.say(APPLE, &loaded("1"));
    let opened = answer(&opened);
    assert_eq!((opened.title.as_str(), opened.problem), ("Song", None));
    let state = stage.client.player_state(APPLE);
    assert!(state.is_playing && state.has_media && !state.is_station);
    assert_eq!(state.duration, 200_000);
}

#[test]
fn reports_right_behind_the_load_count() {
    let stage = Stage::apple().with_players();
    let opened = stage.open(SONG);
    stage.orders();
    stage.say(APPLE, &json!({ "type": "ready", "authorized": true }));
    // The shell has not said yet that the script was run.
    stage.say(APPLE, &loaded("1"));
    let report =
        json!({ "type": "state", "playing": true, "positionMs": 5_000, "durationMs": 200_000 });
    stage.say(APPLE, &report);
    assert!(stage.client.player_state(APPLE).position >= 5_000);
    assert!(lock(&opened).is_none());
    stage.orders();
    assert_eq!(answer(&opened).problem, None);
}

#[test]
fn a_page_that_is_not_signed_in_is_loaded_again_once() {
    let stage = Stage::apple().with_players();
    let opened = stage.open(SONG);
    stage.orders();
    let refused = json!({ "type": "ready", "authorized": false });
    stage.say(APPLE, &refused);
    // The light page has failed with this sign-in, so Apple's web app takes over.
    assert_eq!(stage.orders(), ["go https://music.apple.com/gb/search"]);
    // It renews the sign-in, which the light page can then be used with.
    let renewed = json!({ "type": "session", "developerToken": "new", "userToken": "u2" });
    stage.say(APPLE, &renewed);
    let saved = stage.client.session(APPLE).expect("a session");
    assert_eq!(saved.access_token, "new");
    assert_eq!(saved.storefront.as_deref(), Some("gb"));
    stage.say(APPLE, &refused);
    assert_eq!(answer(&opened).problem, Some(PlayerProblem::SignIn));
}

#[test]
fn the_light_page_corrects_the_country_and_can_still_be_given_up() {
    let stage = Stage::apple().with_players();
    let _opened = stage.open(SONG);
    let told = json!({ "type": "session", "developerToken": "dev", "userToken": "user", "storefront": "fr" });
    stage.say(APPLE, &told);
    let saved = stage.client.session(APPLE).expect("a session");
    assert_eq!(saved.storefront.as_deref(), Some("fr"));
    stage.orders();
    stage.say(APPLE, &json!({ "type": "ready", "authorized": false }));
    assert_eq!(stage.orders(), ["go https://music.apple.com/fr/search"]);
}

#[test]
fn what_takes_too_long_or_fails_says_so() {
    let stage = Stage::apple().with_players();
    let opened = stage.open(SONG);
    let id = lock(&stage.world.orders).remove(0).0;
    stage.finish(id, 0, "No runtime.");
    let failed = answer(&opened);
    assert_eq!(failed.problem, Some(PlayerProblem::NoView));
    assert_eq!(failed.detail, "No runtime.");

    // It is tried afresh.
    let opened = stage.open(SONG);
    assert_eq!(stage.orders().len(), 1);
    assert_eq!(stage.pass(45_000), 1);
    assert_eq!(answer(&opened).problem, Some(PlayerProblem::NotStarted));

    stage.say(APPLE, &json!({ "type": "ready", "authorized": true }));
    let opened = stage.open(SONG);
    assert_eq!(stage.orders().len(), 4);
    stage.pass(30_000);
    assert_eq!(answer(&opened).problem, Some(PlayerProblem::TooSlow));

    let opened = stage.open(SONG);
    stage.orders();
    stage.say(APPLE, &json!({ "type": "error", "message": "in between" }));
    let failure = json!({ "type": "loadFailed", "requestId": "2", "message": "no" });
    stage.say(APPLE, &failure);
    let failed = answer(&opened);
    assert_eq!(failed.problem, Some(PlayerProblem::SongFailed));
    assert_eq!(failed.detail, "no");
    assert!(stage.events().is_empty(), "the load reports it");

    let opened = stage.open("C:/song.mp3");
    assert_eq!(answer(&opened).problem, Some(PlayerProblem::NotSupported));
}

#[test]
fn the_transport_reaches_the_page() {
    let stage = Stage::playing();
    stage.client.toggle_player(APPLE);
    stage.client.toggle_player(APPLE);
    stage.client.seek_player(APPLE, 61_005);
    stage.client.skip_in_player(APPLE);
    stage.client.set_up_player(
        APPLE,
        &PlayerSettings {
            is_muted: Some(true),
            smart_volume: Some(false),
            ..PlayerSettings::default()
        },
    );
    assert_eq!(
        stage.orders(),
        ["pause()", "play()", "seek(61.005)", "setVolume(0)"]
    );
    stage.say(APPLE, &json!({ "type": "ended" }));
    stage.say(APPLE, &json!({ "type": "ended" }));
    stage.say(APPLE, &json!({ "type": "error", "message": "gone" }));
    let gone = PlayerEvent::Failed {
        detail: "gone".into(),
    };
    assert_eq!(stage.events(), [PlayerEvent::Completed, gone]);
}

#[test]
fn a_preview_is_stopped() {
    let stage = Stage::playing();
    let clip = json!({ "type": "state", "playing": true, "positionMs": 0, "durationMs": 30_000 });
    stage.say(APPLE, &clip);
    assert_eq!(stage.orders(), ["stop()"]);
    assert_eq!(stage.events(), [PlayerEvent::PreviewOnly]);
    assert!(!stage.client.player_state(APPLE).has_media);
}

#[test]
fn a_station_reports_each_song() {
    let stage = Stage::playing();
    assert_eq!(stage.client.player_station_song(APPLE), None);
    let path = "applemusic://station/ra.1";
    let opened = stage.open(path);
    let orders = stage.orders();
    assert_eq!(
        orders.last().expect("an order"),
        r#"load("2", 'station', "ra.1")"#
    );
    let mut next = loaded("2");
    next["type"] = "nowPlaying".into();
    stage.say(APPLE, &next);
    stage.say(APPLE, &loaded("2"));
    assert_eq!(answer(&opened).problem, None);
    assert!(stage.events().is_empty(), "the first song came with it");
    let song = stage.client.player_station_song(APPLE).expect("a song");
    assert_eq!((song.path.as_str(), song.title.as_str()), (path, "Song"));

    next["title"] = "Next".into();
    stage.say(APPLE, &next);
    let song = stage.client.player_station_song(APPLE).expect("a song");
    assert_eq!(song.title, "Next");
    assert_eq!(stage.events(), [PlayerEvent::NowPlaying { song }]);
    stage.client.skip_in_player(APPLE);
    assert_eq!(stage.orders(), ["skip()"]);

    let opened = stage.open(path);
    stage.orders();
    let failure = json!({ "type": "loadFailed", "requestId": "3", "message": "off air" });
    stage.say(APPLE, &failure);
    assert_eq!(answer(&opened).problem, Some(PlayerProblem::StationFailed));
}

#[test]
fn a_library_song_plays_from_the_catalogue() {
    let stage = Stage::apple().with_players();
    stage.reply(
        "me/library/songs/i.abc",
        200,
        json!({ "data": [{ "id": "i.abc", "type": "library-songs",
            "attributes": { "name": "Song", "playParams": { "catalogId": "77" } } }] }),
    );
    let _opened = stage.open("applemusic://song/i.abc");
    stage.orders();
    stage.say(APPLE, &json!({ "type": "ready", "authorized": true }));
    assert!(stage.orders().is_empty(), "the lookup is not over");
    stage.serve_requests();
    let orders = stage.orders();
    assert_eq!(
        orders.last().expect("an order"),
        r#"load("1", 'song', "77")"#
    );

    stage.client.prepare_in_player("applemusic://song/i.abc");
    stage.client.prepare_in_player("applemusic://station/ra.1");
    assert_eq!(stage.orders(), [r#"prepare("77")"#]);
}

#[test]
fn only_the_player_in_use_stays_open() {
    let stage = Stage::spotify_playing();
    stage.client.sign_in(apple_session());
    stage.pass(WARM_UP_AFTER_MS);
    stage.orders();
    stage.say(APPLE, &json!({ "type": "ready", "authorized": true }));
    stage.orders();

    // The next song is one of Apple's, but that is a while away.
    stage.client.prepare_in_player(SONG);
    assert!(stage.orders().is_empty());
    assert_eq!(stage.pass(OTHER_AFTER_MS), 1);
    assert_eq!(stage.orders(), ["close"]);

    // Now it is Spotify's again.
    stage.client.prepare_in_player(TRACK);
    let opened = stage.open(TRACK);
    stage.orders();
    stage.say(SPOTIFY, &loaded("2"));
    assert_eq!(answer(&opened).problem, None);
    stage.pass(OTHER_AFTER_MS);
    stage.pass(LOOK_AGAIN_MS);
    assert!(stage.orders().is_empty(), "another song comes next");

    // It is opened in time for a song of its own.
    let at = |position: i64| json!({ "type": "state", "playing": true, "positionMs": position, "durationMs": 200_000 });
    stage.say(SPOTIFY, &at(60_000));
    stage.client.prepare_in_player(SONG);
    assert_eq!(stage.pass(LOOK_AGAIN_MS), 1);
    assert!(stage.orders().is_empty(), "too soon");
    stage.say(SPOTIFY, &at(180_000));
    assert_eq!(stage.pass(LOOK_AGAIN_MS), 1);
    assert_eq!(stage.orders(), ["start https://music.apple.com/robots.txt"]);
    stage.say(APPLE, &json!({ "type": "ready", "authorized": true }));
    assert_eq!(stage.orders(), [r#"prepare("1440")"#]);
}

#[test]
fn a_song_that_stays_paused_gives_up_its_view() {
    let stage = Stage::playing();
    stage.client.toggle_player(APPLE);
    stage.client.toggle_player(APPLE);
    stage.orders();
    assert_eq!(stage.pass(PAUSED_MS), 1);
    assert!(stage.orders().is_empty(), "it plays again");

    stage.client.toggle_player(APPLE);
    stage.orders();
    let at = stage.client.player_state(APPLE).position;
    assert_eq!(stage.pass(PAUSED_MS), 1);
    assert_eq!(stage.orders(), ["close"]);
    let state = stage.client.player_state(APPLE);
    assert!(state.has_media && !state.is_playing);
    assert_eq!(state.position, at);
    // Playing it opens the page again.
    stage.client.toggle_player(APPLE);
    assert_eq!(stage.orders(), ["start https://music.apple.com/robots.txt"]);
}

#[test]
fn an_unused_view_is_closed() {
    let stage = Stage::playing();
    assert_eq!(stage.pass(IDLE_MS), 0, "a song is open");
    stage.client.stop_player(APPLE);
    assert_eq!(stage.orders(), ["stop()"]);

    // Used again before the wait was over.
    let _opened = stage.open(SONG);
    stage.orders();
    assert_eq!(stage.pass(IDLE_MS), 1);
    assert!(stage.orders().is_empty());

    stage.client.stop_player(APPLE);
    stage.orders();
    assert_eq!(stage.pass(IDLE_MS), 1);
    assert_eq!(stage.orders(), ["close"]);
    // The next song opens it again, and waits for the new page.
    let opened = stage.open(SONG);
    assert_eq!(stage.orders(), ["start https://music.apple.com/robots.txt"]);
    assert!(lock(&opened).is_none());
}

#[test]
fn a_sign_in_warms_the_player_up_and_reaches_an_open_page() {
    let stage = Stage::new();
    stage.client.sign_in(apple_session());
    assert!(
        lock(&stage.world.waits).is_empty(),
        "there is no place for it"
    );
    let stage = stage.with_players();
    stage.client.warm_up_player(SPOTIFY);
    stage.client.warm_up_player(APPLE);
    assert!(stage.orders().is_empty(), "the app starts first");
    // Nobody is signed in to Spotify.
    assert_eq!(stage.pass(WARM_UP_AFTER_MS), 1);
    assert_eq!(stage.orders().len(), 1);
    stage.say(APPLE, &json!({ "type": "ready", "authorized": true }));
    assert_eq!(stage.orders(), ["warmUp()"]);

    // Signing in again with the same sign-in does not mean that the light page failed with it.
    stage.client.sign_in(apple_session());
    stage.pass(WARM_UP_AFTER_MS);
    assert_eq!(stage.orders(), ["go https://music.apple.com/robots.txt"]);
    stage.say(APPLE, &json!({ "type": "ready", "authorized": true }));
    assert_eq!(stage.orders(), ["warmUp()"]);

    let mut other = apple_session();
    other.secondary_token = Some("other".into());
    stage.client.sign_in(other);
    stage.pass(WARM_UP_AFTER_MS);
    // Only a sign-in that the light page failed with is kept from it.
    assert_eq!(stage.orders(), ["go https://music.apple.com/robots.txt"]);
    let opened = stage.open(SONG);
    assert!(stage.orders().is_empty(), "the new page is waited for");
    stage.say(APPLE, &json!({ "type": "ready", "authorized": true }));
    assert!(lock(&opened).is_none());
    assert_eq!(stage.orders().len(), 5);
}

#[test]
fn spotify_plays_until_it_says_that_it_cannot() {
    let stage = Stage::spotify().with_players();
    let opened = stage.open(TRACK);
    assert_eq!(stage.orders(), [SPOTIFY_FOR_TRACK]);
    stage.say(SPOTIFY, &json!({ "type": "ready" }));
    assert_eq!(stage.orders(), spotify_load(1, ""));
    stage.say(SPOTIFY, &loaded("1"));
    assert_eq!(answer(&opened).artist, "Band");
    stage.client.seek_player(SPOTIFY, 1_500);
    assert_eq!(stage.orders(), ["seek(1500)"]);
    stage.say(SPOTIFY, &json!({ "type": "error", "message": "x" }));
    stage.say(SPOTIFY, &json!({ "type": "error", "message": "x" }));
    assert_eq!(stage.events().len(), 1);

    let refusal = json!({ "type": "unavailable", "message": "No Premium.",
        "premiumRequired": true });
    stage.say(SPOTIFY, &refusal);
    assert!(!stage.client.spotify_plays());
    assert!(!stage.client.has_signed_in(SPOTIFY));
    let refused = answer(&stage.open(TRACK));
    assert_eq!(refused.problem, Some(PlayerProblem::Unavailable));
    assert_eq!(refused.detail, "No Premium.");
    // Another account may have it.
    stage.client.sign_in(spotify_session());
    assert!(stage.client.spotify_plays());
}

#[test]
fn spotify_is_opened_to_renew_its_sign_in() {
    let stage = Stage::spotify().with_players();
    let opened = stage.open(TRACK);
    stage.orders();
    let token =
        json!({ "type": "token", "accessToken": "fresh", "expiresAtMs": now_ms() + 600_000 });
    stage.say(SPOTIFY, &token);
    let saved = stage.client.session(SPOTIFY).expect("a session");
    assert_eq!(saved.access_token, "fresh");
    assert_eq!(
        saved.secondary_token, None,
        "this page's token needs no other"
    );
    stage.say(SPOTIFY, &json!({ "type": "ready" }));
    stage.orders();
    stage.say(SPOTIFY, &loaded("1"));
    assert_eq!(answer(&opened).problem, None);

    stage.client.stop_player(SPOTIFY);
    stage.orders();
    stage.pass(IDLE_MS);
    assert_eq!(stage.orders(), ["close"]);
    let waits = lock(&stage.world.waits).clone();
    let (id, ms) = *waits.last().expect("a wait");
    assert!((470_000..=480_000).contains(&ms), "{ms}");
    stage.finish(id, 0, "");
    stage.pass(WARM_UP_AFTER_MS);
    assert_eq!(stage.orders(), [SPOTIFY_LIGHT]);
    stage.say(SPOTIFY, &json!({ "type": "ready" }));
    assert!(stage.orders().is_empty(), "only the sign-in was wanted");
}

/// The song of `number` does not start.
fn does_not_start(stage: &Stage, number: u32) {
    let request = number.to_string();
    let failed = json!({ "type": "loadFailed", "requestId": request, "message": "Too long." });
    stage.say(SPOTIFY, &failed);
}

#[test]
fn spotify_falls_back_to_its_web_app_when_the_small_player_does_not_open() {
    let stage = Stage::spotify().with_players();
    let opened = stage.open(TRACK);
    stage.orders();
    stage.say(
        SPOTIFY,
        &json!({ "type": "signedOut", "message": "No player." }),
    );
    assert_eq!(stage.orders(), ["go https://open.spotify.com/"]);
    stage.say(SPOTIFY, &json!({ "type": "ready" }));
    assert_eq!(stage.orders(), spotify_load(1, ""));
    // Its own failure is not tried again.
    does_not_start(&stage, 1);
    let refused = answer(&opened);
    assert_eq!(refused.problem, Some(PlayerProblem::SongFailed));
    assert_eq!(refused.detail, "Too long.");
}

#[test]
fn a_spotify_sign_in_that_has_run_out_still_gets_the_small_player() {
    let stage = Stage::new().with_players();
    stage.client.sign_in(Session {
        expires_at: Some(1),
        ..spotify_session()
    });
    stage.open(TRACK);
    assert_eq!(stage.orders(), [SPOTIFY_FOR_TRACK]);
}

#[test]
fn spotify_gets_the_small_player_when_only_the_browser_knows_the_sign_in() {
    let stage = Stage::new().with_players();
    let opened = stage.open(TRACK);
    assert_eq!(stage.orders(), [SPOTIFY_FOR_TRACK]);
    // Without one there either, the web app has the last word.
    let signed_out = json!({ "type": "signedOut", "message": "Sign in." });
    stage.say(SPOTIFY, &signed_out);
    assert_eq!(stage.orders(), ["go https://open.spotify.com/"]);
    stage.say(SPOTIFY, &signed_out);
    assert_eq!(answer(&opened).problem, Some(PlayerProblem::SignIn));
}

#[test]
fn a_song_that_does_not_start_gets_a_new_small_player_before_the_web_app() {
    let light = "go https://open.spotify.com/robots.txt";
    let stage = Stage::spotify().with_players();
    let opened = stage.open(TRACK);
    stage.orders();
    stage.say(SPOTIFY, &json!({ "type": "ready" }));
    stage.orders();
    does_not_start(&stage, 1);
    assert_eq!(stage.orders(), [light]);
    stage.say(SPOTIFY, &json!({ "type": "ready" }));
    assert_eq!(stage.orders(), spotify_load(2, ""));
    // The web app takes over once that has not worked either.
    does_not_start(&stage, 2);
    assert_eq!(stage.orders(), ["go https://open.spotify.com/"]);
    assert_eq!(answer(&opened).problem, Some(PlayerProblem::SongFailed));

    // A song that plays on the new page clears it of all doubt.
    let stage = Stage::spotify().with_players();
    stage.open(TRACK);
    for number in [1, 3] {
        stage.orders();
        stage.say(SPOTIFY, &json!({ "type": "ready" }));
        stage.orders();
        does_not_start(&stage, number);
        assert_eq!(stage.orders(), [light]);
        stage.say(SPOTIFY, &json!({ "type": "ready" }));
        stage.orders();
        stage.say(SPOTIFY, &loaded(&(number + 1).to_string()));
        stage.open(TRACK);
    }
}

#[test]
fn a_song_spotify_does_not_have_is_not_tried_again() {
    let stage = Stage::spotify().with_players();
    let opened = stage.open(TRACK);
    stage.orders();
    stage.say(SPOTIFY, &json!({ "type": "ready" }));
    stage.orders();
    let failed =
        json!({ "type": "loadFailed", "requestId": "1", "message": "Gone.", "final": true });
    stage.say(SPOTIFY, &failed);
    assert_eq!(answer(&opened).detail, "Gone.");
    assert!(stage.orders().is_empty());
}

#[test]
fn a_song_goes_on_when_its_page_is_lost() {
    let stage = Stage::spotify_playing();
    stage.client.player_page_lost(SPOTIFY, "Gone.");
    let held = stage.client.player_state(SPOTIFY);
    assert!(held.is_playing && held.has_media && held.position >= 60_000);
    assert_eq!(stage.orders(), ["close", SPOTIFY_FOR_TRACK]);
    stage.say(SPOTIFY, &json!({ "type": "ready" }));
    let orders = stage.orders();
    let load = orders.last().expect("a load");
    assert!(
        load.starts_with(r#"load("2", "0123456789012345678901", 60"#),
        "{load}"
    );
    stage.say(SPOTIFY, &loaded("2"));
    assert!(stage.client.player_state(SPOTIFY).is_playing);
    assert!(stage.events().is_empty());
    // Said again after the view is gone, it is no news.
    stage.client.attach_player(SPOTIFY, false);
    stage.client.player_page_lost(SPOTIFY, "Gone.");
    assert!(stage.orders().is_empty());
}

#[test]
fn a_song_plays_at_the_listeners_speed() {
    let stage = Stage::playing();
    stage.orders();
    let speed = |speed| PlayerSettings {
        speed: Some(speed),
        ..PlayerSettings::default()
    };
    stage.client.set_up_player(APPLE, &speed(150));
    stage.client.set_up_player(APPLE, &speed(150));
    assert_eq!(stage.orders(), ["setSpeed(1.50, true)"]);
    // Told again before the next song, as the page may be a new one by then.
    let _opened = stage.open(SONG);
    assert!(stage.orders().contains(&"setSpeed(1.50, true)".to_owned()));
    let spotify = Stage::spotify_playing();
    spotify.client.set_up_player(SPOTIFY, &speed(150));
    assert!(spotify.orders().is_empty());
}

#[test]
fn a_song_that_waits_for_the_connection_is_seen_to_go_on() {
    let stage = Stage::spotify_playing();
    let state = |is_playing| json!({ "type": "state", "positionMs": 60_000, "durationMs": 200_000, "playing": is_playing });
    stage.say(SPOTIFY, &state(true));
    assert!(stage.events().is_empty());
    stage.say(SPOTIFY, &state(false));
    assert!(!stage.client.player_state(SPOTIFY).is_playing);
    stage.say(SPOTIFY, &state(true));
    assert!(stage.client.player_state(SPOTIFY).is_playing);
    assert_eq!(stage.events(), [PlayerEvent::Changed, PlayerEvent::Changed]);
}

#[test]
fn a_paused_song_whose_page_is_lost_waits_for_the_listener() {
    let stage = Stage::spotify_playing();
    stage.client.toggle_player(SPOTIFY);
    stage.client.player_page_lost(SPOTIFY, "Gone.");
    assert_eq!(stage.orders(), ["pause()", "close"]);
    stage.client.seek_player(SPOTIFY, 90_000);
    assert!(stage.orders().is_empty());
    stage.client.toggle_player(SPOTIFY);
    assert_eq!(stage.orders(), [SPOTIFY_FOR_TRACK]);
    stage.say(SPOTIFY, &json!({ "type": "ready" }));
    assert_eq!(stage.orders(), spotify_load(2, ", 90000"));
    // Its last page fails too, and there is nothing else to try.
    let failed = json!({ "type": "loadFailed", "requestId": "2", "message": "No.", "final": true });
    stage.say(SPOTIFY, &failed);
    let detail = "No.".to_owned();
    assert_eq!(stage.events(), [PlayerEvent::Failed { detail }]);
}

#[test]
fn a_load_whose_page_is_lost_is_tried_again() {
    for provider in [APPLE, SPOTIFY] {
        let (stage, path) = match provider {
            APPLE => (Stage::apple(), SONG),
            SPOTIFY => (Stage::spotify(), TRACK),
        };
        let stage = stage.with_players();
        let ready = json!({ "type": "ready", "authorized": true });
        let opened = stage.open(path);
        stage.orders();
        stage.say(provider, &ready);
        stage.orders();
        stage.client.player_page_lost(provider, "Gone.");
        assert!(lock(&opened).is_none());
        let orders = stage.orders();
        assert!(
            orders[0] == "close" && orders[1].starts_with("start "),
            "{orders:?}"
        );
        stage.say(provider, &ready);
        assert_eq!(stage.orders().len(), 4);
        stage.say(provider, &loaded("2"));
        assert_eq!(answer(&opened).problem, None);
    }
}

#[test]
fn a_page_that_is_late_twice_is_given_up() {
    let stage = Stage::spotify().with_players();
    for expected in [&[][..], &["close".to_owned()]] {
        let opened = stage.open(TRACK);
        stage.orders();
        stage.pass(45_000);
        assert_eq!(answer(&opened).problem, Some(PlayerProblem::NotStarted));
        assert_eq!(stage.orders(), expected);
    }
}

#[test]
fn a_page_that_cannot_be_reached_says_so_at_once() {
    let stage = Stage::spotify().with_players();
    let opened = stage.open(TRACK);
    stage.orders();
    stage.say(
        SPOTIFY,
        &json!({ "type": "unreachable", "message": "Offline." }),
    );
    assert_eq!(answer(&opened).problem, Some(PlayerProblem::NotStarted));
    // The next song tries anew, also with the light page.
    assert_eq!(stage.orders(), ["close"]);
    stage.open(TRACK);
    assert_eq!(stage.orders(), [SPOTIFY_FOR_TRACK]);
}

#[test]
fn the_clock_waits_for_a_song_that_stands_still() {
    let stage = Stage::spotify_playing();
    stage.say(SPOTIFY, &json!({ "type": "stalled", "positionMs": 59_000 }));
    let state = stage.client.player_state(SPOTIFY);
    assert!(state.is_playing);
    std::thread::sleep(std::time::Duration::from_millis(5));
    assert_eq!(stage.client.player_state(SPOTIFY).position, 59_000);
}

#[test]
fn spotify_opens_the_next_song_early() {
    let stage = Stage::spotify().with_players();
    stage.client.prepare_in_player(TRACK);
    assert!(stage.orders().is_empty(), "there is no page yet");
    let stage = Stage::spotify_playing();
    stage.client.prepare_in_player(TRACK);
    assert_eq!(stage.orders(), [r#"prepare("0123456789012345678901")"#]);
}

#[test]
fn a_shell_without_a_place_for_the_view_has_no_player() {
    let stage = Stage::apple().with_players();
    let opened = stage.open(SONG);
    stage.orders();
    stage.client.attach_player(APPLE, false);
    stage.say(APPLE, &json!({ "type": "ready", "authorized": true }));
    stage.client.warm_up_player(APPLE);
    assert!(stage.orders().is_empty());
    let refused = answer(&stage.open(SONG));
    assert_eq!(refused.problem, Some(PlayerProblem::NoView));
    drop(opened);
}

#[test]
fn a_token_that_runs_out_soon_is_renewed_by_the_web_app() {
    let start = |token: &str| {
        let stage = Stage::new().with_players();
        let mut session = apple_session();
        session.access_token = token.into();
        session.storefront = None;
        stage.client.sign_in(session);
        stage.open(SONG);
        stage.orders().remove(0)
    };
    // What says when it runs out: 1970, and long from now. Others do not say.
    let web_app = "start https://music.apple.com/us/search";
    assert_eq!(start("h.eyJleHAiOjF9.s"), web_app);
    for token in ["h.eyJleHAiOjQxMDI0NDQ4MDB9.s", "h.!!!.s", "h.e30.s", "dev"] {
        assert_eq!(start(token), "start https://music.apple.com/robots.txt");
    }
}

#[test]
fn messages_from_the_pages_are_read_with_care() {
    use crate::streaming::{apple::bridge as apple, spotify::bridge as spotify};
    let state = br#"{"type":"state","playing":true,"positionMs":1234.6,"durationMs":-3}"#;
    let message = apple::parse_message(state).expect("a message");
    assert_eq!((message.kind, message.is_playing), ("state", true));
    assert_eq!((message.position_ms, message.duration_ms), (1_235, 0));
    let message = spotify::parse_message(state).expect("a message");
    assert_eq!((message.position_ms, message.duration_ms), (1_235, 0));
    let ready = br#"{"type":"ready","authorized":"yes"}"#;
    assert!(
        !apple::parse_message(ready)
            .expect("a message")
            .is_authorized
    );
    for odd in ["", "not json", "[1]", r#"{"type":"other"}"#] {
        assert_eq!(apple::parse_message(odd.as_bytes()), None);
        assert_eq!(spotify::parse_message(odd.as_bytes()), None);
    }
}
