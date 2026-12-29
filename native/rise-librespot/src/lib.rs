//! Plays Spotify songs with librespot, a player that Spotify had no part in. It hears and says the
//! same as Spotify's own player for other programs does, so that `rise-core` treats both alike:
//! `client/soloist.rs` there says what is played and when.

mod output;

use std::path::PathBuf;
use std::sync::{Arc, Mutex, PoisonError};
use std::thread;
use std::time::{Duration, SystemTime, UNIX_EPOCH};

use librespot_core::authentication::Credentials;
use librespot_core::cache::Cache;
use librespot_core::config::SessionConfig;
use librespot_core::error::ErrorKind;
use librespot_core::{Session, SpotifyId, SpotifyUri};
use librespot_metadata::audio::{AudioItem, UniqueFields};
use librespot_playback::config::{Bitrate, PlayerConfig};
use librespot_playback::mixer::NoOpVolume;
use librespot_playback::player::{Player, PlayerEvent};
use rise_core::playback::web::linear_gain;
use rise_core::streaming::client::{LibrespotStart, SpotifySignIn};
use serde_json::{json, Value};
use tokio::sync::mpsc::{unbounded_channel, UnboundedReceiver, UnboundedSender};
use tokio::time::{interval, sleep, timeout};

use output::Output;

const SIGN_IN_PATIENCE: Duration = Duration::from_secs(12);
/// A key comes within a moment. A refused one is asked for again after three seconds.
const KEY_PATIENCE: Duration = Duration::from_millis(2_500);
/// Any song that is there in every country.
const A_SONG: &str = "spotify:track:4cOdK2wGLETKBW3PvgPWqT";
const LOOK_EVERY: Duration = Duration::from_secs(1);
/// How long to wait before each try to get a lost connection back.
const RETRIES: [u64; 5] = [0, 1, 3, 8, 20];
/// Songs that were played lately, so that they need not come over the network again.
const CACHE_BYTES: u64 = 100 * 1024 * 1024;

/// What happened to the player.
#[derive(Debug)]
pub enum Happened {
    Said(Value),
    /// It ended by itself.
    Lost,
}

type Tell = Arc<dyn Fn(Happened) + Send + Sync>;

pub struct Librespot {
    tell: Tell,
    orders: Mutex<Option<UnboundedSender<Value>>>,
}

impl std::fmt::Debug for Librespot {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("Librespot").finish_non_exhaustive()
    }
}

impl Librespot {
    pub fn new(tell: Tell) -> Self {
        Self {
            tell,
            orders: Mutex::new(None),
        }
    }

    fn set(&self, orders: Option<UnboundedSender<Value>>) {
        *self.orders.lock().unwrap_or_else(PoisonError::into_inner) = orders;
    }

    /// Starts it, instead of the one that runs already.
    pub fn start(&self, start: LibrespotStart) {
        let (orders, mut inbox) = unbounded_channel();
        self.set(Some(orders));
        let tell = Arc::clone(&self.tell);
        thread::spawn(move || {
            let runtime = tokio::runtime::Builder::new_current_thread()
                .enable_all()
                .build();
            let ended = match runtime {
                Ok(runtime) => runtime.block_on(run(&tell, start, &mut inbox)),
                Err(_) => Ended::Lost,
            };
            // One that was stopped as it signed in may have failed at that too.
            if matches!(ended, Ended::Lost) && !inbox.is_closed() {
                tell(Happened::Lost);
            }
        });
    }

    /// False when it does not run.
    pub fn say(&self, command: &str) -> bool {
        let orders = self.orders.lock().unwrap_or_else(PoisonError::into_inner);
        let command = serde_json::from_str(command).unwrap_or_default();
        orders
            .as_ref()
            .is_some_and(|orders| orders.send(command).is_ok())
    }

    pub fn stop(&self) {
        self.set(None);
    }
}

enum Ended {
    Asked,
    Lost,
}

fn now_ms() -> u64 {
    let now = SystemTime::now().duration_since(UNIX_EPOCH);
    now.map_or(0, |now| u64::try_from(now.as_millis()).unwrap_or(u64::MAX))
}

fn credentials_of(sign_in: &SpotifySignIn) -> Option<Credentials> {
    match sign_in {
        SpotifySignIn::Token(token) => Some(Credentials::with_access_token(token)),
        SpotifySignIn::Saved(saved) => serde_json::from_str(saved).ok(),
    }
}

fn named(name: &str) -> Value {
    json!({ "decorations": { "identity": { "name": name } } })
}

/// A song as Spotify's own player describes it, under the address it was asked for by.
fn item(uri: &str, song: &AudioItem) -> Value {
    let (artists, album) = match &song.unique_fields {
        UniqueFields::Track { artists, album, .. } => (
            artists.iter().map(|artist| artist.name.clone()).collect(),
            album.clone(),
        ),
        UniqueFields::Episode { show_name, .. } => (vec![show_name.clone()], String::new()),
        UniqueFields::Local { .. } => (Vec::new(), String::new()),
    };
    let creators: Vec<Value> = artists
        .iter()
        .map(|artist: &String| json!({ "entity": named(artist) }))
        .collect();
    json!({ "uri": uri, "decorations": {
        "identity": { "name": song.name },
        "creators": creators,
        "parent": { "entity": named(&album) },
        "playback": { "duration_ms": song.duration_ms },
    } })
}

/// What plays, as it was last told.
struct Playing {
    /// The song that was asked for last, and what librespot calls it.
    song: Option<(String, SpotifyUri)>,
    item: Value,
    status: &'static str,
    position: u32,
    queued: Option<String>,
    /// The song has to be loaded anew before it can go on.
    is_over: bool,
}

struct Engine {
    tell: Tell,
    player: Arc<Player>,
    output: Output,
    now: Playing,
}

impl Engine {
    fn say(&self, message: Value) {
        (self.tell)(Happened::Said(message));
    }

    fn say_state(&self) {
        self.say(json!({
            "type": "playback_state",
            "status": self.now.status,
            "item": self.now.item,
            "position": {
                "position_ms": self.now.position,
                "timestamp_ms": now_ms(),
                "speed": if self.now.status == "playing" { 1.0 } else { 0.0 },
            },
        }));
    }

    fn load(&mut self, uri: &str, position: u32) {
        let Ok(song) = SpotifyUri::from_uri(uri) else {
            self.say(json!({ "type": "play_failed", "message": "It is not a song's address." }));
            return;
        };
        self.output.pause(false);
        self.player.load(song.clone(), true, position);
        self.now = Playing {
            song: Some((uri.to_owned(), song)),
            item: Value::Null,
            status: "buffering",
            position,
            queued: None,
            is_over: false,
        };
    }

    fn order(&mut self, order: &Value) {
        let uri = order["uri"].as_str();
        let number = |name: &str| {
            let number = order[name].as_i64().unwrap_or(0).max(0);
            u32::try_from(number).unwrap_or(u32::MAX)
        };
        match (order["command"].as_str().unwrap_or_default(), uri) {
            ("play", Some(uri)) => {
                self.output.clear();
                self.load(uri, 0);
                self.say(json!({ "type": "command_result", "command": "play" }));
            }
            ("play", None) => {
                if let Some((uri, _)) = self.now.song.clone().filter(|_| self.now.is_over) {
                    self.load(&uri, self.now.position);
                } else {
                    self.output.pause(false);
                    self.player.play();
                }
                self.say(json!({ "type": "command_result", "command": "play" }));
            }
            ("pause", _) => {
                self.output.pause(true);
                self.player.pause();
            }
            ("seek", _) => {
                let at = number("position_ms");
                self.output.clear();
                self.now.position = at;
                self.player.seek(at);
            }
            ("skip_next", _) => {
                if let Some(next) = self.now.queued.take() {
                    self.output.clear();
                    self.load(&next, 0);
                }
            }
            ("add_to_queue", Some(uri)) => {
                if let Ok(song) = SpotifyUri::from_uri(uri) {
                    self.player.preload(song);
                    self.now.queued = Some(uri.to_owned());
                }
            }
            ("prefetch", Some(uri)) => {
                if let Ok(song) = SpotifyUri::from_uri(uri) {
                    self.player.prefetch(vec![song]);
                }
            }
            ("set_volume", _) => {
                let volume = i32::try_from(number("volume")).unwrap_or(100);
                self.output.set_volume(gain(volume));
            }
            ("get_state", _) => self.say_state(),
            _ => {}
        }
    }

    fn is_now(&self, song: &SpotifyUri) -> bool {
        self.now.song.as_ref().is_some_and(|(_, now)| now == song)
    }

    fn heard(&mut self, event: PlayerEvent) {
        match event {
            PlayerEvent::TrackChanged { audio_item } => {
                if let Some((uri, _)) = &self.now.song {
                    self.now.item = item(uri, &audio_item);
                    let item = &self.now.item;
                    self.say(json!({ "type": "track_changed", "item": item }));
                }
            }
            PlayerEvent::Playing {
                track_id,
                position_ms,
                ..
            } if self.is_now(&track_id) => self.is_at("playing", position_ms),
            PlayerEvent::Paused {
                track_id,
                position_ms,
                ..
            } if self.is_now(&track_id) => self.is_at("paused", position_ms),
            PlayerEvent::Seeked {
                track_id,
                position_ms,
                ..
            }
            | PlayerEvent::PositionCorrection {
                track_id,
                position_ms,
                ..
            } if self.is_now(&track_id) => self.is_at(self.now.status, position_ms),
            PlayerEvent::EndOfTrack { track_id, .. } if self.is_now(&track_id) => {
                if let Some(next) = self.now.queued.take() {
                    // It was got ready, so it follows without a gap.
                    self.load(&next, 0);
                } else {
                    self.now.is_over = true;
                    self.is_at("idle", 0);
                }
            }
            PlayerEvent::Unavailable { track_id, .. } if self.is_now(&track_id) => {
                self.fail(
                    "Spotify does not have it for this account, or the network failed.",
                    false,
                );
            }
            PlayerEvent::AudioKeyUnavailable { track_id, .. } if self.is_now(&track_id) => {
                self.fail("Spotify refused the key to the song.", true);
            }
            _ => {}
        }
    }

    fn is_at(&mut self, status: &'static str, position: u32) {
        self.now.status = status;
        self.now.position = position;
        // Before its song is known there is nothing to say this about.
        if !self.now.item.is_null() {
            self.say_state();
        }
    }

    fn fail(&mut self, why: &str, is_refused: bool) {
        self.now.is_over = true;
        self.now.status = "idle";
        self.say(json!({ "type": "play_failed", "message": why, "is_refused": is_refused }));
    }
}

#[allow(clippy::cast_possible_truncation)] // Between 0 and 1.
fn gain(volume: i32) -> f32 {
    linear_gain(volume, false) as f32
}

/// Signs in. `Err(true)` when Spotify does not accept the sign-in, `Err(false)` when it was not
/// reached.
async fn connect(cache: &Cache, credentials: Credentials) -> Result<Session, bool> {
    let session = Session::new(SessionConfig::default(), Some(cache.clone()));
    match timeout(SIGN_IN_PATIENCE, session.connect(credentials, true)).await {
        Ok(Ok(())) => Ok(session),
        Ok(Err(error)) => Err(error.kind == ErrorKind::PermissionDenied),
        Err(_) => Err(false),
    }
}

/// Whether Spotify gives the key to a song. It refuses some accounts every one, although they can
/// sign in. True when that cannot be told.
async fn is_given_songs(session: &Session) -> bool {
    let Ok(uri) = SpotifyUri::from_uri(A_SONG) else {
        return true;
    };
    let song = AudioItem::get_file(session, uri.clone());
    let Ok(Ok(song)) = timeout(SIGN_IN_PATIENCE, song).await else {
        return true;
    };
    let (Some(file), Ok(id)) = (song.files.values().next(), SpotifyId::try_from(&uri)) else {
        return true;
    };
    let key = timeout(KEY_PATIENCE, session.audio_key().request(id, *file)).await;
    matches!(key, Ok(Ok(_)))
}

async fn run(tell: &Tell, start: LibrespotStart, orders: &mut UnboundedReceiver<Value>) -> Ended {
    let say = |message: Value| tell(Happened::Said(message));
    let refuse = || {
        say(json!({ "type": "auth_state", "logged_in": false, "is_refused": true }));
    };
    let Some(credentials) = credentials_of(&start.sign_in) else {
        refuse();
        return wait_for_the_end(orders).await;
    };
    let songs: Option<PathBuf> = std::fs::create_dir_all(&start.cache)
        .is_ok()
        .then_some(start.cache);
    // The sign-in is kept in memory here. `rise-core` saves it encrypted.
    let Ok(cache) = Cache::new(None, None, songs, Some(CACHE_BYTES)) else {
        return Ended::Lost;
    };
    let cache = cache.with_memory_credentials();
    let mut session = match connect(&cache, credentials).await {
        Ok(session) => session,
        Err(true) => {
            refuse();
            return wait_for_the_end(orders).await;
        }
        Err(false) => return Ended::Lost,
    };
    if orders.is_closed() {
        session.shutdown();
        return Ended::Asked;
    }
    if !is_given_songs(&session).await {
        session.shutdown();
        say(json!({
            "type": "auth_state", "logged_in": false, "is_refused": true, "is_blocked": true,
        }));
        return wait_for_the_end(orders).await;
    }
    if let Some(saved) = cache.credentials() {
        let saved = serde_json::to_string(&saved).unwrap_or_default();
        say(json!({ "type": "signed_in", "saved": saved }));
    }

    let output = Output::new(gain(start.volume));
    let config = PlayerConfig {
        bitrate: Bitrate::Bitrate320,
        normalisation: start.is_smart_volume,
        // The speakers take finer steps than the ones that noise is added for.
        ditherer: None,
        ..PlayerConfig::default()
    };
    let sink = output.clone();
    let player = Player::new(config, session.clone(), Box::new(NoOpVolume), move || {
        Box::new(sink)
    });
    let mut events = player.get_player_event_channel();
    let mut engine = Engine {
        tell: Arc::clone(tell),
        player,
        output,
        now: Playing {
            song: None,
            item: Value::Null,
            status: "idle",
            position: 0,
            queued: None,
            is_over: false,
        },
    };
    say(json!({ "type": "auth_state", "logged_in": true }));

    let mut look = interval(LOOK_EVERY);
    let mut tries = 0;
    let ended = loop {
        tokio::select! {
            order = orders.recv() => match order {
                Some(order) => engine.order(&order),
                None => break Ended::Asked,
            },
            event = events.recv() => match event {
                Some(event) => engine.heard(event),
                None => break Ended::Lost,
            },
            _ = look.tick() => {
                if engine.player.is_invalid() {
                    break Ended::Lost;
                }
                if !session.is_invalid() {
                    continue;
                }
                // The song goes on with what it has while the connection is made again.
                let Some(wait) = RETRIES.get(tries) else { break Ended::Lost };
                tries += 1;
                sleep(Duration::from_secs(*wait)).await;
                let Some(saved) = cache.credentials() else { break Ended::Lost };
                match connect(&cache, saved).await {
                    Ok(new) => {
                        engine.player.set_session(new.clone());
                        session = new;
                        tries = 0;
                    }
                    Err(true) => {
                        refuse();
                        break Ended::Asked;
                    }
                    Err(false) => {}
                }
            }
        }
    };
    engine.output.pause(true);
    session.shutdown();
    ended
}

/// It stays, though it can do nothing, until it is stopped: trying again would not help.
async fn wait_for_the_end(orders: &mut UnboundedReceiver<Value>) -> Ended {
    while orders.recv().await.is_some() {}
    Ended::Asked
}
