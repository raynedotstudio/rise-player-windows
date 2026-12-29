//! Spotify songs played by Soloist, Spotify's own player for other programs to control. It has no
//! browser in it, so it takes a tenth of the memory of the web player and is much quicker to start.
//! Each listener needs a key of their own from Spotify, and picks this computer once in one of
//! Spotify's apps. Until then, and whenever Soloist does not work, the web player is used.
//!
//! The shell only runs the program and passes messages on. What is asked of it is decided here.
//! Spotify's documentation of the messages: developer.spotify.com/documentation/soloist
//!
//! A listener who does not want to do that can choose librespot instead, which Spotify does not
//! allow. It only needs their approval on Spotify's page, and takes and gives the same messages.

use std::collections::HashMap;
use std::fs;
use std::io::Cursor;
use std::path::PathBuf;
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant, SystemTime};

use rsa::rand_core::{OsRng, RngCore};
use serde::{Deserialize, Serialize};
use serde_json::{json, Value};
use sha2::{Digest, Sha256};

use super::connect::Connect;
use super::net::Request;
use super::web_player::{Loaded, NowPlaying, PlayerEvent};
use super::{now_ms, Client, TrackDetails};
use crate::extensions::archive::Archive;
use crate::streaming::model::Provider;
use crate::streaming::spotify::{playable_id, playable_uri, TRACK_PREFIX};
use crate::tasks::{lock, Shared};
use crate::text::encode_base64;

/// What this computer is called in Spotify's apps.
pub(super) const DEVICE_NAME: &str = "Rise Media Player";
/// Spotify wants every listener to get the program from here, so it does not come with the app.
const DOWNLOADS: &str = "https://soloist-builds.spotifycdn.com/";
const MOST_BYTES: usize = 80 * 1024 * 1024;
const DOWNLOAD_PATIENCE_MS: u64 = 180_000;
/// A build works for 90 days, and Spotify makes new ones often.
const FRESH: Duration = Duration::from_secs(30 * 24 * 3600);
/// The exit code of a build that is too old.
const EXPIRED: i32 = 10;

/// Longer than it takes to start and sign in. The web player takes over after that.
const READY_PATIENCE_MS: u64 = 8_000;
const START_PATIENCE_MS: u64 = 9_000;
/// librespot takes a second. When Spotify refuses it a song it goes on trying for much longer.
const LIBRESPOT_PATIENCE_MS: u64 = 4_000;
/// How long the web player is used after that.
const REST: Duration = Duration::from_secs(600);
/// Longer than librespot takes to sign in and find out whether it is given songs.
const CHECK_PATIENCE_MS: u64 = 25_000;
/// How long before its end a song has the next one put in Soloist's queue, which then follows
/// without a gap. Not sooner, as what is in the queue cannot be taken out again.
const QUEUE_BEFORE: i64 = 12_000;
/// Soloist goes on to a song of its own choice when nothing is queued, so it is stopped just before.
const STOP_BEFORE: i64 = 250;
/// A song that followed by itself is stopped again when the app does not want it.
const WANTED_MS: u64 = 1_500;
/// It says that nobody is signed in while it still signs in with what it saved.
const SIGNING_IN_MS: u64 = 5_000;
/// How long Spotify may take to say which device the music went to.
const ELSEWHERE_MS: u64 = 1_500;
/// How long the other device has to take the queue, before it is only given the next song.
const TAKES_QUEUE_MS: i64 = 5_000;
/// How many songs are remembered that Spotify plays another release of.
const MOST_RELEASES: usize = 500;
/// Soloist's own cache of songs, in megabytes. It does not take less than 100.
const CACHE_MB: &str = "100";
/// It is not started again when it breaks down more often than this.
const MOST_RESTARTS: u32 = 3;
const CALM: Duration = Duration::from_secs(600);

/// What the shell does with the program.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum SoloistOrder {
    /// Run `program` with `args`, and `input` on its standard input, until it ends. Answered with a
    /// status of 200 when it ends well, or of 0 and the reason in words.
    Run {
        program: PathBuf,
        args: Vec<String>,
        input: String,
    },
    /// Run it as the player, instead of one that runs already. It writes the port that it listens
    /// to for a `WebSocket` to `ws.port` in `data`. What it says there goes to
    /// [`Client::soloist_said`], and that it ended by itself to [`Client::soloist_lost`].
    Start {
        program: PathBuf,
        args: Vec<String>,
        data: PathBuf,
    },
    /// Start librespot as the player, instead of the one that runs already. What it says and that
    /// it ended go to the same places.
    StartLibrespot(LibrespotStart),
    /// Say something to it.
    Say(String),
    /// Stop it. Done once this returns.
    Stop,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct LibrespotStart {
    pub sign_in: SpotifySignIn,
    /// Where it may keep songs for a while.
    pub cache: PathBuf,
    pub volume: i32,
    /// Songs louder than most are turned down.
    pub is_smart_volume: bool,
}

#[derive(Clone, PartialEq, Eq)]
pub enum SpotifySignIn {
    /// Fresh from Spotify. It lasts an hour.
    Token(String),
    /// What librespot gave to sign in with from then on.
    Saved(String),
}

// These are secrets, and debug text ends up in logs.
impl std::fmt::Debug for SpotifySignIn {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str(match self {
            Self::Token(_) => "Token",
            Self::Saved(_) => "Saved",
        })
    }
}

/// How far it is, for the settings.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum SoloistStatus {
    /// Spotify has none for this computer.
    Unsupported,
    #[default]
    Off,
    /// It has yet to say whether it is signed in.
    Starting,
    /// It waits to be picked in one of Spotify's apps.
    Pairing,
    Ready,
    /// The same, with librespot.
    Librespot,
    /// It does not run, although it should.
    Failed,
    /// Turned off, as Spotify gives librespot no songs with this account.
    Blocked,
}

/// Why it could not be set up. The shell has the words for each.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum SoloistProblem {
    Unsupported,
    /// That is not what a key looks like.
    Key,
    Download,
    /// The program does not run on this computer.
    Run,
    /// The listener, or Spotify, did not approve of librespot.
    Refused,
}

/// How far the approval of librespot is.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum Approval {
    /// The listener has to do something on the page.
    Waiting,
    Approved,
    Refused,
    /// Spotify lets librespot sign in, but gives it no songs with this account.
    Blocked,
}

/// How a song was opened.
pub(super) enum Opening {
    Opened(Loaded),
    /// Another song was picked meanwhile.
    Replaced,
    /// The web player should play it.
    Elsewhere,
}

#[derive(Debug, Clone, Default)]
pub(super) struct Song {
    pub uri: String,
    pub title: String,
    pub artist: String,
    pub album: String,
    pub artwork: Option<String>,
    pub duration: i64,
}

impl Song {
    /// Adds what is known of it from elsewhere. Not every message has everything.
    pub fn fill_from(&mut self, known: Self) {
        for (mine, other) in [
            (&mut self.title, known.title),
            (&mut self.artist, known.artist),
            (&mut self.album, known.album),
        ] {
            if mine.is_empty() {
                *mine = other;
            }
        }
        if self.artwork.is_none() {
            self.artwork = known.artwork;
        }
        if self.duration <= 0 {
            self.duration = known.duration;
        }
    }
}

#[derive(Debug, Clone)]
struct Load {
    uri: String,
    /// What was there before. Spotify can play a song under another id than it was asked for by, so
    /// whatever else comes is taken for it.
    before: String,
    /// Soloist has taken the order. What it says before that is about the song before.
    is_taken: bool,
    /// It was given to another device.
    is_elsewhere: bool,
    answer: Arc<Shared<Option<Result<Song, String>>>>,
}

#[derive(Debug, Clone, Copy)]
struct Anchor {
    position: i64,
    at: Instant,
    is_running: bool,
}

#[derive(Debug, Default)]
pub(super) struct State {
    /// Whether the listener has set it up, once that has been looked up.
    is_on: Option<bool>,
    is_running: bool,
    /// Whether it is signed in, once it has said so.
    ready: Option<Arc<Shared<Option<bool>>>>,
    pub(super) song: Song,
    anchor: Option<Anchor>,
    /// Paused, and not only waiting for the network.
    is_paused: bool,
    load: Option<Load>,
    /// The song that the app wants next.
    next: Option<String>,
    /// The one of those that is in Soloist's queue.
    queued: Option<String>,
    /// Songs in its queue that are not wanted any more.
    unwanted: Vec<String>,
    /// The song it went on to, or is about to, without the app having asked for it yet.
    followed: Option<String>,
    /// The listener has gone on in another of Spotify's apps.
    is_away: bool,
    /// A song from such an app, which the shell is told of once it plays.
    is_foreign: bool,
    /// The one it was told of and has yet to open.
    offered: Option<String>,
    /// Another app says what plays, so nothing is stopped when a song ends.
    is_remote: bool,
    /// The song that the app has open here.
    held: Option<String>,
    /// Another device is the one playing, or none is.
    pub(super) is_inactive: bool,
    /// The volume was changed while another device played, so this one has yet to hear of it.
    is_volume_behind: bool,
    /// Spotify plays another release of a song where the one asked for cannot be. By the address of
    /// what plays, the one that was asked for, which is what the app and its queue know.
    pub(super) asked_as: HashMap<String, String>,
    /// What plays now, when that is another release than the one asked for.
    pub(super) release: Option<String>,
    /// The songs that the app has after the one that plays.
    pub(super) upcoming: Vec<String>,
    /// The listener's other devices.
    pub(super) connect: Connect,
    /// Counts what changes when the song ends.
    turns: u64,
    volume: Option<i32>,
    restarts: u32,
    lost_at: Option<Instant>,
    is_librespot: bool,
    /// What the listener approved of, until librespot has signed in with it.
    token: Option<SpotifySignIn>,
    approving: Option<Approving>,
    is_blocked: bool,
    is_paired: bool,
    /// The web player is used until then.
    rests_until: Option<Instant>,
}

/// An approval on Spotify's page that is going on.
#[derive(Clone)]
struct Approving {
    /// Shows Spotify that whoever has the page's answer is who asked.
    verifier: String,
    state: String,
}

impl std::fmt::Debug for Approving {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str("Approving")
    }
}

#[derive(Debug, Default)]
pub(super) struct Soloist(pub(super) Mutex<State>);

#[derive(Serialize, Deserialize)]
struct Saved {
    is_on: bool,
    #[serde(default)]
    is_librespot: bool,
    /// Whether it was ever picked in one of Spotify's apps.
    #[serde(default)]
    is_paired: bool,
}

/// The id that librespot signs in with, which is that of Spotify's own app.
const LIBRESPOT_ID: &str = "65b708073fc0480ea92a077233ca87bd";
/// Where Spotify's page goes once the listener has decided. It has to be this for that id.
const APPROVED: &str = "http://127.0.0.1:8898/login";

fn url_safe(bytes: &[u8]) -> String {
    encode_base64(bytes)
        .trim_end_matches('=')
        .replace('+', "-")
        .replace('/', "_")
}

/// Nobody can guess it.
fn secret() -> String {
    let mut bytes = [0; 32];
    OsRng.fill_bytes(&mut bytes);
    url_safe(&bytes)
}

fn uri_of(id: &str) -> String {
    playable_uri(id).unwrap_or_else(|| format!("{TRACK_PREFIX}{id}"))
}

/// Windows on ARM runs the program for other processors.
fn download() -> Option<&'static str> {
    match (std::env::consts::OS, std::env::consts::ARCH) {
        ("windows", "x86_64" | "aarch64") => Some("soloist_release_windows_x86_64.zip"),
        ("macos", "aarch64") => Some("soloist_release_osx_arm64.tar.gz"),
        ("linux", "x86_64") => Some("soloist_release_x86_64.tar.gz"),
        ("linux", "aarch64") => Some("soloist_release_arm64.tar.gz"),
        _ => None,
    }
}

const PROGRAM: &str = if cfg!(windows) {
    "soloist.exe"
} else {
    "soloist"
};

pub(super) fn is_key(key: &str) -> bool {
    (1..=4096).contains(&key.len()) && key.bytes().all(|b| b.is_ascii_graphic())
}

fn unpack(archive: &[u8], name: &str) -> Option<Vec<u8>> {
    if name.ends_with(".zip") {
        let mut archive = Archive::open(Cursor::new(archive)).ok()?;
        let index = archive.entries().iter().position(|e| e.name == PROGRAM)?;
        return archive.bytes(index, MOST_BYTES as u64).ok();
    }
    let mut files = Vec::new();
    let source = flate2::read::GzDecoder::new(archive);
    std::io::Read::read_to_end(
        &mut std::io::Read::take(source, 2 * MOST_BYTES as u64),
        &mut files,
    )
    .ok()?;
    from_tar(&files)
}

/// Each file in a tar has its name and length in a block of 512 bytes before it.
fn from_tar(files: &[u8]) -> Option<Vec<u8>> {
    let mut at = 0;
    while let Some(head) = files.get(at..at + 512) {
        let text = |range: std::ops::Range<usize>| {
            let bytes = &head[range];
            let end = bytes.iter().position(|b| *b == 0).unwrap_or(bytes.len());
            String::from_utf8_lossy(&bytes[..end]).trim().to_owned()
        };
        let name = text(0..100);
        if name.is_empty() {
            return None;
        }
        let length = usize::from_str_radix(&text(124..136), 8).ok()?;
        let start = at + 512;
        if name.trim_start_matches("./") == PROGRAM {
            return Some(files.get(start..start.checked_add(length)?)?.to_vec());
        }
        at = start.checked_add(length.checked_next_multiple_of(512)?)?;
    }
    None
}

fn name_of(entity: &Value) -> String {
    let name = entity["decorations"]["identity"]["name"].as_str();
    name.unwrap_or_default().to_owned()
}

fn song_of(entity: &Value) -> Option<Song> {
    let uri = entity["uri"].as_str().filter(|uri| !uri.is_empty())?;
    let more = &entity["decorations"];
    let artists = more["creators"].as_array().into_iter().flatten();
    let artists: Vec<String> = artists
        .map(|creator| name_of(&creator["entity"]))
        .filter(|name| !name.is_empty())
        .collect();
    let covers = more["visual_identity"]["cover"].as_array();
    let cover = |size: &str| covers.into_iter().flatten().find(|c| c["size"] == size);
    let artwork = cover("large")
        .or_else(|| cover("default"))
        .or_else(|| covers.and_then(|covers| covers.first()))
        .and_then(|cover| cover["url"].as_str());
    Some(Song {
        artwork: artwork.map(str::to_owned),
        uri: uri.to_owned(),
        title: name_of(entity),
        artist: artists.join(", "),
        album: name_of(&more["parent"]["entity"]),
        duration: more["playback"]["duration_ms"].as_i64().unwrap_or(0),
    })
}

/// Two releases of a song are hardly ever exactly as long.
const SAME_LENGTH_MS: i64 = 3_000;

impl Song {
    fn is_release_of(&self, other: &Self) -> bool {
        let first = |artists: &str| {
            let first = artists.split(',').next().unwrap_or_default();
            first.trim().to_lowercase()
        };
        !self.title.is_empty()
            && self.title.to_lowercase() == other.title.to_lowercase()
            && first(&self.artist) == first(&other.artist)
            && (self.duration - other.duration).abs() <= SAME_LENGTH_MS
    }
}

impl State {
    /// Notes that `played` is what Spotify plays for `asked`.
    pub(super) fn note_release(&mut self, played: &str, asked: &str) {
        let is_wanted_itself = self.load.as_ref().is_some_and(|load| load.uri == played)
            || self.held.as_deref() == Some(played);
        if played != asked && playable_id(asked).is_some() && !is_wanted_itself {
            if self.asked_as.len() >= MOST_RELEASES {
                self.asked_as.clear();
            }
            self.asked_as.insert(played.to_owned(), asked.to_owned());
        }
    }

    /// The song under the address it was asked for by. The rest stays that of what plays, so that
    /// it is the same here as in Spotify's own apps. `next` is what is known of the one queued.
    fn as_asked(&mut self, mut song: Song, next: Option<&Song>) -> Song {
        let is_asked_for = |load: &Load| load.uri == song.uri;
        if song.uri == self.song.uri
            || self.queued.as_ref() == Some(&song.uri)
            || self.load.as_ref().is_some_and(is_asked_for)
        {
            self.release = None;
            return song;
        }
        if !self.asked_as.contains_key(&song.uri) && self.load.is_none() {
            let same = [Some(&self.song), next].into_iter().flatten();
            let same = same.into_iter().find(|known| song.is_release_of(known));
            if let Some(asked) = same.map(|known| known.uri.clone()) {
                self.note_release(&song.uri, &asked);
            }
        }
        self.release = None;
        if let Some(asked) = self.asked_as.get(&song.uri) {
            self.release = Some(std::mem::replace(&mut song.uri, asked.clone()));
        }
        song
    }

    /// Whether the app's song plays and nothing is about to change that.
    pub(super) fn is_settled(&self) -> bool {
        self.load.is_none()
            && self.followed.is_none()
            && !self.is_away
            && self.held.as_ref() == Some(&self.song.uri)
    }

    /// Spotify has the app's songs after this one, so it goes on to them by itself.
    pub(super) fn on_queue_taken(&mut self) {
        self.queued = self.upcoming.first().cloned();
        self.unwanted.clear();
    }

    fn position(&self, now: Instant) -> i64 {
        let Some(anchor) = self.anchor else { return 0 };
        let gone = now.saturating_duration_since(anchor.at).as_millis();
        let gone = i64::try_from(gone).unwrap_or(0);
        anchor.position + if anchor.is_running { gone } else { 0 }
    }

    pub(super) fn is_playing(&self) -> bool {
        self.anchor.is_some_and(|anchor| anchor.is_running)
    }

    /// What Soloist says is not what plays, and nobody says what does.
    fn is_silent(&self) -> bool {
        self.is_inactive && self.connect.remote.is_none()
    }

    pub(super) fn is_opening_here(&self) -> bool {
        self.load.as_ref().is_some_and(|load| !load.is_elsewhere)
    }

    /// Nothing that was said about a song holds for the program that comes next.
    fn forget(&mut self) -> Option<Load> {
        self.is_running = false;
        self.song = Song::default();
        self.anchor = None;
        self.queued = None;
        self.unwanted.clear();
        self.followed = None;
        self.is_away = false;
        self.is_foreign = false;
        self.offered = None;
        self.is_remote = false;
        self.held = None;
        self.is_inactive = false;
        self.turns += 1;
        self.volume = None;
        self.load.take()
    }
}

impl Client {
    fn soloist_folder(&self) -> PathBuf {
        self.folder.join("Soloist")
    }

    fn soloist_data(&self) -> PathBuf {
        self.soloist_folder().join("data")
    }

    /// Encrypted by the shell.
    fn librespot_sign_in(&self) -> PathBuf {
        self.folder.join("Librespot").join("sign-in.bin")
    }

    fn soloist_program(&self) -> PathBuf {
        self.soloist_folder().join(PROGRAM)
    }

    /// Whether the listener has set it up.
    pub(super) fn has_soloist(&self) -> bool {
        let mut state = lock(&self.soloist.0);
        if let Some(is_on) = state.is_on {
            return is_on;
        }
        let saved = fs::read(self.soloist_folder().join("settings.json"));
        let saved = saved
            .ok()
            .and_then(|json| serde_json::from_slice(&json).ok());
        let saved = saved.filter(|saved: &Saved| saved.is_librespot || download().is_some());
        state.is_librespot = saved.as_ref().is_some_and(|saved| saved.is_librespot);
        state.is_paired = saved.as_ref().is_some_and(|saved| saved.is_paired);
        let is_on = saved.is_some_and(|saved| saved.is_on);
        state.is_on = Some(is_on);
        is_on
    }

    pub fn soloist_status(&self) -> SoloistStatus {
        if !self.has_soloist() {
            return if lock(&self.soloist.0).is_blocked {
                SoloistStatus::Blocked
            } else if download().is_none() {
                SoloistStatus::Unsupported
            } else {
                SoloistStatus::Off
            };
        }
        let state = lock(&self.soloist.0);
        let ready = if state.is_librespot {
            SoloistStatus::Librespot
        } else {
            SoloistStatus::Ready
        };
        match state.ready.as_ref().map(|ready| ready.known().flatten()) {
            _ if state.restarts > MOST_RESTARTS => SoloistStatus::Failed,
            _ if !state.is_running && !state.is_librespot && !state.is_paired => {
                SoloistStatus::Pairing
            }
            // It rests until a Spotify song is about to be played.
            _ if !state.is_running => ready,
            Some(Some(true)) => ready,
            Some(Some(false)) if state.is_librespot => SoloistStatus::Failed,
            Some(Some(false)) => SoloistStatus::Pairing,
            _ => SoloistStatus::Starting,
        }
    }

    /// Gets the program, gives it the listener's key, and starts it. `None` when that went well.
    pub async fn set_up_soloist(self: &Arc<Self>, key: &str) -> Option<SoloistProblem> {
        let key = key.trim();
        if download().is_none() {
            return Some(SoloistProblem::Unsupported);
        }
        if !is_key(key) {
            return Some(SoloistProblem::Key);
        }
        self.stop_soloist();
        if !self.soloist_program().is_file() && !self.get_soloist().await {
            return Some(SoloistProblem::Download);
        }
        // Given this way it is not in the list of what runs on the computer, as arguments are.
        let order = SoloistOrder::Run {
            program: self.soloist_program(),
            args: vec![
                "setup-api-key".into(),
                "--data-dir".into(),
                self.soloist_data().to_string_lossy().into_owned(),
            ],
            input: format!("{key}\n"),
        };
        let done = self.net.ask(|shell, id| shell.soloist_order(id, &order));
        let done = done.await;
        if done.status != 200 {
            let why = String::from_utf8_lossy(&done.body).into_owned();
            self.net.log(format!("Soloist could not be set up: {why}"));
            return Some(SoloistProblem::Run);
        }
        self.forget_librespot();
        self.save_soloist(true, false);
        self.start_soloist();
        None
    }

    /// Spotify's page where the listener approves of librespot. They are signed in there already,
    /// as it is opened in the browser that they signed in with.
    pub fn begin_librespot(&self) -> String {
        let approving = Approving {
            verifier: secret(),
            state: secret(),
        };
        let challenge = url_safe(&Sha256::digest(approving.verifier.as_bytes()));
        let query = url::form_urlencoded::Serializer::new(String::new())
            .append_pair("client_id", LIBRESPOT_ID)
            .append_pair("response_type", "code")
            .append_pair("redirect_uri", APPROVED)
            .append_pair("code_challenge_method", "S256")
            .append_pair("code_challenge", &challenge)
            .append_pair("state", &approving.state)
            .append_pair("scope", "streaming")
            .finish();
        lock(&self.soloist.0).approving = Some(approving);
        format!("https://accounts.spotify.com/authorize?{query}")
    }

    /// Told every address that the page goes to. Starts librespot once it was approved of.
    pub async fn follow_librespot(self: &Arc<Self>, address: &str) -> Approval {
        // Nothing answers there. It is only how Spotify gives its answer.
        let Some(query) = address
            .strip_prefix(APPROVED)
            .and_then(|rest| rest.strip_prefix('?'))
        else {
            return Approval::Waiting;
        };
        let Some(approving) = lock(&self.soloist.0).approving.take() else {
            return Approval::Refused;
        };
        let find = |name: &str| {
            url::form_urlencoded::parse(query.as_bytes())
                .find(|(key, _)| key == name)
                .map(|(_, value)| value.into_owned())
        };
        let code = find("code").filter(|_| find("state") == Some(approving.state));
        let Some(code) = code else {
            self.net.log("librespot was not approved of.");
            return Approval::Refused;
        };
        let form = url::form_urlencoded::Serializer::new(String::new())
            .append_pair("client_id", LIBRESPOT_ID)
            .append_pair("grant_type", "authorization_code")
            .append_pair("code", &code)
            .append_pair("redirect_uri", APPROVED)
            .append_pair("code_verifier", &approving.verifier)
            .finish();
        let request = Request::post(
            "https://accounts.spotify.com/api/token",
            "application/x-www-form-urlencoded",
            form.into_bytes(),
        );
        let response = self.net.send(&request).await;
        let answer: Value = serde_json::from_slice(&response.body).unwrap_or_default();
        let Some(token) = answer["access_token"].as_str() else {
            self.net.log(format!(
                "Spotify gave no sign-in for librespot (status {}).",
                response.status
            ));
            return Approval::Refused;
        };
        self.stop_soloist();
        {
            let mut state = lock(&self.soloist.0);
            state.token = Some(SpotifySignIn::Token(token.to_owned()));
            state.restarts = 0;
        }
        lock(&self.soloist.0).is_blocked = false;
        self.save_soloist(true, true);
        self.start_soloist();
        // Some accounts are refused every song, which had better be known now.
        let ready = lock(&self.soloist.0).ready.clone();
        if let Some(ready) = ready {
            let ready = self.net.within(CHECK_PATIENCE_MS, ready.get()).await;
            if ready.flatten() == Some(false) {
                let is_blocked = lock(&self.soloist.0).is_blocked;
                self.forget_soloist();
                return if is_blocked {
                    Approval::Blocked
                } else {
                    Approval::Refused
                };
            }
        }
        Approval::Approved
    }

    fn librespot_can_sign_in(&self) -> Option<SpotifySignIn> {
        if let Some(token) = lock(&self.soloist.0).token.clone() {
            return Some(token);
        }
        let secret = fs::read(self.librespot_sign_in()).ok()?;
        let plain = self.shell().unprotect(&secret)?;
        String::from_utf8(plain).ok().map(SpotifySignIn::Saved)
    }

    /// Saves what librespot signs in with from now on.
    fn keep_librespot(&self, sign_in: &str) {
        let place = self.librespot_sign_in();
        let kept = self
            .shell()
            .protect(sign_in.as_bytes())
            .is_some_and(|secret| {
                let folder = place.parent().map_or(Ok(()), fs::create_dir_all);
                folder.and_then(|()| fs::write(&place, secret)).is_ok()
            });
        if kept {
            lock(&self.soloist.0).token = None;
        } else {
            self.net.log("librespot's sign-in could not be saved.");
        }
    }

    fn forget_librespot(&self) {
        lock(&self.soloist.0).token = None;
        if let Err(error) = fs::remove_file(self.librespot_sign_in()) {
            if error.kind() != std::io::ErrorKind::NotFound {
                self.net
                    .log(format!("librespot's sign-in could not be deleted: {error}"));
            }
        }
    }

    /// Starts it again to be picked in one of Spotify's apps.
    pub fn retry_soloist(self: &Arc<Self>) {
        if self.has_soloist() {
            lock(&self.soloist.0).restarts = 0;
            self.start_soloist();
        }
    }

    /// Goes back to the web player, and forgets the key and who was signed in.
    pub fn forget_soloist(&self) {
        self.stop_soloist();
        self.save_soloist(false, false);
        self.forget_librespot();
        // The program is kept, as it would only have to be downloaded again.
        if let Err(error) = fs::remove_dir_all(self.soloist_data()) {
            if error.kind() != std::io::ErrorKind::NotFound {
                self.net
                    .log(format!("Soloist's sign-in could not be deleted: {error}"));
            }
        }
    }

    fn save_soloist(&self, is_on: bool, is_librespot: bool) {
        {
            let mut state = lock(&self.soloist.0);
            state.is_on = Some(is_on);
            state.is_librespot = is_librespot;
            // It starts over.
            state.is_paired = false;
        }
        self.write_soloist();
    }

    fn write_soloist(&self) {
        let saved = {
            let state = lock(&self.soloist.0);
            Saved {
                is_on: state.is_on == Some(true),
                is_librespot: state.is_librespot,
                is_paired: state.is_paired,
            }
        };
        let folder = self.soloist_folder();
        let json = serde_json::to_vec(&saved).unwrap_or_default();
        let saved = fs::create_dir_all(&folder)
            .and_then(|()| fs::write(folder.join("settings.json"), json));
        if let Err(error) = saved {
            self.net
                .log(format!("Soloist's settings could not be saved: {error}"));
        }
    }

    /// Downloads the program. The one that is there, if any, is replaced at the next start.
    async fn get_soloist(&self) -> bool {
        let Some(name) = download() else { return false };
        let mut request = Request::get(format!("{DOWNLOADS}{name}")).at_most(MOST_BYTES);
        request.timeout_ms = Some(DOWNLOAD_PATIENCE_MS);
        let Some(archive) = self.net.public(request).await else {
            self.net.log("Soloist could not be downloaded.");
            return false;
        };
        let Some(program) = unpack(&archive, name) else {
            self.net.log("Soloist's download could not be read.");
            return false;
        };
        let new = self.soloist_program().with_extension("new");
        let saved = fs::create_dir_all(self.soloist_folder())
            .and_then(|()| fs::write(&new, program))
            .and_then(|()| allow_running(&new));
        if let Err(error) = saved {
            self.net.log(format!("Soloist could not be saved: {error}"));
            return false;
        }
        lock(&self.soloist.0).is_running || self.take_new_soloist()
    }

    /// False when there is no program afterwards.
    fn take_new_soloist(&self) -> bool {
        let program = self.soloist_program();
        let new = program.with_extension("new");
        if new.is_file() {
            if let Err(error) = fs::rename(&new, &program) {
                self.net
                    .log(format!("The new Soloist could not be used: {error}"));
            }
        }
        program.is_file()
    }

    /// Starts it unless it runs already.
    pub(super) fn start_soloist(self: &Arc<Self>) {
        if !self.has_soloist() || lock(&self.soloist.0).is_running {
            return;
        }
        if lock(&self.soloist.0).is_librespot {
            self.start_librespot();
            return;
        }
        if !self.take_new_soloist() {
            // It was deleted, or is still on its way.
            self.renew_soloist(false);
            return;
        }
        let (volume, is_smart) = self.spotify_sound();
        let data = self.soloist_data();
        let text = |path: PathBuf| path.to_string_lossy().into_owned();
        let args = [
            "--device-name",
            DEVICE_NAME,
            "--integrator-name",
            "RiseMediaPlayer",
            "--ws",
            "127.0.0.1:0",
            "--cache-size",
            CACHE_MB,
            "--volume-normalization",
            if is_smart { "normal" } else { "off" },
            "--initial-volume",
            &volume.to_string(),
            "--data-dir",
            &text(data.clone()),
            "--cache-dir",
            &text(self.cache_folder.join("Soloist")),
        ]
        .map(str::to_owned)
        .to_vec();
        {
            let mut state = lock(&self.soloist.0);
            state.is_running = true;
            state.ready = Some(Shared::empty());
            state.volume = Some(volume);
        }
        let order = SoloistOrder::Start {
            program: self.soloist_program(),
            args,
            data,
        };
        self.shell().soloist_order(0, &order);
        self.open_connect();
        let made = fs::metadata(self.soloist_program()).and_then(|file| file.modified());
        let is_old = made.is_ok_and(|made| {
            SystemTime::now()
                .duration_since(made)
                .is_ok_and(|age| age > FRESH)
        });
        if is_old {
            self.renew_soloist(false);
        }
    }

    fn start_librespot(&self) {
        let sign_in = self.librespot_can_sign_in();
        let (volume, is_smart_volume) = self.spotify_sound();
        let ready = Shared::empty();
        {
            let mut state = lock(&self.soloist.0);
            state.ready = Some(Arc::clone(&ready));
            state.is_running = true;
            state.volume = Some(volume);
        }
        let Some(sign_in) = sign_in else {
            ready.finish(Some(false));
            return;
        };
        let start = LibrespotStart {
            sign_in,
            cache: self.cache_folder.join("Librespot"),
            volume,
            is_smart_volume,
        };
        self.shell()
            .soloist_order(0, &SoloistOrder::StartLibrespot(start));
    }

    /// Downloads a newer build for the next start, or to `start` it now.
    fn renew_soloist(self: &Arc<Self>, start: bool) {
        self.in_background(Provider::Spotify, move |client| async move {
            if client.get_soloist().await && start {
                client.start_soloist();
            }
        });
    }

    pub(super) fn stop_soloist(&self) {
        let load = {
            let mut state = lock(&self.soloist.0);
            if !state.is_running {
                return;
            }
            state.next = None;
            state.forget()
        };
        self.shell().soloist_order(0, &SoloistOrder::Stop);
        self.close_connect();
        if let Some(load) = load {
            load.answer.finish(Some(Err("Soloist was stopped.".into())));
        }
    }

    /// Has the device that plays do something.
    fn tell_soloist(self: &Arc<Self>, command: Value) {
        let remote = lock(&self.soloist.0).connect.remote.clone();
        match remote {
            Some(remote) => self.tell_remote(&remote, &command),
            None => self.tell_here(command),
        }
    }

    fn tell_here(&self, mut command: Value) {
        if lock(&self.soloist.0).is_running {
            command["type"] = json!("command");
            self.shell()
                .soloist_order(0, &SoloistOrder::Say(command.to_string()));
        }
    }

    /// Plays a song from `start_at`, or its beginning.
    pub(super) async fn open_in_soloist(
        self: &Arc<Self>,
        id: &str,
        start_at: Option<i64>,
    ) -> Opening {
        if !self.has_soloist() {
            return Opening::Elsewhere;
        }
        let patience = {
            let state = lock(&self.soloist.0);
            if state.rests_until.is_some_and(|end| Instant::now() < end) {
                return Opening::Elsewhere;
            }
            if state.is_librespot {
                LIBRESPOT_PATIENCE_MS
            } else {
                START_PATIENCE_MS
            }
        };
        self.start_soloist();
        let began = Instant::now();
        let uri = uri_of(id);
        let answer = Shared::empty();
        let (ready, before) = {
            let mut state = lock(&self.soloist.0);
            let load = Load {
                uri: uri.clone(),
                before: state.song.uri.clone(),
                is_taken: false,
                is_elsewhere: state.connect.remote.is_some(),
                answer: Arc::clone(&answer),
            };
            state.turns += 1;
            state.next = None;
            (state.ready.clone(), state.load.replace(load))
        };
        // Only the song that was picked last is wanted.
        if let Some(before) = before {
            before.answer.finish(None);
        }
        let Some(ready) = ready else {
            return self.leave_soloist(&answer, "It did not start.");
        };
        // One that is not signed in yet will not be before the listener does something.
        let ready = self.net.within(READY_PATIENCE_MS, ready.get()).await;
        if ready.flatten() != Some(true) {
            return self.leave_soloist(&answer, "It is not signed in.");
        }
        let commands = {
            let mut state = lock(&self.soloist.0);
            let state = &mut *state;
            let is_mine = |load: &&mut Load| Arc::ptr_eq(&load.answer, &answer);
            if state.load.as_mut().filter(is_mine).is_none() {
                return Opening::Replaced;
            }
            // It is wanted itself now, whatever it stood in for.
            state.asked_as.remove(&uri);
            let is_offered = state.offered.take().as_ref() == Some(&uri) && state.song.uri == uri;
            state.is_foreign = false;
            let is_heard_elsewhere = state.connect.remote.is_some() && state.is_playing();
            // What another app put on goes on from where it is.
            let followed = state.followed.as_ref() == Some(&uri);
            let is_playing = state.is_playing();
            let has_song = state.queued.is_none() && state.song.uri == uri;
            let Some(load) = state.load.as_mut() else {
                return Opening::Replaced;
            };
            if start_at.is_none() && is_offered {
                load.is_taken = true;
                load.before = String::new();
                state.is_away = false;
                if is_heard_elsewhere {
                    Vec::new()
                } else {
                    vec![json!({ "command": "play" })]
                }
            // It may have gone on to the song by itself, which then only has to be let go on.
            } else if start_at.is_none() && followed {
                load.is_taken = true;
                load.before = String::new();
                if has_song && is_playing {
                    Vec::new()
                } else {
                    vec![json!({ "command": "play" })]
                }
            } else {
                load.is_elsewhere = state.connect.keeps_remote(is_playing);
                if !load.is_elsewhere {
                    state.connect.remote = None;
                    state.is_inactive = false;
                }
                state.is_away = false;
                state.is_remote = false;
                state.followed = None;
                let queued = state.queued.take();
                state.unwanted.extend(queued);
                vec![
                    json!({ "command": "set_shuffle", "enabled": false }),
                    json!({ "command": "set_repeat_track", "enabled": false }),
                    json!({ "command": "set_repeat_context", "enabled": false }),
                    json!({ "command": "play", "uri": uri }),
                ]
            }
        };
        for command in commands {
            self.tell_soloist(command);
        }
        self.finish_soloist_load();
        let Some(loaded) = self.net.within(patience, answer.get()).await else {
            if lock(&self.soloist.0).connect.remote.is_none() {
                self.tell_soloist(json!({ "command": "pause" }));
            }
            self.rest_librespot();
            return self.leave_soloist(&answer, "It took too long to start the song.");
        };
        match loaded {
            None => Opening::Replaced,
            Some(Err(why)) => self.leave_soloist(&answer, &why),
            Some(Ok(song)) => {
                self.net.log(format!(
                    "Soloist started a {} s track in {} ms.",
                    song.duration / 1000,
                    began.elapsed().as_millis()
                ));
                if let Some(at) = start_at {
                    self.seek_soloist(at);
                }
                Opening::Opened(Loaded::song(
                    song.title,
                    song.artist,
                    song.album,
                    song.duration,
                ))
            }
        }
    }

    /// The next songs would be waited for in vain as well.
    fn rest_librespot(&self) {
        let mut state = lock(&self.soloist.0);
        if state.is_librespot {
            state.rests_until = Some(Instant::now() + REST);
        }
    }

    fn leave_soloist(
        &self,
        answer: &Arc<Shared<Option<Result<Song, String>>>>,
        why: &str,
    ) -> Opening {
        let mut state = lock(&self.soloist.0);
        let is_mine = state
            .load
            .as_ref()
            .is_some_and(|load| Arc::ptr_eq(&load.answer, answer));
        if is_mine {
            state.load = None;
        } else if state.load.is_some() {
            return Opening::Replaced;
        }
        drop(state);
        self.net.log(format!(
            "Soloist did not play the song: {why} The web player is used."
        ));
        Opening::Elsewhere
    }

    /// The song that was asked for can be heard.
    fn finish_soloist_load(self: &Arc<Self>) {
        let done = {
            let mut state = lock(&self.soloist.0);
            let is_there = state.load.as_ref().is_some_and(|load| {
                // The same song again can still be where it was before.
                let is_again = load.uri == load.before && state.position(Instant::now()) > 3_000;
                let is_it = state.song.uri == load.uri || state.song.uri != load.before;
                load.is_taken && is_it && !is_again
            });
            if !is_there
                || !state.is_playing()
                || state.queued.is_some() && state.followed.is_some()
            {
                return;
            }
            state.followed = None;
            state.is_away = false;
            // Only what was asked for can have started, though it may be another release of it.
            let asked = state.load.as_ref().map(|load| load.uri.clone());
            if let Some(asked) = asked.filter(|asked| *asked != state.song.uri) {
                let played = std::mem::replace(&mut state.song.uri, asked.clone());
                state.note_release(&played, &asked);
                state.release = Some(played);
            }
            state.held = Some(state.song.uri.clone());
            state.turns += 1;
            let song = state.song.clone();
            let position = state.position(Instant::now());
            state.load.take().map(|load| (load, song, position))
        };
        if let Some((load, song, position)) = done {
            self.spotify_opened(song.duration, position);
            self.tell_release();
            self.send_spotify_queue();
            load.answer.finish(Some(Ok(song)));
        }
    }

    /// Whether what comes next is up to the app that put the song on, and not to this one.
    pub fn follows_other_app(&self) -> bool {
        let state = lock(&self.soloist.0);
        state.is_remote && state.held.is_some() && state.next.is_none()
    }

    /// Goes on to the next song of what the other app put on.
    pub(super) fn skip_in_soloist(self: &Arc<Self>) {
        self.tell_soloist(json!({ "command": "skip_next" }));
    }

    /// Has the song follow the one that plays now without a gap.
    pub(super) fn prepare_in_soloist(self: &Arc<Self>, id: &str) {
        {
            let mut state = lock(&self.soloist.0);
            let uri = uri_of(id);
            // The same song again could not be told from the one that ended.
            state.next = (uri != state.song.uri).then_some(uri);
            if state.next == state.queued {
                return;
            }
            // Soloist sees to this itself, for what is in its queue.
            let soon = state.next.clone().filter(|_| state.is_librespot);
            drop(state);
            if let Some(uri) = soon {
                self.tell_soloist(json!({ "command": "prefetch", "uri": uri }));
            }
        }
        self.time_soloist();
    }

    /// Waits for what has to be done before the song ends.
    fn time_soloist(self: &Arc<Self>) {
        let (turn, wait) = {
            let mut state = lock(&self.soloist.0);
            state.turns += 1;
            let is_mine = state.load.is_none() && state.followed.is_none() && !state.is_away;
            if !is_mine || !state.is_playing() || state.song.duration <= 0 {
                return;
            }
            let left = state.song.duration - state.position(Instant::now());
            let before = match (&state.next, &state.queued) {
                (Some(next), Some(queued)) if next == queued => return,
                // Next can be pressed on the other device at any time, and is to give this one.
                // By then it has the whole queue, if it takes that.
                (Some(_), _) if state.connect.remote.is_some() => left - TAKES_QUEUE_MS,
                (Some(_), _) => QUEUE_BEFORE,
                (None, _) => STOP_BEFORE,
            };
            (state.turns, u64::try_from(left - before).unwrap_or(0))
        };
        self.in_background(Provider::Spotify, move |client| async move {
            client.net.pause(wait).await;
            client.end_soloist_song(turn);
        });
    }

    /// The other device was given a song.
    pub(super) fn on_remote_play(self: &Arc<Self>, uri: &str, is_done: bool) {
        {
            let mut state = lock(&self.soloist.0);
            let is_mine = |load: &&mut Load| load.uri == uri && load.is_elsewhere;
            let Some(load) = state.load.as_mut().filter(is_mine) else {
                return;
            };
            if is_done {
                load.is_taken = true;
            } else {
                // It is asleep, or gone. The song is still wanted, so it plays here.
                load.is_elsewhere = false;
                state.connect.remote = None;
                state.connect.is_picked = false;
                state.is_inactive = false;
            }
        }
        if is_done {
            self.finish_soloist_load();
        } else {
            self.net
                .log("The other Spotify device did not take the song. It plays here.");
            self.tell_here(json!({ "command": "play", "uri": uri }));
        }
    }

    fn end_soloist_song(self: &Arc<Self>, turn: u64) {
        let next = {
            let mut state = lock(&self.soloist.0);
            // What another app put on is followed by what that app says.
            if state.turns != turn || state.is_remote && state.next.is_none() {
                return;
            }
            if state.next.is_some() && state.next == state.queued {
                return;
            }
            let next = state.next.clone();
            if let Some(next) = &next {
                let queued = state.queued.replace(next.clone());
                state.unwanted.extend(queued);
            } else {
                state.anchor = None;
            }
            next
        };
        if let Some(uri) = next {
            self.tell_soloist(json!({ "command": "add_to_queue", "uri": uri }));
        } else {
            self.tell_soloist(json!({ "command": "pause" }));
            self.on_ended(Provider::Spotify);
        }
    }

    pub(super) fn toggle_soloist(self: &Arc<Self>, play: bool) {
        // Playing it here again takes it back from the other app.
        let back = {
            let mut state = lock(&self.soloist.0);
            (play && std::mem::take(&mut state.is_away)).then(|| state.position(Instant::now()))
        };
        if let Some(at) = back {
            self.reopen_spotify(at);
            return;
        }
        self.tell_soloist(json!({ "command": if play { "play" } else { "pause" } }));
    }

    pub(super) fn seek_soloist(self: &Arc<Self>, position: i64) {
        self.tell_soloist(json!({ "command": "seek", "position_ms": position.max(0) }));
        {
            let mut state = lock(&self.soloist.0);
            let is_running = state.is_playing();
            state.anchor = Some(Anchor {
                position,
                at: Instant::now(),
                is_running,
            });
        }
        self.time_soloist();
    }

    pub(super) fn set_soloist_volume(self: &Arc<Self>, volume: i32) {
        let is_new = {
            let mut state = lock(&self.soloist.0);
            let is_new = state.is_running && state.volume.replace(volume) != Some(volume);
            let is_elsewhere = state.connect.remote.is_some();
            // The other device has a volume of its own.
            state.is_volume_behind |= is_new && is_elsewhere;
            is_new && !is_elsewhere
        };
        if is_new {
            self.tell_here(json!({ "command": "set_volume", "volume": volume }));
        }
    }

    /// The app has no song in it any more.
    pub(super) fn quiet_soloist(self: &Arc<Self>) {
        let (is_heard, load) = {
            let mut state = lock(&self.soloist.0);
            state.turns += 1;
            state.next = None;
            state.held = None;
            // A song that has just followed may be the one that is opened next. One that
            // plays on another device is left alone.
            let is_heard = state.followed.is_none()
                && state.offered.is_none()
                && !state.is_inactive
                && state.is_playing();
            (is_heard || state.load.is_some(), state.load.take())
        };
        if is_heard {
            self.tell_soloist(json!({ "command": "pause" }));
        }
        if let Some(load) = load {
            load.answer.finish(None);
        }
    }

    // What it says.

    pub fn soloist_said(self: &Arc<Self>, message: &Value) {
        let status = message["status"].as_str();
        match message["type"].as_str().unwrap_or_default() {
            // Trying again would not help.
            "auth_state" if message["is_refused"] == true => {
                let is_blocked = message["is_blocked"] == true;
                self.net.log(if is_blocked {
                    "Spotify gives librespot no songs with this account."
                } else {
                    "Spotify does not accept librespot's sign-in."
                });
                let ready = {
                    let mut state = lock(&self.soloist.0);
                    state.is_blocked = is_blocked;
                    state.ready.clone()
                };
                if let Some(ready) = ready {
                    ready.finish(Some(false));
                }
                // The next start would only find out the same, while a song waits for it.
                if is_blocked {
                    self.forget_soloist();
                }
            }
            "auth_state" => {
                self.on_soloist_login(message["logged_in"] == true);
            }
            "signed_in" => self.keep_librespot(message["saved"].as_str().unwrap_or_default()),
            "play_failed" => {
                let why = message["message"].as_str().unwrap_or("no reason given");
                if message["is_refused"] == true {
                    self.rest_librespot();
                }
                let load = lock(&self.soloist.0).load.take();
                match load {
                    Some(load) => load.answer.finish(Some(Err(why.to_owned()))),
                    None => self.net.log(format!("The song stopped: {why}")),
                }
            }
            "device_changed" => self.on_soloist_device(message["is_active"] != false),
            "playback_state" => {
                self.on_soloist_login(true);
                if let Some(is_active) = message["is_active"].as_bool() {
                    self.on_soloist_device(is_active);
                }
                if lock(&self.soloist.0).connect.remote.is_some() {
                    return;
                }
                if let Some(song) = song_of(&message["item"]) {
                    self.on_soloist_song(song);
                }
                self.on_soloist_position(&message["position"], status);
            }
            // Another device plays, which tells of itself.
            "track_changed" | "playback_changed" | "position_sync"
                if lock(&self.soloist.0).connect.remote.is_some() => {}
            "track_changed" => {
                if let Some(song) = song_of(&message["item"]) {
                    self.on_soloist_song(song);
                }
            }
            "playback_changed" => self.on_soloist_position(&Value::Null, status),
            "position_sync" => self.on_soloist_position(&message["position"], None),
            "command_result" if message["command"] == "play" => {
                if let Some(load) = lock(&self.soloist.0).load.as_mut() {
                    load.is_taken |= !load.is_elsewhere;
                }
                // It says nothing about a song that plays already.
                self.tell_here(json!({ "command": "get_state" }));
            }
            "error" => {
                let why = message["message"].as_str().unwrap_or("no reason given");
                self.net.log(format!("Soloist refused an order: {why}"));
                if why.contains("authentication") {
                    self.on_soloist_login(false);
                }
            }
            _ => {}
        }
    }

    /// Spotify is only used with a player that is set up, where Spotify has one.
    pub fn keep_set_up(self: &Arc<Self>) {
        if download().is_none() || !self.has_signed_in(Provider::Spotify) {
            return;
        }
        let is_set_up = self.has_soloist() && {
            let state = lock(&self.soloist.0);
            state.is_paired || state.is_librespot
        };
        if !is_set_up {
            self.sign_out(Provider::Spotify);
        }
    }

    fn on_soloist_login(self: &Arc<Self>, is_signed_in: bool) {
        let is_new = is_signed_in && {
            let mut state = lock(&self.soloist.0);
            !state.is_librespot && !std::mem::replace(&mut state.is_paired, true)
        };
        if is_new {
            self.write_soloist();
        }
        let ready = {
            let mut state = lock(&self.soloist.0);
            let known = state.ready.as_ref().and_then(|ready| ready.known());
            if known.flatten() == Some(is_signed_in) {
                return;
            }
            if known.is_some() || state.ready.is_none() {
                state.ready = Some(Shared::empty());
            }
            if is_signed_in {
                state.restarts = 0;
            }
            state.ready.clone()
        };
        let Some(ready) = ready else { return };
        if is_signed_in {
            self.net.log("Soloist is signed in.");
            ready.finish(Some(true));
            return;
        }
        self.in_background(Provider::Spotify, move |client| async move {
            client.net.pause(SIGNING_IN_MS).await;
            if ready.known().is_none() {
                client
                    .net
                    .log("Soloist waits to be picked in one of Spotify's apps.");
                ready.finish(Some(false));
            }
        });
    }

    pub(super) fn on_soloist_song(self: &Arc<Self>, song: Song) {
        let next = lock(&self.soloist.0).queued.clone();
        let next = next.and_then(|uri| {
            let known = self.track_details(&uri)?;
            Some(Song {
                uri,
                title: known.title,
                artist: known.artist,
                duration: known.duration,
                ..Song::default()
            })
        });
        let song = lock(&self.soloist.0).as_asked(song, next.as_ref());
        enum Then {
            Go,
            Skip,
            Ended,
            Taken,
        }
        let then = {
            let mut state = lock(&self.soloist.0);
            if state.song.uri == song.uri {
                // More of it can be known by now, or less.
                let known = std::mem::replace(&mut state.song, song);
                state.song.fill_from(known);
                drop(state);
                self.tell_release();
                return;
            }
            let left = state.song.duration - state.position(Instant::now());
            let uri = song.uri.clone();
            let had_song = !std::mem::replace(&mut state.song, song).uri.is_empty();
            state.anchor = Some(Anchor {
                position: 0,
                at: Instant::now(),
                is_running: state.is_playing(),
            });
            let place = state.unwanted.iter().position(|old| *old == uri);
            let is_unwanted = place.is_some() && state.queued.as_ref() != Some(&uri);
            if let Some(place) = place {
                state.unwanted.remove(place);
            }
            let is_asked_for = state.load.as_ref().is_some_and(|load| load.uri == uri);
            if is_unwanted && !is_asked_for {
                // The one that is wanted comes after it.
                if state.followed.is_none() {
                    state.followed = state.queued.clone();
                }
                Then::Skip
            } else if state.followed.is_some() {
                state.queued = None;
                Then::Go
            } else if state.load.is_some() {
                Then::Go
            } else if state.is_silent() {
                // Shown once it is played here.
                state.is_away = true;
                state.is_foreign = true;
                Then::Go
            } else if state.connect.remote.is_some()
                && state.held.is_some()
                && state.queued.as_ref() != Some(&uri)
            {
                // Picked on the device that plays, however far the last one was.
                state.is_away = true;
                state.is_foreign = true;
                Then::Taken
            } else if state.held.is_none()
                || !had_song
                || state.is_remote && state.queued.as_ref() != Some(&uri)
            {
                state.is_foreign = true;
                Then::Go
            // Another one so early was picked in one of Spotify's apps.
            } else if let Some(queued) = state
                .queued
                .take_if(|queued| *queued == uri || left < 3_000)
            {
                state.next = None;
                state.followed = Some(queued);
                Then::Ended
            } else if left < 3_000 {
                // Its own choice, which is stopped again.
                state.followed = Some(uri);
                Then::Ended
            } else {
                state.is_away = true;
                state.is_foreign = true;
                Then::Taken
            }
        };
        match then {
            Then::Go => self.finish_soloist_load(),
            Then::Skip => {
                self.tell_soloist(json!({ "command": "skip_next" }));
                self.leave_unless_wanted();
                self.on_ended(Provider::Spotify);
            }
            Then::Ended => {
                self.leave_unless_wanted();
                self.on_ended(Provider::Spotify);
            }
            // The listener plays something else on this computer from another app.
            Then::Taken => self.spotify_stands(),
        }
    }

    /// Has the app show the release that plays, as Spotify's own apps do.
    pub(super) fn tell_release(&self) {
        let (song, is_open) = {
            let state = lock(&self.soloist.0);
            if state.release.is_none() || state.song.title.is_empty() {
                return;
            }
            let is_open = state.held.as_ref() == Some(&state.song.uri);
            (state.song.clone(), is_open)
        };
        let Some(cover) = song.artwork else { return };
        let mut details = self.track_details(&song.uri).unwrap_or_default();
        // The same picture has other names in other sizes, which only differ at the start.
        let picture = |url: &str| url[url.len().saturating_sub(24)..].to_owned();
        let is_same_cover = details
            .artwork_url
            .as_deref()
            .is_some_and(|known| picture(known) == picture(&cover));
        if is_same_cover && (song.album.is_empty() || details.album == song.album) {
            return;
        }
        details.title = song.title;
        details.artist = song.artist;
        if !song.album.is_empty() {
            details.album = song.album;
        }
        details.artwork_url = Some(cover);
        details.duration = song.duration;
        self.set_track_details(&song.uri, details.clone());
        if is_open {
            let song = NowPlaying {
                path: song.uri,
                title: details.title,
                artist: details.artist,
                album: details.album,
                artwork_url: details.artwork_url,
            };
            self.shell()
                .player_event(Provider::Spotify, &PlayerEvent::NowPlaying { song });
        }
    }

    fn leave_unless_wanted(self: &Arc<Self>) {
        self.in_background(Provider::Spotify, |client| async move {
            client.net.pause(WANTED_MS).await;
            let is_unwanted = {
                let mut state = lock(&client.soloist.0);
                state.load.is_none() && state.followed.take().is_some()
            };
            if is_unwanted {
                client.tell_soloist(json!({ "command": "pause" }));
            }
        });
    }

    /// Whether this computer is the one that plays, as far as Spotify's other apps go.
    pub(super) fn on_soloist_device(self: &Arc<Self>, is_active: bool) {
        let (was_inactive, has_connect, volume) = {
            let mut state = lock(&self.soloist.0);
            let was_inactive = std::mem::replace(&mut state.is_inactive, !is_active);
            let mut volume = None;
            if is_active {
                state.connect.remote = None;
                state.connect.is_picked = false;
                let is_behind = std::mem::take(&mut state.is_volume_behind);
                volume = state.volume.filter(|_| is_behind);
            }
            (was_inactive, state.connect.is_open(), volume)
        };
        if is_active == !was_inactive {
            return;
        }
        if is_active {
            if let Some(volume) = volume {
                self.tell_here(json!({ "command": "set_volume", "volume": volume }));
            }
            // Where it is by now, so that the app shows the same.
            self.tell_here(json!({ "command": "get_state" }));
        } else if has_connect {
            // Spotify says which device has it a moment later, and the app then shows that one.
            self.in_background(Provider::Spotify, |client| async move {
                client.net.pause(ELSEWHERE_MS).await;
                if lock(&client.soloist.0).is_silent() {
                    client.on_soloist_away();
                }
            });
        } else {
            self.on_soloist_away();
        }
    }

    pub(super) fn on_soloist_away(&self) {
        let was_here = {
            let mut state = lock(&self.soloist.0);
            // It says so as it starts, too. It may have paused just before it says so.
            let was_here = state.load.is_none()
                && !state.is_away
                && (state.held.is_some() || state.is_playing());
            if was_here {
                let position = state.position(Instant::now());
                state.is_away = true;
                state.turns += 1;
                state.anchor = Some(Anchor {
                    position,
                    at: Instant::now(),
                    is_running: false,
                });
            }
            was_here
        };
        if was_here {
            self.spotify_stands();
        }
    }

    pub(super) fn on_soloist_position(self: &Arc<Self>, position: &Value, status: Option<&str>) {
        let report = {
            let mut state = lock(&self.soloist.0);
            let now = Instant::now();
            let place = position["position_ms"].as_i64();
            let runs = position["speed"].as_f64().map(|speed| speed > 0.0);
            if let Some(status) = status {
                state.is_paused = matches!(status, "paused" | "idle");
            }
            let says = status.map(|status| status == "playing");
            let is_running = says.or(runs).unwrap_or(state.is_playing()) && !state.is_paused;
            // It says when that was, by a clock that need not be this computer's.
            let age = position["timestamp_ms"]
                .as_i64()
                .map_or(0, |at| now_ms() - at);
            let age = if is_running && (0..2_000).contains(&age) {
                age
            } else {
                0
            };
            let position = place.map_or_else(|| state.position(now), |place| place + age);
            state.anchor = Some(Anchor {
                position,
                at: now,
                is_running,
            });
            let is_here = !state.is_silent() && state.load.is_none();
            // The song that the app has open is played here again.
            if is_here && state.is_away && state.held.as_ref() == Some(&state.song.uri) {
                state.is_away = false;
                state.is_foreign = false;
                state.turns += 1;
            }
            if is_here && state.is_foreign && is_running {
                state.is_foreign = false;
                if playable_id(&state.song.uri).is_some() {
                    state.is_remote = true;
                    state.turns += 1;
                    state.offered = Some(state.song.uri.clone());
                    let song = NowPlaying {
                        path: state.song.uri.clone(),
                        title: state.song.title.clone(),
                        artist: state.song.artist.clone(),
                        album: state.song.album.clone(),
                        artwork_url: state.song.artwork.clone(),
                    };
                    let details = TrackDetails {
                        title: song.title.clone(),
                        artist: song.artist.clone(),
                        album: song.album.clone(),
                        artwork_url: song.artwork_url.clone(),
                        duration: state.song.duration,
                        ..TrackDetails::default()
                    };
                    let is_elsewhere = state.connect.remote.is_some();
                    drop(state);
                    // The app looks the cover up by the song's path.
                    if details.artwork_url.is_some() {
                        self.set_track_details(&song.path, details);
                    }
                    self.shell().player_event(
                        Provider::Spotify,
                        &PlayerEvent::Remote { song, is_elsewhere },
                    );
                    return;
                }
            }
            let is_open = is_here && state.followed.is_none() && !state.is_away;
            let is_stuck = !is_running && !state.is_paused;
            is_open.then_some((position, state.song.duration, is_running, is_stuck))
        };
        if let Some((position, duration, is_playing, is_stuck)) = report {
            if is_stuck {
                self.hold_spotify(position);
            } else {
                self.report_spotify(position, duration, is_playing);
            }
            self.time_soloist();
        } else {
            self.finish_soloist_load();
        }
    }

    /// The program ended by itself, with this exit code if there is one.
    pub fn soloist_lost(self: &Arc<Self>, code: Option<i32>) {
        let (load, was_playing, at, is_worth_it) = {
            let mut state = lock(&self.soloist.0);
            if !state.is_running {
                return;
            }
            let was_playing = state.is_playing() && !state.is_away && state.load.is_none();
            let at = state.position(Instant::now());
            if state.lost_at.is_some_and(|last| last.elapsed() > CALM) {
                state.restarts = 0;
            }
            state.lost_at = Some(Instant::now());
            state.restarts += 1;
            let is_worth_it = state.restarts <= MOST_RESTARTS;
            (state.forget(), was_playing, at, is_worth_it)
        };
        self.net.log(format!(
            "Soloist ended by itself, with {}.",
            code.map_or("no exit code".into(), |code| format!("exit code {code}"))
        ));
        if code == Some(EXPIRED) {
            self.renew_soloist(true);
        } else if is_worth_it {
            self.start_soloist();
        }
        if let Some(load) = load {
            load.answer.finish(Some(Err("It ended by itself.".into())));
        }
        if was_playing {
            // The web player goes on with it when Soloist does not come back.
            self.reopen_spotify(at);
        }
    }
}

#[cfg(unix)]
fn allow_running(program: &std::path::Path) -> std::io::Result<()> {
    use std::os::unix::fs::PermissionsExt;
    fs::set_permissions(program, fs::Permissions::from_mode(0o755))
}

#[cfg(not(unix))]
#[allow(clippy::unnecessary_wraps)] // As on the other systems.
fn allow_running(_: &std::path::Path) -> std::io::Result<()> {
    Ok(())
}
