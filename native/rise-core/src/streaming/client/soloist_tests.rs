//! Spotify songs in Soloist, which is played by the test.

use std::fs;
use std::sync::{Arc, Mutex};

use serde_json::{json, Value};

use super::soloist::{Approval, SoloistOrder, SoloistProblem, SoloistStatus, SpotifySignIn};
use super::tests::{run, Stage};
use super::*;
use crate::tasks::lock;

const ONE: &str = "spotify:track:0000000000000000000001";
const TWO: &str = "spotify:track:0000000000000000000002";
const THREE: &str = "spotify:track:0000000000000000000003";
const LENGTH: i64 = 200_000;

type Answer = Arc<Mutex<Option<PlayerOpened>>>;

fn song(uri: &str) -> Value {
    // The two releases of the first song are the only ones with the same name.
    let title = match uri {
        ONE | OTHER => "Song".to_owned(),
        _ => format!("Song {uri}"),
    };
    json!({ "uri": uri, "entity_type": "track", "decorations": {
        "identity": { "name": title },
        "parent": { "entity": { "decorations": { "identity": { "name": "Record" } } } },
        "creators": [{ "entity": { "decorations": { "identity": { "name": "Band" } } } }],
        "playback": { "duration_ms": LENGTH } } })
}

fn playing(uri: &str, position: i64) -> Value {
    json!({ "type": "playback_state", "status": "playing", "item": song(uri),
        "position": { "position_ms": position, "timestamp_ms": 0, "speed": 1.0 } })
}

impl Stage {
    fn with_soloist() -> Self {
        let stage = Self::new();
        let folder = stage.folder.join("Soloist");
        fs::create_dir_all(&folder).expect("a folder");
        fs::write(folder.join("settings.json"), r#"{"is_on":true}"#).expect("saved");
        for name in ["soloist.exe", "soloist"] {
            fs::write(folder.join(name), "").expect("saved");
        }
        stage.client.sign_in(super::tests::spotify_session());
        stage.client.attach_player(Provider::Spotify, true);
        stage
    }

    fn hear(&self, message: &Value) {
        self.client.soloist_said(message);
    }

    fn pick(&self, path: &'static str) -> Answer {
        let client = Arc::clone(&self.client);
        self.start(async move { client.open_in_player(path).await })
            .1
    }

    /// What Soloist was told since last asked, in short.
    fn told(&self) -> Vec<String> {
        let orders = std::mem::take(&mut *lock(&self.world.soloist));
        let short = orders.into_iter().map(|(_, order)| match order {
            SoloistOrder::Run { .. } => "run".to_owned(),
            SoloistOrder::Start { .. } => "start".to_owned(),
            SoloistOrder::StartLibrespot(_) => "librespot".to_owned(),
            SoloistOrder::Stop => "stop".to_owned(),
            SoloistOrder::Say(text) => {
                let said: Value = serde_json::from_str(&text).expect("JSON");
                let more = said["uri"].as_str().map(|uri| uri[uri.len() - 1..].into());
                let more = more.or_else(|| said["position_ms"].as_i64().map(|at| at.to_string()));
                let more = more.or_else(|| said["volume"].as_i64().map(|at| at.to_string()));
                let command = said["command"].as_str().unwrap_or_default();
                more.map_or(command.into(), |more: String| format!("{command} {more}"))
            }
        });
        // These come with every song, and change nothing.
        short
            .filter(|s| !s.starts_with("set_") || s.starts_with("set_volume"))
            .collect()
    }

    fn wait_over(&self, ms: std::ops::RangeInclusive<u64>) -> usize {
        let mut waits = lock(&self.world.waits);
        let (over, left) = waits
            .drain(..)
            .partition::<Vec<_>, _>(|w| ms.contains(&w.1));
        *waits = left;
        drop(waits);
        for (id, _) in &over {
            self.client.answer(*id, Response::default());
        }
        over.len()
    }

    /// All but that the song is not where it was, which `was_told_to_look` is for.
    fn told_events(&self) -> Vec<PlayerEvent> {
        let events = std::mem::take(&mut *lock(&self.world.events));
        let events = events.into_iter().map(|(_, event)| event);
        events.filter(|e| *e != PlayerEvent::Changed).collect()
    }

    fn was_told_to_look(&self) -> bool {
        let events = std::mem::take(&mut *lock(&self.world.events));
        events.iter().any(|(_, e)| *e == PlayerEvent::Changed)
    }

    fn follow(&self, uri: &str, position: i64) {
        self.hear(&json!({ "type": "command_result", "command": "play" }));
        self.hear(&playing(uri, position));
    }

    /// The first song, at this place.
    fn in_soloist(position: i64) -> Self {
        let stage = Self::with_soloist();
        let opened = stage.pick(ONE);
        assert_eq!(stage.told(), ["start"]);
        stage.hear(&json!({ "type": "auth_state", "logged_in": true }));
        assert_eq!(stage.told(), ["play 1"]);
        stage.follow(ONE, 0);
        let opened = lock(&opened).take().expect("an answer");
        assert_eq!((opened.problem, opened.artist.as_str()), (None, "Band"));
        stage.hear(&playing(ONE, position));
        stage.told();
        stage
    }

    fn place(&self) -> i64 {
        self.client.player_state(Provider::Spotify).position
    }
}

#[test]
fn a_song_plays_without_a_browser() {
    let stage = Stage::in_soloist(60_000);
    assert!(lock(&stage.world.orders).is_empty());
    let state = stage.client.player_state(Provider::Spotify);
    assert!(state.is_playing && state.has_media);
    assert!((60_000..61_000).contains(&state.position));
    assert_eq!(state.duration, LENGTH);

    stage.client.seek_player(Provider::Spotify, 90_000);
    stage.client.toggle_player(Provider::Spotify);
    let volume = PlayerSettings {
        volume: Some(40),
        ..PlayerSettings::default()
    };
    stage.client.set_up_player(Provider::Spotify, &volume);
    assert_eq!(stage.told(), ["seek 90000", "pause", "set_volume 40"]);
    assert!((90_000..91_000).contains(&stage.place()));

    // Waiting for the network is not a pause.
    stage.client.toggle_player(Provider::Spotify);
    stage.hear(&json!({ "type": "playback_changed", "status": "playing" }));
    stage.hear(&json!({ "type": "playback_changed", "status": "buffering" }));
    assert!(stage.client.player_state(Provider::Spotify).is_playing);
    stage.hear(&json!({ "type": "playback_changed", "status": "paused" }));
    assert!(!stage.client.player_state(Provider::Spotify).is_playing);
}

#[test]
fn the_next_song_follows_without_a_gap() {
    let stage = Stage::in_soloist(100_000);
    stage.client.prepare_in_player(TWO);
    assert!(stage.told().is_empty(), "too soon");
    assert_eq!(stage.wait_over(87_000..=88_000), 1);
    assert_eq!(stage.told(), ["add_to_queue 2"]);

    stage.hear(&json!({ "type": "track_changed", "item": song(TWO) }));
    assert_eq!(stage.told_events(), [PlayerEvent::Completed]);
    stage.hear(&playing(TWO, 40));
    // The app asks for it now, and it goes on as it is.
    let opened = stage.pick(TWO);
    assert!(stage.told().is_empty());
    assert_eq!(lock(&opened).take().expect("an answer").problem, None);
    assert!(stage.client.player_state(Provider::Spotify).is_playing);
    // So it is wanted.
    stage.wait_over(1_500..=1_500);
    assert!(stage.told().is_empty());
}

#[test]
fn soloist_does_not_go_on_by_itself() {
    let stage = Stage::in_soloist(LENGTH - 10_000);
    assert_eq!(stage.wait_over(9_100..=9_750), 1);
    assert_eq!(stage.told(), ["pause"]);
    assert_eq!(stage.told_events(), [PlayerEvent::Completed]);

    // One that follows and is not asked for is stopped.
    let stage = Stage::in_soloist(LENGTH - 5_000);
    stage.client.prepare_in_player(TWO);
    stage.wait_over(0..=0);
    stage.told();
    stage.hear(&playing(TWO, 0));
    assert_eq!(stage.wait_over(1_500..=1_500), 1);
    assert_eq!(stage.told(), ["pause"]);
}

#[test]
fn a_song_that_was_queued_for_nothing_is_skipped() {
    let stage = Stage::in_soloist(LENGTH - 5_000);
    stage.client.prepare_in_player(TWO);
    stage.wait_over(0..=0);
    assert_eq!(stage.told(), ["add_to_queue 2"]);
    // The listener picks another one just then.
    let opened = stage.pick(THREE);
    assert_eq!(stage.told(), ["play 3"]);
    stage.follow(THREE, 0);
    assert_eq!(lock(&opened).take().expect("an answer").problem, None);
    stage.hear(&playing(THREE, LENGTH - 5_000));
    stage.client.prepare_in_player(ONE);
    stage.wait_over(0..=0);
    stage.told();

    stage.hear(&playing(TWO, 0));
    assert_eq!(stage.told(), ["skip_next"]);
    assert_eq!(stage.told_events(), [PlayerEvent::Completed]);
    let opened = stage.pick(ONE);
    stage.hear(&playing(ONE, 0));
    assert_eq!(lock(&opened).take().expect("an answer").problem, None);
    assert!(!stage.told().contains(&"play 1".to_owned()));
}

#[test]
fn only_the_song_picked_last_is_played() {
    let stage = Stage::in_soloist(1_000);
    let first = stage.pick(TWO);
    let second = stage.pick(THREE);
    assert!(lock(&first).take().expect("an answer").problem.is_some());
    stage.follow(THREE, 0);
    assert_eq!(lock(&second).take().expect("an answer").problem, None);
    assert!(lock(&stage.world.orders).is_empty(), "no browser");
}

#[test]
fn the_same_song_starts_over() {
    let stage = Stage::in_soloist(150_000);
    let again = stage.pick(ONE);
    stage.follow(ONE, 150_500);
    assert!(lock(&again).is_none(), "it is still where it was");
    stage.hear(&playing(ONE, 0));
    assert_eq!(lock(&again).take().expect("an answer").problem, None);
    assert!(stage.place() < 1_000);
}

#[test]
fn the_browser_takes_over_when_soloist_does_not_work() {
    // It is not signed in.
    let stage = Stage::with_soloist();
    stage.pick(ONE);
    stage.hear(&json!({ "type": "auth_state", "logged_in": false }));
    assert_eq!(stage.client.soloist_status(), SoloistStatus::Starting);
    assert!(lock(&stage.world.orders).is_empty(), "it may still sign in");
    assert_eq!(stage.wait_over(5_000..=5_000), 1);
    assert_eq!(stage.client.soloist_status(), SoloistStatus::Pairing);
    assert_eq!(lock(&stage.world.orders).len(), 1);

    // It does not start the song.
    let stage = Stage::in_soloist(1_000);
    stage.pick(TWO);
    stage.told();
    // That of the first song is over already.
    assert_eq!(stage.wait_over(9_000..=9_000), 2);
    assert_eq!(stage.told(), ["pause"]);
    assert_eq!(lock(&stage.world.orders).len(), 1);
}

#[test]
fn a_breakdown_is_made_good() {
    let stage = Stage::in_soloist(70_000);
    stage.client.soloist_lost(Some(1));
    assert_eq!(stage.told(), ["start"]);
    stage.hear(&json!({ "type": "auth_state", "logged_in": true }));
    assert_eq!(stage.told(), ["play 1"]);
    stage.follow(ONE, 0);
    assert!(stage.told().iter().any(|told| told.starts_with("seek 70")));
    assert!(stage.told_events().is_empty());
    for _ in 0..2 {
        stage.client.soloist_lost(Some(1));
        assert_eq!(stage.told()[0], "start");
    }
    // It has not signed in since, so that is enough.
    stage.client.soloist_lost(Some(1));
    stage.client.soloist_lost(Some(1));
    assert_eq!(stage.client.soloist_status(), SoloistStatus::Failed);
}

#[test]
fn another_app_can_take_the_music_elsewhere() {
    let stage = Stage::in_soloist(70_000);
    stage.hear(&json!({ "type": "device_changed", "is_active": false }));
    assert!(!stage.client.player_state(Provider::Spotify).is_playing);
    assert!(stage.told_events().is_empty());
    stage.client.toggle_player(Provider::Spotify);
    assert_eq!(stage.told(), ["play 1"]);
}

#[test]
fn soloist_is_set_up_with_a_key() {
    let stage = Stage::spotify();
    stage.client.attach_player(Provider::Spotify, true);
    assert_eq!(stage.client.soloist_status(), SoloistStatus::Off);
    let set_up = |key: &'static str| {
        let client = Arc::clone(&stage.client);
        stage
            .start(async move { client.set_up_soloist(key).await })
            .1
    };
    assert_eq!(*lock(&set_up("")), Some(Some(SoloistProblem::Key)));
    assert_eq!(*lock(&set_up("two words")), Some(Some(SoloistProblem::Key)));
    let answer = set_up("abc");
    assert!(lock(&stage.world.asked)
        .last()
        .expect("a request")
        .url
        .starts_with("https://soloist-builds.spotifycdn.com/"));
    stage.serve();
    assert_eq!(*lock(&answer), Some(Some(SoloistProblem::Download)));

    // A sign-out forgets the key.
    let stage = Stage::in_soloist(0);
    let data = stage.folder.join("Soloist").join("data");
    fs::create_dir_all(&data).expect("a folder");
    stage.client.sign_out(Provider::Spotify);
    assert_eq!(stage.told(), ["stop"]);
    assert!(!data.exists());
    assert_eq!(stage.client.soloist_status(), SoloistStatus::Off);
}

/// Where Spotify's page goes when the listener approves.
fn approved(page: &str) -> String {
    let page = url::Url::parse(page).expect("an address");
    let state = page.query_pairs().find(|(name, _)| name == "state");
    let state = state.expect("a state").1.into_owned();
    format!("http://127.0.0.1:8898/login?code=abc&state={state}")
}

fn follow(stage: &Stage, address: String) -> Approval {
    let client = Arc::clone(&stage.client);
    stage.run(async move { client.follow_librespot(&address).await })
}

#[test]
fn spotify_is_signed_out_of_until_its_player_is_set_up() {
    let stage = Stage::spotify();
    stage.client.keep_set_up();
    // A computer that Spotify has no player for keeps it.
    let has_player = stage.client.soloist_status() != SoloistStatus::Unsupported;
    assert_eq!(stage.client.has_signed_in(Provider::Spotify), !has_player);
}

#[test]
fn a_song_put_on_from_another_app_is_opened_where_it_is() {
    let stage = Stage::with_soloist();
    stage.client.warm_up_player(Provider::Spotify);
    stage.told();
    stage.hear(&playing(TWO, 30_000));
    let events = stage.told_events();
    assert!(matches!(&events[..], [PlayerEvent::Remote { song, .. }] if song.path == TWO));
    // Stopping what played before leaves it be.
    stage.client.stop_player(Provider::Spotify);
    assert!(stage.told().is_empty());
    let opened = stage.pick(TWO);
    assert_eq!(stage.told(), ["play"]);
    assert!(lock(&opened).is_some());
    // The other app goes on to its next song.
    stage.hear(&playing(ONE, 0));
    let events = stage.told_events();
    assert!(matches!(&events[..], [PlayerEvent::Remote { song, .. }] if song.path == ONE));
    assert!(stage.told().is_empty());
}

fn device(is_active: bool) -> Value {
    json!({ "type": "device_changed", "is_active": is_active, "device_name": "Phone" })
}

#[test]
fn the_app_follows_a_song_to_the_phone_and_back() {
    let stage = Stage::in_soloist(60_000);
    // It pauses here before it says where it went.
    stage.hear(&json!({ "type": "playback_changed", "status": "paused" }));
    stage.hear(&device(false));
    assert!(!stage.client.player_state(Provider::Spotify).is_playing);
    // What the phone does is not shown as playing here.
    stage.hear(&playing(ONE, 90_000));
    assert!(!stage.client.player_state(Provider::Spotify).is_playing);
    stage.told();
    stage.hear(&device(true));
    assert_eq!(stage.told(), ["get_state"]);
    stage.hear(&playing(ONE, 120_000));
    assert!(stage.client.player_state(Provider::Spotify).is_playing);
    assert!((120_000..121_000).contains(&stage.place()));
    assert!(stage.told_events().is_empty());
    stage.client.toggle_player(Provider::Spotify);
    assert_eq!(stage.told(), ["pause"]);
}

#[test]
fn another_song_picked_on_the_phone_is_shown_with_its_cover_once_back() {
    let stage = Stage::in_soloist(60_000);
    stage.hear(&device(false));
    let mut item = song(TWO);
    item["decorations"]["visual_identity"] = json!({ "cover": [
        { "url": "https://i.scdn.co/image/small", "size": "small" },
        { "url": "https://i.scdn.co/image/large", "size": "large" } ] });
    stage.hear(&json!({ "type": "track_changed", "item": item }));
    assert!(stage.told_events().is_empty());
    stage.hear(&device(true));
    stage.hear(&json!({ "type": "playback_changed", "status": "playing" }));
    let events = stage.told_events();
    let [PlayerEvent::Remote { song, .. }] = &events[..] else {
        panic!("{events:?}")
    };
    assert_eq!(
        song.artwork_url.as_deref(),
        Some("https://i.scdn.co/image/large")
    );
    let details = stage.client.track_details(TWO).expect("noted");
    assert_eq!(details.artwork_url, song.artwork_url);
}

fn with_librespot() -> Stage {
    let stage = Stage::spotify();
    stage.client.attach_player(Provider::Spotify, true);
    stage.reply(
        "accounts.spotify.com/api/token",
        200,
        r#"{"access_token":"fresh"}"#,
    );
    let page = stage.client.begin_librespot();
    assert_eq!(follow(&stage, page.clone()), Approval::Waiting);
    assert_eq!(follow(&stage, approved(&page)), Approval::Approved);
    stage
}

#[test]
fn an_account_that_librespot_is_blocked_for_stays_with_the_web_player() {
    let stage = Stage::spotify();
    stage.client.attach_player(Provider::Spotify, true);
    stage.reply(
        "accounts.spotify.com/api/token",
        200,
        r#"{"access_token":"fresh"}"#,
    );
    let address = approved(&stage.client.begin_librespot());
    let client = Arc::clone(&stage.client);
    let answer = stage
        .start(async move { client.follow_librespot(&address).await })
        .1;
    stage.serve_requests();
    assert_eq!(*lock(&answer), None);
    stage.hear(&json!({ "type": "auth_state", "logged_in": false, "is_refused": true, "is_blocked": true }));
    assert_eq!(*lock(&answer), Some(Approval::Blocked));
    assert_eq!(stage.client.soloist_status(), SoloistStatus::Blocked);
}

#[test]
fn librespot_is_turned_off_when_it_is_blocked_later() {
    let stage = with_librespot();
    stage.hear(&json!({ "type": "auth_state", "logged_in": false, "is_refused": true, "is_blocked": true }));
    assert_eq!(stage.client.soloist_status(), SoloistStatus::Blocked);
    stage.told();
    stage.pick(TWO);
    assert!(!stage.told().contains(&"play 2".to_owned()));
}

fn sign_in_of(order: &SoloistOrder) -> SpotifySignIn {
    let SoloistOrder::StartLibrespot(start) = order else {
        panic!("{order:?}")
    };
    start.sign_in.clone()
}

#[test]
fn librespot_plays_once_it_is_approved_of() {
    let stage = with_librespot();
    let fresh = SpotifySignIn::Token("fresh".into());
    assert_eq!(sign_in_of(&lock(&stage.world.soloist)[0].1), fresh);
    assert_eq!(stage.told(), ["librespot"]);
    assert_eq!(stage.client.soloist_status(), SoloistStatus::Starting);
    stage.hear(&json!({ "type": "signed_in", "saved": "for later" }));
    stage.hear(&json!({ "type": "auth_state", "logged_in": true }));
    assert_eq!(stage.client.soloist_status(), SoloistStatus::Librespot);

    let opened = stage.pick(ONE);
    assert_eq!(stage.told(), ["play 1"]);
    stage.follow(ONE, 0);
    assert_eq!(lock(&opened).take().expect("an answer").problem, None);
    stage.client.prepare_in_player(TWO);
    assert_eq!(stage.told(), ["get_state", "prefetch 2"]);

    // The next start of the app signs in with what librespot gave, which is not kept as it is.
    let kept = fs::read(stage.folder.join("Librespot").join("sign-in.bin")).expect("kept");
    assert!(!String::from_utf8_lossy(&kept).contains("later"));
    let next = Stage::reopen(&stage);
    next.client.attach_player(Provider::Spotify, true);
    next.client.warm_up_player(Provider::Spotify);
    let saved = SpotifySignIn::Saved("for later".into());
    assert_eq!(sign_in_of(&lock(&next.world.soloist)[0].1), saved);

    stage.client.sign_out(Provider::Spotify);
    assert!(!stage.folder.join("Librespot").join("sign-in.bin").exists());
    assert_eq!(stage.client.soloist_status(), SoloistStatus::Off);
}

#[test]
fn librespot_is_not_used_when_it_is_refused() {
    let stage = Stage::spotify();
    let page = stage.client.begin_librespot();
    let refused = approved(&page).replace("code=abc", "error=access_denied");
    assert_eq!(follow(&stage, refused), Approval::Refused);
    // An answer that was not asked for.
    stage.client.begin_librespot();
    assert_eq!(follow(&stage, approved(&page)), Approval::Refused);
    assert_eq!(stage.client.soloist_status(), SoloistStatus::Off);

    let stage = with_librespot();
    stage.hear(&json!({ "type": "auth_state", "logged_in": false, "is_refused": true }));
    assert_eq!(stage.client.soloist_status(), SoloistStatus::Failed);
}

#[test]
fn a_song_librespot_cannot_play_is_not_waited_for() {
    let stage = with_librespot();
    stage.hear(&json!({ "type": "auth_state", "logged_in": true }));
    stage.pick(ONE);
    stage.told();
    stage.hear(&json!({ "type": "play_failed", "message": "No key.", "is_refused": true }));
    assert!(stage.log().contains("No key."));
    // Nor are the ones after it, for a while.
    stage.pick(TWO);
    assert!(!stage.told().contains(&"play 2".to_owned()));
}

const PHONE: &str = "phone1";
const HERE: &str = "here1";

fn cluster(active: &str, uri: &str, position: i64, is_paused: bool) -> Value {
    let device =
        |name: &str, kind: &str| json!({ "name": name, "device_type": kind, "can_play": true });
    json!({
        "active_device_id": active,
        "server_timestamp_ms": "5000",
        "devices": { PHONE: device("Phone", "SMARTPHONE"), HERE: device(super::soloist::DEVICE_NAME, "SPEAKER") },
        "player_state": {
            "timestamp": "3000", "position_as_of_timestamp": position.to_string(),
            "duration": LENGTH.to_string(), "is_playing": true, "is_paused": is_paused,
            "track": { "uri": uri } },
    })
}

impl Stage {
    fn tell_of(&self, cluster: &Value) {
        self.client.channel_said(&json!({
            "uri": "hm://connect-state/v1/cluster", "payloads": [{ "cluster": cluster }] }));
    }

    /// The first song, which has moved to the phone.
    fn on_phone() -> Self {
        let stage = Self::in_soloist(60_000);
        stage.reply("connect-state/v1/", 200, "{}");
        stage.reply(
            "connect-state/v1/devices/",
            200,
            cluster(HERE, ONE, 60_000, false),
        );
        stage
            .client
            .channel_said(&json!({ "headers": { "Spotify-Connection-Id": "abc" } }));
        stage.serve_requests();
        assert_eq!(stage.asked("connect-state/v1/devices/hobs_"), 1);
        stage.hear(&device(false));
        stage.tell_of(&cluster(PHONE, ONE, 88_000, false));
        stage.told();
        stage.told_events();
        stage
    }

    /// What the phone was told since last asked.
    fn phone_told(&self) -> Vec<String> {
        self.serve_requests();
        let asked = std::mem::take(&mut *lock(&self.world.asked));
        let told = asked
            .iter()
            .filter(|r| r.url.ends_with(&format!("/to/{PHONE}")));
        told.map(|r| {
            let body: Value = serde_json::from_slice(&r.body).expect("JSON");
            match body["command"]["endpoint"].as_str() {
                Some(endpoint) => endpoint.to_owned(),
                None => body.to_string(),
            }
        })
        .collect()
    }
}

#[test]
fn what_the_phone_plays_is_shown_as_it_goes() {
    let stage = Stage::on_phone();
    let state = stage.client.player_state(Provider::Spotify);
    assert!(state.is_playing);
    // It was there two seconds before Spotify said so.
    assert!(
        (90_000..91_000).contains(&state.position),
        "{}",
        state.position
    );
    // The listener skips ahead on the phone, and pauses it.
    stage.tell_of(&cluster(PHONE, ONE, 118_000, false));
    assert!((120_000..121_000).contains(&stage.place()));
    stage.tell_of(&cluster(PHONE, ONE, 121_000, true));
    assert!(!stage.client.player_state(Provider::Spotify).is_playing);
    assert_eq!(stage.place(), 121_000);
    // What Soloist says of itself changes nothing.
    stage.hear(&json!({ "type": "playback_changed", "status": "playing" }));
    assert!(!stage.client.player_state(Provider::Spotify).is_playing);
    assert!(stage.told().is_empty());
}

#[test]
fn the_phone_does_what_the_app_asks() {
    let stage = Stage::on_phone();
    stage.phone_told();
    stage.client.seek_player(Provider::Spotify, 30_000);
    stage.client.toggle_player(Provider::Spotify);
    assert_eq!(stage.phone_told(), ["seek_to", "pause"]);
    // Of a slider that is dragged, the places passed while one is being told are left out.
    for volume in [30, 35, 40] {
        stage.client.set_spotify_volume(volume);
    }
    assert_eq!(
        stage.phone_told(),
        [r#"{"volume":19660}"#, r#"{"volume":26214}"#]
    );
    let volume = |stage: &Stage| {
        let devices = stage.client.spotify_devices();
        devices.iter().find(|d| d.is_active).and_then(|d| d.volume)
    };
    assert_eq!(volume(&stage), Some(40));
    // What was said before that does not move the slider back.
    stage.tell_of(&cluster(PHONE, ONE, 88_000, false));
    assert_eq!(volume(&stage), Some(40));
    // That of this computer stays its own.
    let here = PlayerSettings {
        volume: Some(70),
        ..PlayerSettings::default()
    };
    stage.client.set_up_player(Provider::Spotify, &here);
    assert!(stage.phone_told().is_empty());
    assert!(stage.told().is_empty(), "nothing is asked of this computer");
}

#[test]
fn a_song_picked_while_the_phone_plays_goes_there() {
    let stage = Stage::on_phone();
    stage.phone_told();
    let opened = stage.pick(TWO);
    assert!(stage.phone_told().contains(&"play".to_owned()));
    stage.tell_of(&cluster(PHONE, TWO, 0, false));
    stage.serve_requests();
    assert_eq!(lock(&opened).take().expect("an answer").problem, None);
    assert!(!stage.told().contains(&"play 2".to_owned()));

    // A phone that does not take it leaves it to this computer.
    let stage = Stage::on_phone();
    stage.reply("player/command", 500, "");
    stage.pick(TWO);
    stage.serve_requests();
    assert!(stage.told().contains(&"play 2".to_owned()));
}

#[test]
fn another_song_on_the_phone_is_opened_with_its_details() {
    let stage = Stage::on_phone();
    stage.reply("getTrack", 200, json!({ "data": { "trackUnion": {
        "name": "Other", "duration": { "totalMilliseconds": LENGTH },
        "firstArtist": { "items": [{ "profile": { "name": "Singer" } }] },
        "albumOfTrack": { "name": "Disc", "coverArt": { "sources": [{ "url": "https://i.scdn.co/image/x", "width": 640 }] } } } } }));
    stage.tell_of(&cluster(PHONE, THREE, 10_000, false));
    stage.serve_requests();
    let events = stage.told_events();
    let [PlayerEvent::Remote {
        song,
        is_elsewhere: true,
    }] = &events[..]
    else {
        panic!("{events:?}")
    };
    assert_eq!(
        (
            song.path.as_str(),
            song.title.as_str(),
            song.artist.as_str()
        ),
        (THREE, "Other", "Singer")
    );
    stage.phone_told();
    let opened = stage.pick(THREE);
    assert_eq!(lock(&opened).take().expect("an answer").problem, None);
    assert!(stage.phone_told().is_empty(), "it goes on as it is");
    assert!(stage.client.player_state(Provider::Spotify).is_playing);
    assert!(stage.client.follows_other_app());
}

#[test]
fn the_listener_picks_the_device() {
    let stage = Stage::on_phone();
    let devices = stage.client.spotify_devices();
    let short: Vec<_> = devices
        .iter()
        .map(|d| (d.id.as_str(), d.kind.as_str(), d.is_here, d.is_active))
        .collect();
    assert_eq!(
        short,
        [
            (HERE, "speaker", true, false),
            (PHONE, "smartphone", false, true)
        ]
    );
    let client = Arc::clone(&stage.client);
    let (_, moved) = stage.start(async move { client.play_spotify_on(HERE).await });
    stage.serve_requests();
    assert_eq!(stage.asked(&format!("/to/{HERE}")), 1);
    // It was asleep, and is asked again.
    for _ in 0..9 {
        stage.wait_over(100..=100);
    }
    stage.serve_requests();
    assert_eq!(stage.asked(&format!("/to/{HERE}")), 2);
    assert_eq!(*lock(&moved), None, "Spotify saying so is not enough");
    // Soloist takes it from there.
    stage.hear(&device(true));
    stage.tell_of(&cluster(HERE, ONE, 90_000, false));
    stage.wait_over(100..=100);
    assert_eq!(*lock(&moved), Some(true));
    stage.hear(&playing(ONE, 95_000));
    let state = stage.client.player_state(Provider::Spotify);
    assert!(state.is_playing && (95_000..96_000).contains(&state.position));
    assert_eq!(stage.told_events(), [PlayerEvent::Devices]);
    stage.told();
    stage.client.toggle_player(Provider::Spotify);
    assert_eq!(stage.told(), ["pause"]);
}

#[test]
fn a_lost_channel_is_opened_again() {
    let stage = Stage::on_phone();
    let opened = lock(&stage.world.channel).len();
    stage.client.channel_lost();
    // What the phone plays stays until it is known better.
    assert!(stage.client.player_state(Provider::Spotify).is_playing);
    stage.wait_over(1_000..=1_000);
    assert_eq!(lock(&stage.world.channel).len(), opened + 1);
    stage.client.sign_out(Provider::Spotify);
    assert_eq!(
        lock(&stage.world.channel).last(),
        Some(&ChannelOrder::Close)
    );
}

#[test]
fn the_phone_goes_on_with_a_song_that_was_paused_here() {
    let stage = Stage::on_phone();
    stage.tell_of(&cluster(HERE, ONE, 60_000, true));
    stage.hear(&device(true));
    stage.client.toggle_player(Provider::Spotify);
    stage.hear(&json!({ "type": "playback_changed", "status": "paused" }));
    assert!(!stage.client.player_state(Provider::Spotify).is_playing);
    stage.told_events();
    stage.hear(&device(false));
    // The phone takes its time.
    stage.wait_over(1_500..=1_500);
    stage.tell_of(&cluster(PHONE, ONE, 88_000, false));
    let state = stage.client.player_state(Provider::Spotify);
    assert!(state.is_playing && (90_000..91_000).contains(&state.position));
    assert!(stage.was_told_to_look());
    // As it goes on there is nothing new to see, until it is moved.
    stage.tell_of(&cluster(PHONE, ONE, 88_100, false));
    assert!(!stage.was_told_to_look());
    stage.tell_of(&cluster(PHONE, ONE, 118_000, false));
    assert!(stage.was_told_to_look());
}

#[test]
fn a_song_without_a_cover_gets_one() {
    let stage = Stage::with_soloist();
    stage.reply(
        "getTrack",
        200,
        json!({ "data": { "trackUnion": {
        "name": "Other", "albumOfTrack": { "name": "Disc", "coverArt": { "sources": [
            { "url": "https://i.scdn.co/image/x", "width": 640 }] } } } } }),
    );
    stage.reply("https://i.scdn.co/image/x", 200, "picture");
    let picture = run!(stage, |client| client.track_artwork(THREE));
    assert_eq!(picture.as_deref().map(Vec::as_slice), Some(&b"picture"[..]));
    let details = stage.client.track_details(THREE).expect("noted");
    assert_eq!(
        details.artwork_url.as_deref(),
        Some("https://i.scdn.co/image/x")
    );
}

/// Another release of the first song.
const OTHER: &str = "spotify:track:0000000000000000000009";

#[test]
fn another_release_of_the_song_is_the_same_song() {
    let stage = Stage::with_soloist();
    let details = TrackDetails {
        title: "Song".into(),
        artwork_url: Some("https://i.scdn.co/image/asked".into()),
        ..TrackDetails::default()
    };
    stage.client.set_track_details(ONE, details.clone());
    let opened = stage.pick(ONE);
    stage.hear(&json!({ "type": "auth_state", "logged_in": true }));
    // Spotify plays another one for it.
    stage.follow(OTHER, 0);
    assert_eq!(lock(&opened).take().expect("an answer").problem, None);
    stage.reply("connect-state/v1/", 200, "{}");
    let mut now = cluster(HERE, OTHER, 60_000, false);
    now["player_state"]["track"]["metadata"] = json!({ "requested_uri": ONE });
    now["player_state"]["next_tracks"] =
        json!([{ "uri": THREE, "metadata": { "requested_uri": TWO } }]);
    stage.reply("connect-state/v1/devices/", 200, now.clone());
    stage
        .client
        .channel_said(&json!({ "headers": { "Spotify-Connection-Id": "abc" } }));
    stage.serve_requests();
    stage.told_events();
    // To the phone and back, which each may say either of the two.
    for (active, uri) in [(PHONE, ONE), (PHONE, OTHER), (HERE, OTHER), (PHONE, OTHER)] {
        now["active_device_id"] = json!(active);
        now["player_state"]["track"]["uri"] = json!(uri);
        stage.hear(&device(active == HERE));
        stage.tell_of(&now);
        stage.hear(&playing(OTHER, 70_000));
        // It is the same song in the queue, and is shown as the release that plays.
        let events = stage.told_events();
        let is_shown = |event: &PlayerEvent| match event {
            PlayerEvent::NowPlaying { song } => song.path == ONE && song.album == "Record",
            event => *event == PlayerEvent::Devices,
        };
        assert!(events.iter().all(is_shown), "{events:?}");
        assert!(stage.client.player_state(Provider::Spotify).is_playing);
    }
    let shown = stage.client.track_details(ONE).expect("noted");
    assert_eq!(shown.album, "Record");
    // The next one is told of as the app knows it.
    now["player_state"]["track"] = json!({ "uri": THREE });
    stage.reply(
        "getTrack",
        200,
        json!({ "data": { "trackUnion": { "name": "Next" } } }),
    );
    stage.tell_of(&now);
    stage.serve_requests();
    let events = stage.told_events();
    assert!(
        matches!(&events[..], [PlayerEvent::Remote { song, .. }] if song.path == TWO),
        "{events:?}"
    );
}

#[test]
fn the_release_that_plays_is_shown_when_soloist_names_the_one_asked_for() {
    let stage = Stage::in_soloist(60_000);
    stage.reply("connect-state/v1/", 200, "{}");
    let mut now = cluster(HERE, OTHER, 60_000, false);
    now["player_state"]["track"]["metadata"] = json!({ "requested_uri": ONE });
    stage.reply("connect-state/v1/devices/", 200, now.clone());
    stage.reply(
        "getTrack",
        200,
        json!({ "data": { "trackUnion": { "name": "Song", "albumOfTrack": {
            "name": "Live", "coverArt": { "sources": [{ "url": "https://i.scdn.co/image/live" }] } } } } }),
    );
    stage
        .client
        .channel_said(&json!({ "headers": { "Spotify-Connection-Id": "abc" } }));
    stage.serve_requests();
    stage.tell_of(&now);
    stage.serve_requests();
    let shown = stage.client.track_details(ONE).expect("noted");
    assert_eq!(shown.album, "Live");
    assert_eq!(
        shown.artwork_url.as_deref(),
        Some("https://i.scdn.co/image/live")
    );
    let is_told = |event: &PlayerEvent| matches!(event, PlayerEvent::NowPlaying { song } if song.path == ONE && song.album == "Live");
    let events = stage.told_events();
    assert_eq!(
        events.iter().filter(|e| is_told(e)).count(),
        1,
        "{events:?}"
    );
    // Soloist goes on naming the other, which changes nothing.
    stage.hear(&playing(ONE, 70_000));
    stage.tell_of(&now);
    assert!(!stage.told_events().iter().any(is_told));
    assert_eq!(stage.client.track_details(ONE), Some(shown));
}

#[test]
fn a_rearranged_queue_is_a_new_one_to_spotify() {
    let stage = Stage::on_phone();
    let sent = |songs: &[&str]| -> Vec<(String, String)> {
        let songs = songs.iter().map(|uri| (*uri).to_owned()).collect();
        stage.client.set_spotify_queue(songs);
        stage.wait_over(400..=400);
        let asked = std::mem::take(&mut *lock(&stage.world.asked));
        let queue = asked
            .iter()
            .filter_map(|r| serde_json::from_slice::<Value>(&r.body).ok())
            .find(|body| body["command"]["endpoint"] == "set_queue")
            .expect("sent");
        let text = |value: &Value| value.as_str().expect("text").to_owned();
        let songs = queue["command"]["next_tracks"].as_array().expect("songs");
        songs
            .iter()
            .map(|song| (text(&song["uri"]), text(&song["uid"])))
            .collect()
    };
    let first = sent(&[TWO, THREE, TWO]);
    assert_ne!(first[0].1, first[2].1, "the same song twice");
    // It only looks at the uids, so each has to move with its song.
    let second = sent(&[THREE, TWO, TWO]);
    assert_eq!(
        second,
        [first[1].clone(), first[0].clone(), first[2].clone()]
    );
}

#[test]
fn the_queue_is_the_same_on_both() {
    let stage = Stage::on_phone();
    stage
        .client
        .set_spotify_queue(vec![TWO.into(), THREE.into()]);
    stage.wait_over(400..=400);
    let sent = stage.phone_told();
    assert_eq!(sent, ["set_queue"]);
    // What Spotify adds by itself is not part of it.
    let queue = |songs: &[&str]| {
        let mut now = cluster(PHONE, ONE, 90_000, false);
        let mut next: Vec<Value> = songs
            .iter()
            .map(|uri| json!({ "uri": uri, "provider": "queue" }))
            .collect();
        next.push(json!({ "uri": ONE, "provider": "context" }));
        next.push(json!({ "uri": OTHER, "provider": "autoplay" }));
        now["player_state"]["next_tracks"] = json!(next);
        now
    };
    stage.tell_of(&queue(&[TWO, THREE]));
    stage.wait_over(2_500..=2_500);
    assert!(stage.phone_told().is_empty(), "it has it");
    assert!(stage.told_events().is_empty());
    // Changed on the phone.
    stage.tell_of(&queue(&[THREE]));
    assert_eq!(stage.told_events(), [PlayerEvent::Queue]);
    let client = Arc::clone(&stage.client);
    let (_, taken) = stage.start(async move { client.spotify_queue(ONE).await });
    assert_eq!(lock(&taken).take().flatten(), Some(vec![THREE.to_owned()]));
    // The app has the same by then, so nothing is sent back.
    stage.client.prepare_in_player(THREE);
    stage.client.set_spotify_queue(vec![THREE.into()]);
    stage.tell_of(&queue(&[THREE]));
    assert!(stage.phone_told().is_empty());
    // Next on the phone goes on in the app's queue.
    let mut next = queue(&[]);
    next["player_state"]["track"]["uri"] = json!(THREE);
    stage.reply(
        "getTrack",
        200,
        json!({ "data": { "trackUnion": { "name": "Third" } } }),
    );
    stage.tell_of(&next);
    stage.serve_requests();
    assert_eq!(stage.told_events(), [PlayerEvent::Completed]);
}
