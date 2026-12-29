//! Apple Music's songs without a browser, with the system's player and Apple played by the test.

use std::sync::atomic::Ordering;
use std::sync::{Arc, Mutex};

use serde_json::{json, Value};

use super::tests::Stage;
use super::*;
use crate::streaming::apple::song::tests::{piece, setup, PLAYLIST};
use crate::tasks::lock;

const APPLE: Provider = Provider::AppleMusic;
const SONG: &str = "applemusic://song/1440";
const OTHER: &str = "applemusic://song/1441";
const PATIENCE_MS: u64 = 9_000;
const IDLE_MS: u64 = 40_000;
const PAUSED_MS: u64 = 300_000;
const DURATION: i64 = 13_750;

type Answer = Arc<Mutex<Option<PlayerOpened>>>;

fn challenge() -> DirectEvent {
    let text = "<A><Challenge>YWJj</Challenge></A>";
    DirectEvent::Challenge(text.encode_utf16().flat_map(u16::to_le_bytes).collect())
}

/// How Apple answers, by a part of the address.
fn apple(request: &Request) -> (u16, Vec<u8>) {
    let range = request.headers.iter().find(|(name, _)| name == "Range");
    let list = PLAYLIST
        .replace("700@0", &format!("{}@0", setup().len()))
        .replace("300@700", &format!("{}@700", piece().len()))
        .replace("200@1000", &format!("{}@1000", piece().len()));
    let answer = |text: String| (200, text.into_bytes());
    match (request.url.as_str(), range) {
        (url, _) if url.ends_with("/webPlayback") => answer(
            json!({ "songList": [{ "hls-key-server-url": "https://a.test/license",
                "assets": [{ "flavor": "28:ctrp256", "URL": "https://a.test/list.m3u8",
                    "metadata": { "itemName": "Song", "artistName": "Band",
                        "playlistName": "Record", "duration": DURATION } }] }] })
            .to_string(),
        ),
        ("https://a.test/list.m3u8", _) => answer(list),
        ("https://a.test/license", _) => answer(json!({ "license": "bGljZW5zZQ==" }).to_string()),
        (_, Some((_, range))) if range.starts_with("bytes=0-") => (206, setup()),
        (_, Some(_)) => (206, piece()),
        (url, _) if url.ends_with("/play") => (200, Vec::new()),
        _ => (0, Vec::new()),
    }
}

impl Stage {
    fn direct() -> Self {
        let stage = Self::apple();
        stage.world.has_direct.store(true, Ordering::SeqCst);
        stage.client.attach_player(APPLE, true);
        stage
    }

    /// Answers what was asked of Apple, except for addresses that contain `refused`.
    fn answer_but(&self, refused: &str) {
        loop {
            let asked = {
                let mut waiting = lock(&self.world.waiting);
                let next = waiting.iter().position(|(_, request)| request.is_some());
                next.and_then(|at| waiting.remove(at))
            };
            let Some((id, Some(request))) = asked else {
                return;
            };
            let is_refused = !refused.is_empty() && request.url.contains(refused);
            let (status, body) = if is_refused {
                (500, Vec::new())
            } else {
                apple(&request)
            };
            let response = Response {
                status,
                body,
                ..Response::default()
            };
            self.client.answer(id, response);
        }
    }

    fn put_on(&self, path: &'static str) -> Answer {
        let client = Arc::clone(&self.client);
        let answer = self
            .start(async move { client.open_in_player(path).await })
            .1;
        self.answer_but("");
        answer
    }

    fn direct_told(&self) -> Vec<String> {
        let orders = std::mem::take(&mut *lock(&self.world.direct));
        orders.iter().map(|order| format!("{order:?}")).collect()
    }

    /// What the web view was told, in short.
    fn browser(&self) -> Vec<&'static str> {
        let orders = std::mem::take(&mut *lock(&self.world.orders));
        let kinds = orders.iter().map(|(_, _, order)| match order {
            Order::Start { .. } => "start",
            Order::Go { .. } => "go",
            Order::Run { .. } => "run",
            Order::Close => "close",
        });
        kinds.collect()
    }

    fn wait_out(&self, ms: u64) {
        let mut waits = lock(&self.world.waits);
        let (over, left) = waits.drain(..).partition::<Vec<_>, _>(|wait| wait.1 == ms);
        *waits = left;
        drop(waits);
        for (id, _) in over {
            self.client.answer(id, Response::default());
        }
        self.answer_but("");
    }

    fn said(&self, number: u64, event: DirectEvent) {
        self.client.direct_said(number, event);
        self.answer_but("");
    }

    /// A song without a browser, that can be heard.
    fn heard() -> Self {
        let stage = Self::direct();
        let answer = stage.put_on(SONG);
        stage.said(1, DirectEvent::Started);
        assert_eq!(taken(&answer).problem, None);
        stage.direct_told();
        stage
    }

    /// Why, from where and to where, for each moment Apple was told of; a start has no why.
    fn reports(&self) -> Vec<(Option<i64>, i64, Option<i64>)> {
        let mut asked = lock(&self.world.asked);
        let (reports, others) = asked
            .drain(..)
            .partition::<Vec<_>, _>(|r| r.url.contains("universal-activity"));
        *asked = others;
        let read = reports.iter().map(|request| {
            let body: Value = serde_json::from_slice(&request.body).expect("JSON");
            let play = &body["data"][0];
            (
                play["end-reason-type"].as_i64(),
                play["start-position-in-milliseconds"]
                    .as_i64()
                    .expect("a start"),
                play["end-position-in-milliseconds"].as_i64(),
            )
        });
        read.collect()
    }
}

fn taken(answer: &Answer) -> PlayerOpened {
    lock(answer).take().expect("an answer")
}

#[test]
fn a_song_is_played_without_a_browser() {
    let stage = Stage::direct();
    let settings = PlayerSettings {
        volume: Some(50),
        crossfade_seconds: Some(3),
        ..PlayerSettings::default()
    };
    stage.client.set_up_player(APPLE, &settings);
    stage.client.ready_player(APPLE);
    assert_eq!(stage.direct_told(), ["Ready"]);
    stage.client.warm_up_player(APPLE);
    let answer = stage.put_on(SONG);
    let opened = match &lock(&stage.world.direct)[..] {
        [DirectOrder::Open(song)] => song.clone(),
        other => panic!("{other:?}"),
    };
    assert_eq!((opened.volume, opened.crossfade), (125_000, 3));
    assert_eq!((opened.first, opened.start_at), (0, 0));
    assert_eq!(opened.duration, DURATION);
    assert_eq!(opened.starts, [0, 95_000_000]);

    stage.direct_told();
    stage.said(1, challenge());
    assert_eq!(stage.direct_told(), ["License(1)"]);
    stage.said(1, DirectEvent::Need(1));
    assert_eq!(stage.direct_told(), ["Piece(1, 1)"]);
    assert!(lock(&answer).is_none(), "it cannot be heard yet");
    stage.said(1, DirectEvent::Started);
    let answer = taken(&answer);
    assert_eq!((answer.title.as_str(), answer.problem), ("Song", None));
    let state = stage.client.player_state(APPLE);
    assert!(state.is_playing && state.has_media);
    assert_eq!(state.duration, DURATION);

    stage.said(1, DirectEvent::At(5_000));
    assert!(stage.client.player_state(APPLE).position >= 5_000);
    stage.said(7, DirectEvent::At(9_000));
    assert!(
        stage.client.player_state(APPLE).position < 9_000,
        "another song"
    );
    stage.said(1, DirectEvent::Ended);
    let events = std::mem::take(&mut *lock(&stage.world.events));
    assert_eq!(events, [(APPLE, PlayerEvent::Completed)]);
    assert!(stage.browser().is_empty());
    assert_eq!(
        stage.reports(),
        [(None, 0, None), (Some(7), 0, Some(DURATION))]
    );
}

#[test]
fn what_the_listener_does_reaches_the_player_and_apple() {
    let stage = Stage::heard();
    stage.said(1, DirectEvent::At(4_000));
    stage.client.toggle_player(APPLE);
    // What was said just before the pause does not undo it.
    stage.said(1, DirectEvent::At(4_000));
    assert!(!stage.client.player_state(APPLE).is_playing);
    stage.client.toggle_player(APPLE);
    stage.said(1, DirectEvent::At(4_000));
    stage.client.seek_player(APPLE, 9_000);
    let mute = PlayerSettings {
        is_muted: Some(true),
        ..PlayerSettings::default()
    };
    stage.client.set_up_player(APPLE, &mute);
    stage.client.stop_player(APPLE);
    assert_eq!(
        stage.direct_told(),
        ["Pause", "Play", "Seek(9000)", "Volume(0)", "Stop"]
    );
    stage.wait_out(IDLE_MS);
    assert_eq!(stage.direct_told(), ["Close"]);
    let reports = stage.reports();
    let reasons: Vec<_> = reports.iter().map(|report| report.0).collect();
    assert_eq!(reasons, [None, Some(3), None, Some(12), Some(13), Some(5)]);
    assert_eq!(reports[4].2, Some(9_000));
    assert!(reports[5].1 == 9_000 && reports[5].2 >= Some(9_000));
}

#[test]
fn the_next_song_uses_the_same_player_and_what_was_prepared() {
    let stage = Stage::heard();
    stage.client.prepare_in_player(OTHER);
    stage.answer_but("");
    let asked = stage.asked("webPlayback");
    let answer = stage.put_on(OTHER);
    assert_eq!(
        stage.asked("webPlayback"),
        asked,
        "it was asked for already"
    );
    assert_eq!(stage.direct_told(), ["Stop", "Open(2)"]);
    stage.said(1, DirectEvent::Ended);
    assert!(lock(&stage.world.events).is_empty(), "that song is gone");
    stage.said(2, DirectEvent::Started);
    assert_eq!(taken(&answer).problem, None);
    assert_eq!(stage.reports().len(), 3);
}

#[test]
fn only_the_song_that_was_picked_last_starts() {
    let stage = Stage::direct();
    let first = stage.put_on(SONG);
    let second = stage.put_on(OTHER);
    assert_eq!(taken(&first).problem, Some(PlayerProblem::SongFailed));
    stage.said(1, DirectEvent::Started);
    assert!(lock(&second).is_none());
    stage.said(2, DirectEvent::Started);
    assert_eq!(taken(&second).problem, None);
    assert!(stage.browser().is_empty());
}

#[test]
fn a_start_that_fails_is_tried_again_and_then_left_to_the_browser() {
    let stage = Stage::direct();
    let answer = stage.put_on(SONG);
    stage.said(1, DirectEvent::Failed("broken".into()));
    assert_eq!(stage.direct_told(), ["Open(1)", "Close", "Open(2)"]);
    assert!(stage.browser().is_empty());
    stage.said(2, DirectEvent::Failed("broken".into()));
    assert_eq!(stage.direct_told(), ["Close"]);
    assert_eq!(stage.browser(), ["start"]);
    assert!(lock(&answer).is_none(), "the browser is at it");
    assert!(stage.log().contains("broken"));

    // After another one, the browser is used without trying first.
    stage.client.stop_player(APPLE);
    stage.put_on(OTHER);
    stage.said(3, DirectEvent::Failed("broken".into()));
    stage.said(4, DirectEvent::Failed("broken".into()));
    stage.direct_told();
    stage.client.stop_player(APPLE);
    stage.put_on(SONG);
    assert!(stage.direct_told().is_empty());
    assert!(stage.reports().is_empty(), "nothing was heard");
}

#[test]
fn a_start_that_takes_too_long_is_left_to_the_browser_at_once() {
    let stage = Stage::direct();
    stage.put_on(SONG);
    stage.wait_out(PATIENCE_MS);
    assert_eq!(stage.direct_told(), ["Open(1)", "Close"]);
    assert_eq!(stage.browser(), ["start"]);
    // One that starts after all is not heard twice.
    stage.said(1, DirectEvent::Started);
    assert!(!stage.client.player_state(APPLE).has_media);
}

#[test]
fn windows_gets_longer_once_it_has_all_it_needs() {
    let stage = Stage::direct();
    let answer = stage.put_on(SONG);
    stage.said(1, challenge());
    stage.wait_out(PATIENCE_MS);
    assert!(stage.browser().is_empty());
    stage.said(1, DirectEvent::Started);
    assert_eq!(taken(&answer).problem, None);

    let stage = Stage::direct();
    stage.put_on(SONG);
    stage.said(1, challenge());
    stage.wait_out(PATIENCE_MS);
    stage.wait_out(15_000);
    assert_eq!(stage.browser(), ["start"]);
}

#[test]
fn a_song_that_breaks_down_goes_on_where_it_was() {
    let stage = Stage::heard();
    stage.said(1, DirectEvent::At(9_600));
    stage.said(1, DirectEvent::Failed("gone".into()));
    match &lock(&stage.world.direct)[..] {
        [DirectOrder::Close, DirectOrder::Open(song)] => {
            assert!((9_600..9_900).contains(&song.start_at));
            assert_eq!((song.number, song.first), (2, 1));
        }
        other => panic!("{other:?}"),
    }
    stage.said(2, DirectEvent::Started);
    let state = stage.client.player_state(APPLE);
    assert!(state.is_playing && state.position >= 9_600);
    stage.direct_told();
    // The second time it is the browser's.
    stage.said(2, DirectEvent::Failed("gone".into()));
    assert_eq!(stage.direct_told(), ["Close"]);
    assert_eq!(stage.browser(), ["start"]);
    assert!(lock(&stage.world.events).is_empty(), "nobody noticed");
}

#[test]
fn a_song_that_stays_paused_gives_its_player_up() {
    let stage = Stage::heard();
    stage.said(1, DirectEvent::At(2_000));
    stage.client.toggle_player(APPLE);
    stage.wait_out(PAUSED_MS);
    assert_eq!(stage.direct_told(), ["Pause", "Close"]);
    stage.client.toggle_player(APPLE);
    stage.answer_but("");
    assert_eq!(stage.direct_told(), ["Open(2)"]);
    stage.said(2, DirectEvent::Started);
    assert!(stage.client.player_state(APPLE).position >= 2_000);
    let reports = stage.reports();
    assert_eq!(reports.len(), 3);
    assert_eq!(reports[2].0, None);
    assert!(reports[2].1 >= 2_000);
}

#[test]
fn the_browser_plays_what_the_system_cannot() {
    let settings = [r#"{ "speed": 150 }"#, r#"{ "smartVolume": true }"#];
    for settings in settings {
        let stage = Stage::direct();
        let settings = serde_json::from_str(settings).expect("settings");
        stage.client.set_up_player(APPLE, &settings);
        stage.put_on(SONG);
        assert!(stage.direct_told().is_empty());
        assert_eq!(stage.browser(), ["start"]);
    }
    let stage = Stage::heard();
    stage.put_on("applemusic://station/ra.1");
    assert_eq!(stage.direct_told(), ["Stop", "Close"]);
    assert_eq!(stage.browser(), ["start"]);
}

#[test]
fn another_speed_moves_the_song_to_the_browser() {
    let stage = Stage::heard();
    let faster = PlayerSettings {
        speed: Some(150),
        ..PlayerSettings::default()
    };
    stage.client.set_up_player(APPLE, &faster);
    assert_eq!(stage.direct_told(), ["Stop", "Close"]);
    assert_eq!(stage.browser(), ["start"]);
}

#[test]
fn a_piece_that_does_not_come_is_asked_for_again() {
    let stage = Stage::heard();
    stage.client.direct_said(1, DirectEvent::Need(1));
    stage.answer_but("song.mp4");
    assert!(stage.direct_told().is_empty());
    stage.wait_out(500);
    assert_eq!(stage.direct_told(), ["Piece(1, 1)"]);
}

#[test]
fn apple_is_told_later_when_it_cannot_be_reached() {
    let stage = Stage::direct();
    stage.put_on(SONG);
    stage.client.direct_said(1, DirectEvent::Started);
    stage.answer_but("universal-activity");
    assert_eq!(stage.reports().len(), 1);
    stage.wait_out(5_000);
    assert_eq!(stage.reports().len(), 1);
    stage.wait_out(30_000);
    assert!(stage.reports().is_empty(), "it was told");
}
