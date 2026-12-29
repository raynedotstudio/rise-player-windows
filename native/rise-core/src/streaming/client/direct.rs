//! Apple Music songs played without a browser: Windows' own licensed player gets the songs as Apple
//! sends them, still encrypted, with a license Apple gives for each. It takes a small part of the
//! memory of the web player. The web player is used for what this one cannot do, such as stations
//! and other speeds, and takes over whenever this one does not work.
//!
//! The shell has the system's player; what it plays, and all that is asked of Apple, is decided here.

use std::pin::pin;
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

use serde_json::{json, Value};

use super::net::Request;
use super::sessions::Session;
use super::soloist::Opening;
use super::web_player::{works_on_light_page, Loaded};
use super::{now_ms, random_seed, Client};
use crate::streaming::apple::plays::{self, Happened, Listener, Moment, Play};
use crate::streaming::apple::song::{
    challenge_of, parse_offer, parse_playlist, protection_data, Offer, Part, Playlist, SoundFormat,
    SoundPiece,
};
use crate::streaming::model::Provider;
use crate::tasks::{both, lock, Shared};
use crate::text::decode_base64;

const APPLE: Provider = Provider::AppleMusic;
const PLAYBACK: &str = "https://play.itunes.apple.com/WebObjects/MZPlay.woa/wa/webPlayback";
/// Longer than a slow start takes. The web player takes over after that.
const PATIENCE_MS: u64 = 9_000;
/// How much longer to wait when all that is left is up to Windows. It now and then takes several
/// seconds to get ready for protected sound, which it would for the web player too.
const WINDOWS_PATIENCE_MS: u64 = 15_000;
const PLAY: &str = "Windows to play it";
const TRIES: usize = 2;
/// How many songs in a row fail before the web player is used for a while, and for how long.
const MOST_FAILURES: u32 = 2;
const OFF_FOR: Duration = Duration::from_secs(30 * 60);
/// The addresses in an offer stop working after a while.
const FRESH: Duration = Duration::from_secs(10 * 60);
/// How long to wait before a piece of a playing song is asked for again.
const PIECE_PAUSES_MS: [u64; 4] = [500, 2_000, 5_000, 10_000];
const REPORT_PAUSES_MS: [u64; 2] = [5_000, 30_000];
/// Far more than ten seconds of sound, which is what a piece has.
const MOST_BYTES: usize = 16 * 1024 * 1024;

/// What the shell has the system's player do.
#[derive(Clone, PartialEq, Eq)]
pub enum DirectOrder {
    /// A song may be played soon. This takes no memory, and the player need not be open.
    Ready,
    /// Play this song instead of the one before.
    Open(Box<DirectSong>),
    /// The license that the last challenge asked for.
    License {
        song: u64,
        license: Vec<u8>,
    },
    /// A piece that was needed.
    Piece {
        song: u64,
        index: usize,
        piece: Arc<SoundPiece>,
    },
    Play,
    Pause,
    /// In milliseconds.
    Seek(i64),
    /// In millionths of full volume.
    Volume(u32),
    /// How long songs fade in and out, in seconds; 0 for not at all.
    Crossfade(u32),
    /// Let go of the song.
    Stop,
    /// Let go of the player and its memory.
    Close,
}

// Licenses are the listener's own, and debug text ends up in logs.
impl std::fmt::Debug for DirectOrder {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            Self::Ready => f.write_str("Ready"),
            Self::Open(song) => write!(f, "Open({})", song.number),
            Self::License { song, .. } => write!(f, "License({song})"),
            Self::Piece { song, index, .. } => write!(f, "Piece({song}, {index})"),
            Self::Play => f.write_str("Play"),
            Self::Pause => f.write_str("Pause"),
            Self::Seek(position) => write!(f, "Seek({position})"),
            Self::Volume(volume) => write!(f, "Volume({volume})"),
            Self::Crossfade(seconds) => write!(f, "Crossfade({seconds})"),
            Self::Stop => f.write_str("Stop"),
            Self::Close => f.write_str("Close"),
        }
    }
}

/// A song for the system's player. It starts to play as soon as it can.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct DirectSong {
    /// What is said of the song has this number, so that one song is told from the next.
    pub number: u64,
    pub key_id: [u8; 16],
    /// What the system's protection makes its request for a license from.
    pub protection: Vec<u8>,
    pub format: SoundFormat,
    /// Where each piece starts, in units of 100 ns.
    pub starts: Vec<i64>,
    /// In milliseconds, as is `start_at`.
    pub duration: i64,
    pub start_at: i64,
    /// The piece `start_at` is in, by its index.
    pub first: usize,
    pub piece: Arc<SoundPiece>,
    pub volume: u32,
    pub crossfade: u32,
}

/// What the shell hears from the system's player about a song.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum DirectEvent {
    /// The system's request for a license.
    Challenge(Vec<u8>),
    /// The piece with this index is needed soon. It is asked for once.
    Need(usize),
    /// The song can be heard.
    Started,
    /// Where it is, in milliseconds. Said a few times a second while it is heard.
    At(i64),
    /// The sound has run out, and waits for more.
    Waiting(i64),
    Ended,
    Failed(String),
}

/// What is known of a song before it is played.
#[derive(Debug)]
struct About {
    id: String,
    offer: Offer,
    playlist: Playlist,
    format: SoundFormat,
}

/// The song with its first piece, by index. The reason in words when it cannot be had.
type Gathered = Result<(Arc<About>, usize, Arc<SoundPiece>), String>;

/// How an attempt to start a song went: `None` when another was picked meanwhile.
type Answer = Option<Result<(), String>>;

#[derive(Debug)]
struct Song {
    number: u64,
    about: Arc<About>,
    answer: Arc<Shared<Answer>>,
    began: Instant,
    start_at: i64,
    /// Whether it goes on after its player was closed or lost, and is not a new play.
    is_resumed: bool,
    /// What it waits for before it can be heard.
    waits_for: &'static str,
    /// When each of the steps before that was done, in milliseconds.
    steps: Vec<u128>,
    has_started: bool,
    is_over: bool,
    /// Whether the listener wants to hear it, as opposed to paused.
    is_wanted: bool,
    play: Play,
}

#[derive(Debug)]
struct Prepared {
    id: String,
    at: Instant,
    gathered: Arc<Shared<Option<Gathered>>>,
}

#[derive(Debug)]
struct State {
    /// Whether the shell has a player open.
    is_open: bool,
    last_number: u64,
    /// Counts the songs that were picked, and the times one was stopped.
    turns: u64,
    song: Option<Song>,
    prepared: Option<Prepared>,
    failures: u32,
    off_until: Option<Instant>,
    /// The song that broke down while it played. When it does so again, the web player gets it.
    broken: Option<String>,
    refused: Option<String>,
}

#[derive(Debug)]
pub(super) struct Direct(Mutex<State>);

impl Default for Direct {
    fn default() -> Self {
        Self(Mutex::new(State {
            is_open: false,
            last_number: 0,
            turns: 0,
            song: None,
            prepared: None,
            failures: 0,
            off_until: None,
            broken: None,
            refused: None,
        }))
    }
}

impl State {
    /// The song that this was said of, unless it is gone.
    fn song(&mut self, number: u64) -> Option<&mut Song> {
        self.song.as_mut().filter(|song| song.number == number)
    }

    fn is_off(&self) -> bool {
        self.off_until.is_some_and(|end| Instant::now() < end)
    }
}

/// The piece that has this place in it.
fn piece_at(playlist: &Playlist, position: i64) -> usize {
    let ticks = position.saturating_mul(10_000);
    let after = playlist.starts.partition_point(|start| *start <= ticks);
    after.saturating_sub(1)
}

/// Apple only answers its own site.
fn as_apples_page(request: Request) -> Request {
    request
        .header("Origin", "https://music.apple.com")
        .header("Referer", "https://music.apple.com/")
        .header("User-Agent", plays::AGENT)
}

fn post(url: &str, session: &Session, body: &Value) -> Request {
    let user = session.secondary_token.as_deref().unwrap_or_default();
    let mut request = as_apples_page(Request::post(
        url,
        "application/json",
        body.to_string().into_bytes(),
    ));
    request.timeout_ms = Some(PATIENCE_MS);
    request
        .header("Accept", "application/json")
        .header("Authorization", format!("Bearer {}", session.access_token))
        .header("X-Apple-Music-User-Token", user)
}

impl Client {
    /// Whether the next song is played without a browser, as far as can be known.
    pub(super) fn plays_direct(&self) -> bool {
        self.shell().has_direct_player()
            && !lock(&self.direct.0).is_off()
            && self.apple_sound_is_plain()
            && self.direct_session().is_some()
    }

    fn direct_session(&self) -> Option<Session> {
        let session = self.usable(APPLE)?;
        let has_storefront = session
            .storefront
            .as_ref()
            .is_some_and(|s| !s.trim().is_empty());
        (has_storefront && works_on_light_page(&session)).then_some(session)
    }

    /// What went wrong before may not with another sign-in.
    pub(super) fn trust_direct(&self) {
        let mut state = lock(&self.direct.0);
        state.off_until = None;
        state.failures = 0;
        state.broken = None;
        state.refused = None;
        state.prepared = None;
    }

    pub(super) fn ready_direct(&self) {
        self.shell().direct_order(&DirectOrder::Ready);
    }

    // Opening a song.

    /// Plays the song with this catalogue id, from `start_at` when it was open before.
    pub(super) async fn open_direct(self: &Arc<Self>, id: &str, start_at: Option<i64>) -> Opening {
        self.end_direct(Happened::Left);
        let turn = {
            let state = lock(&self.direct.0);
            if state.refused.as_deref() == Some(id) || state.is_off() {
                return Opening::Elsewhere;
            }
            state.turns
        };
        for attempt in 0..TRIES {
            let mut opening = pin!(self.try_direct(turn, id, start_at));
            let mut opened = self.net.within(PATIENCE_MS, opening.as_mut()).await;
            if opened.is_none() && self.waits_for() == Some(PLAY) {
                opened = self.net.within(WINDOWS_PATIENCE_MS, opening).await;
            }
            if lock(&self.direct.0).turns != turn {
                return Opening::Replaced;
            }
            let why = match opened {
                Some(None) => return Opening::Replaced,
                Some(Some(Ok(loaded))) => {
                    lock(&self.direct.0).failures = 0;
                    return Opening::Opened(loaded);
                }
                Some(Some(Err(why))) => why,
                None => {
                    let waits_for = self.waits_for().unwrap_or("Apple to give the song");
                    format!("it took too long for {waits_for}")
                }
            };
            self.net
                .log(format!("Playing {id} without a browser failed: {why}"));
            {
                let mut state = lock(&self.direct.0);
                state.song = None;
                state.prepared = None;
            }
            self.close_direct();
            // Waiting as long once more would keep the listener too long.
            if why.contains("too long") || attempt + 1 == TRIES {
                break;
            }
        }
        let mut state = lock(&self.direct.0);
        state.failures += 1;
        if state.failures >= MOST_FAILURES {
            state.failures = 0;
            state.off_until = Some(Instant::now() + OFF_FOR);
        }
        Opening::Elsewhere
    }

    /// `None` when another song was picked meanwhile.
    async fn try_direct(
        self: &Arc<Self>,
        turn: u64,
        id: &str,
        start_at: Option<i64>,
    ) -> Option<Result<Loaded, String>> {
        let began = Instant::now();
        let place = start_at.unwrap_or(0);
        let (about, first, piece) = match self.gathered(id, place).await {
            Ok(gathered) => gathered,
            Err(why) => return Some(Err(why)),
        };
        let duration = about.playlist.duration;
        let (volume, crossfade) = self.apple_sound();
        let answer = Shared::empty();
        {
            let mut state = lock(&self.direct.0);
            if state.turns != turn {
                return None;
            }
            state.last_number += 1;
            state.is_open = true;
            let number = state.last_number;
            state.song = Some(Song {
                number,
                about: Arc::clone(&about),
                answer: Arc::clone(&answer),
                began,
                start_at: place,
                is_resumed: start_at.is_some(),
                waits_for: "Windows to ask for a license",
                steps: vec![began.elapsed().as_millis()],
                has_started: false,
                is_over: false,
                is_wanted: true,
                play: Play::new(id.to_owned(), duration),
            });
            // Said while nobody else can say something, so that the shell hears it in order.
            self.shell()
                .direct_order(&DirectOrder::Open(Box::new(DirectSong {
                    number,
                    key_id: about.playlist.key_id,
                    protection: protection_data(&about.playlist.key_id),
                    format: about.format.clone(),
                    starts: about.playlist.starts.clone(),
                    duration,
                    start_at: place,
                    first,
                    piece,
                    volume,
                    crossfade,
                })));
        }
        Some(answer.get().await?.map(|()| {
            let offer = &about.offer;
            Loaded::song(
                offer.title.clone(),
                offer.artist.clone(),
                offer.album.clone(),
                duration,
            )
        }))
    }

    /// All that is needed to start the song, which may have been asked for already.
    async fn gathered(self: &Arc<Self>, id: &str, position: i64) -> Gathered {
        let prepared = lock(&self.direct.0).prepared.take();
        let prepared = prepared.filter(|p| p.id == id && position == 0 && p.at.elapsed() < FRESH);
        if let Some(prepared) = prepared {
            if let Some(Ok(gathered)) = prepared.gathered.get().await {
                return Ok(gathered);
            }
        }
        self.gather(id, position).await
    }

    async fn gather(&self, id: &str, position: i64) -> Gathered {
        let session = self.direct_session().ok_or("nobody is signed in")?;
        let question = post(PLAYBACK, &session, &json!({ "salableAdamId": id }));
        let offer = parse_offer(&self.fetch(question, "the song").await?)?;
        let list = as_apples_page(Request::get(&offer.playlist));
        let list = self.fetch(list, "the list of its pieces").await?;
        let playlist = parse_playlist(&String::from_utf8_lossy(&list), &offer.playlist);
        let playlist = playlist.ok_or("its pieces are listed in another way")?;
        let first = piece_at(&playlist, position);
        let (setup, piece) = both(
            self.fetch_part(&playlist.media, playlist.setup),
            self.fetch_part(&playlist.media, playlist.pieces[first]),
        )
        .await;
        let format = SoundFormat::parse(&setup?).ok_or("its sound is of another kind")?;
        let piece = format.piece(piece?).ok_or("a piece is damaged")?;
        let about = About {
            id: id.to_owned(),
            offer,
            playlist,
            format,
        };
        Ok((Arc::new(about), first, Arc::new(piece)))
    }

    async fn fetch(&self, request: Request, what: &str) -> Result<Vec<u8>, String> {
        let response = self.net.send(&request.at_most(MOST_BYTES)).await;
        if response.is_ok() {
            Ok(response.body)
        } else {
            Err(format!("asking for {what} gave {}", response.status))
        }
    }

    async fn fetch_part(&self, url: &str, part: Part) -> Result<Vec<u8>, String> {
        let request = as_apples_page(Request::get(url)).header("Range", part.range());
        let bytes = self.fetch(request, "a piece").await?;
        if bytes.len() as u64 == part.length {
            Ok(bytes)
        } else {
            Err("a piece came in another size".into())
        }
    }

    /// Asks for the song that comes next, so that it starts at once.
    pub(super) fn prepare_direct(self: &Arc<Self>, id: &str) {
        let gathered = Shared::empty();
        {
            let mut state = lock(&self.direct.0);
            let known = state.prepared.as_ref();
            if known.is_some_and(|p| p.id == id && p.at.elapsed() < FRESH) {
                return;
            }
            state.prepared = Some(Prepared {
                id: id.to_owned(),
                at: Instant::now(),
                gathered: Arc::clone(&gathered),
            });
        }
        let (client, id) = (Arc::clone(self), id.to_owned());
        gathered.run(async move { Some(client.gather(&id, 0).await) });
    }

    // What the player says.

    /// The system's player said something of the song with this number.
    pub fn direct_said(self: &Arc<Self>, number: u64, event: DirectEvent) {
        match event {
            DirectEvent::Challenge(message) => self.ask_license(number, &message),
            DirectEvent::Need(index) => self.fetch_piece(number, index),
            DirectEvent::Started => self.on_direct_started(number),
            DirectEvent::At(position) => {
                let song = lock(&self.direct.0)
                    .song(number)
                    .filter(|song| song.has_started && !song.is_over)
                    .map(|song| (song.play.duration, song.is_wanted));
                if let Some((duration, is_wanted)) = song {
                    self.report_direct(position, duration, is_wanted);
                }
            }
            DirectEvent::Waiting(position) => {
                let is_heard = lock(&self.direct.0)
                    .song(number)
                    .is_some_and(|song| song.has_started && !song.is_over);
                if is_heard {
                    self.hold_direct(position);
                }
            }
            DirectEvent::Ended => {
                let end = lock(&self.direct.0).song(number).map(|song| {
                    song.is_over = true;
                    let duration = song.play.duration;
                    let end = song.play.end(Happened::Finished, duration, now_ms());
                    (song.play.clone(), end)
                });
                if let Some((play, end)) = end {
                    self.tell_apple(&play, end);
                    self.on_ended(APPLE);
                }
            }
            DirectEvent::Failed(why) => self.on_direct_failed(number, why),
        }
    }

    fn on_direct_started(self: &Arc<Self>, number: u64) {
        let started = {
            let mut state = lock(&self.direct.0);
            let Some(song) = state.song(number).filter(|song| !song.has_started) else {
                return;
            };
            song.has_started = true;
            let start = song.play.start(!song.is_resumed, song.start_at, now_ms());
            let took = song.began.elapsed().as_millis();
            let steps = format!("{:?}", song.steps);
            (
                song.play.clone(),
                start,
                Arc::clone(&song.answer),
                song.start_at,
                (took, steps),
            )
        };
        let (play, start, answer, start_at, (took, steps)) = started;
        self.net.log(format!(
            "Apple Music started a {} s song without a browser in {took} ms. Ready to open, asked for a license, had it: {steps} ms.",
            play.duration / 1000
        ));
        self.direct_opened(play.duration, start_at);
        self.tell_apple(&play, start);
        answer.finish(Some(Ok(())));
    }

    fn on_direct_failed(self: &Arc<Self>, number: u64, why: String) {
        let failed = {
            let mut state = lock(&self.direct.0);
            let Some(song) = state.song(number) else {
                return;
            };
            if !song.has_started {
                let answer = Arc::clone(&song.answer);
                drop(state);
                answer.finish(Some(Err(why)));
                return;
            }
            if song.is_over {
                return;
            }
            let id = song.about.id.clone();
            if state.broken.as_ref() == Some(&id) {
                state.refused = Some(id);
            } else {
                state.broken = Some(id);
            }
            state.song.take()
        };
        self.net.log(format!(
            "Apple Music's song stopped without a browser: {why}"
        ));
        self.close_direct();
        let position = self.player_state(APPLE).position;
        if let Some(mut song) = failed {
            let end = song.play.end(Happened::Failed, position, now_ms());
            self.tell_apple(&song.play, end);
        }
        self.reopen_apple(position);
    }

    fn ask_license(self: &Arc<Self>, number: u64, message: &[u8]) {
        let Some(about) = self.about(number) else {
            return;
        };
        let Some(challenge) = challenge_of(message) else {
            return;
        };
        self.await_next(number, "Apple to give a license");
        self.in_background(APPLE, move |client| async move {
            match client.license(&about, &challenge).await {
                Ok(license) => {
                    client.await_next(number, PLAY);
                    client.tell_song(
                        number,
                        &DirectOrder::License {
                            song: number,
                            license,
                        },
                    );
                }
                Err(why) => client.on_direct_failed(number, why),
            }
        });
    }

    fn waits_for(&self) -> Option<&'static str> {
        lock(&self.direct.0)
            .song
            .as_ref()
            .map(|song| song.waits_for)
    }

    fn await_next(&self, number: u64, what: &'static str) {
        if let Some(song) = lock(&self.direct.0).song(number) {
            song.waits_for = what;
            song.steps.push(song.began.elapsed().as_millis());
        }
    }

    fn about(&self, number: u64) -> Option<Arc<About>> {
        lock(&self.direct.0)
            .song(number)
            .map(|song| Arc::clone(&song.about))
    }

    async fn license(&self, about: &About, challenge: &str) -> Result<Vec<u8>, String> {
        let session = self.direct_session().ok_or("nobody is signed in")?;
        let question = json!({ "challenge": challenge, "uri": about.playlist.key_uri,
            "key-system": "com.microsoft.playready", "adamId": about.id, "isLibrary": false,
            "user-initiated": true });
        let request = post(&about.offer.license, &session, &question);
        let answer = self.fetch(request, "a license").await?;
        let answer: Value = serde_json::from_slice(&answer).map_err(|e| e.to_string())?;
        let license = answer["license"].as_str().and_then(decode_base64);
        license.ok_or_else(|| format!("Apple gave no license ({})", answer["errorCode"]))
    }

    fn fetch_piece(self: &Arc<Self>, number: u64, index: usize) {
        let Some(about) = self.about(number) else {
            return;
        };
        let Some(part) = about.playlist.pieces.get(index).copied() else {
            return;
        };
        self.in_background(APPLE, move |client| async move {
            let mut pauses = PIECE_PAUSES_MS.iter();
            loop {
                let bytes = client.fetch_part(&about.playlist.media, part).await;
                let piece = bytes
                    .and_then(|bytes| about.format.piece(bytes).ok_or("a piece is damaged".into()));
                match (piece, pauses.next()) {
                    (Ok(piece), _) => {
                        let order = DirectOrder::Piece {
                            song: number,
                            index,
                            piece: Arc::new(piece),
                        };
                        return client.tell_song(number, &order);
                    }
                    (Err(_), Some(pause)) => client.net.pause(*pause).await,
                    (Err(why), None) => return client.on_direct_failed(number, why),
                }
                if client.about(number).is_none() {
                    return;
                }
            }
        });
    }

    fn tell_song(&self, number: u64, order: &DirectOrder) {
        if lock(&self.direct.0).song(number).is_some() {
            self.shell().direct_order(order);
        }
    }

    // What the listener does.

    pub(super) fn tell_direct(&self, order: &DirectOrder) {
        if lock(&self.direct.0).is_open {
            self.shell().direct_order(order);
        }
    }

    pub(super) fn toggle_direct(self: &Arc<Self>, play: bool) {
        let position = self.player_state(APPLE).position;
        let (about, moment, is_again) = {
            let mut state = lock(&self.direct.0);
            let Some(song) = state.song.as_mut() else {
                return;
            };
            song.is_wanted = play;
            let is_again = play && std::mem::take(&mut song.is_over);
            let moment = if play {
                let from = if is_again { 0 } else { position };
                song.play.start(is_again, from, now_ms())
            } else {
                song.play.end(Happened::Paused, position, now_ms())
            };
            (song.play.clone(), moment, is_again)
        };
        if is_again {
            self.tell_direct(&DirectOrder::Seek(0));
        }
        self.tell_direct(if play {
            &DirectOrder::Play
        } else {
            &DirectOrder::Pause
        });
        self.tell_apple(&about, moment);
    }

    pub(super) fn seek_direct(self: &Arc<Self>, from: i64, to: i64) {
        let moved = {
            let mut state = lock(&self.direct.0);
            let Some(song) = state.song.as_mut() else {
                return;
            };
            song.is_over = false;
            (song.play.clone(), song.play.moved(from, to, now_ms()))
        };
        self.tell_direct(&DirectOrder::Seek(to));
        self.tell_apple(&moved.0, moved.1);
    }

    /// Lets go of the song, if there is one. The player stays for the next.
    pub(super) fn end_direct(self: &Arc<Self>, why: Happened) {
        let position = self.player_state(APPLE).position;
        let song = {
            let mut state = lock(&self.direct.0);
            state.turns += 1;
            state.song.take()
        };
        let Some(mut song) = song else {
            return;
        };
        self.tell_direct(&DirectOrder::Stop);
        song.answer.finish(None);
        let end = song.play.end(why, position, now_ms());
        self.tell_apple(&song.play, end);
    }

    pub(super) fn close_direct(&self) {
        let mut state = lock(&self.direct.0);
        state.song = None;
        if std::mem::take(&mut state.is_open) {
            self.shell().direct_order(&DirectOrder::Close);
        }
    }

    pub(super) fn direct_turns(&self) -> u64 {
        lock(&self.direct.0).turns
    }

    // What Apple hears of it.

    /// Has the play count for the listener's history, as Apple's web player does.
    fn tell_apple(self: &Arc<Self>, play: &Play, moments: impl IntoIterator<Item = Moment>) {
        for moment in moments {
            let play = play.clone();
            self.in_background(APPLE, move |client| async move {
                let id = format!("{:016x}", random_seed());
                let mut pauses = REPORT_PAUSES_MS.iter();
                loop {
                    let Some(session) = client.usable(APPLE) else {
                        return;
                    };
                    let user = session.secondary_token.as_deref().unwrap_or_default();
                    let listener = Listener {
                        developer_token: &session.access_token,
                        user_token: user,
                        storefront: session.storefront.as_deref().unwrap_or_default(),
                        utc_offset: client.shell().utc_offset(),
                    };
                    let body = plays::report(&play, &moment, listener, &id, now_ms());
                    let request =
                        as_apples_page(Request::post(plays::ADDRESS, "application/json", body))
                            .header("Authorization", format!("Bearer {}", session.access_token))
                            .header("Media-User-Token", user);
                    let status = client.net.send(&request).await.status;
                    if (200..300).contains(&status) {
                        return;
                    }
                    let is_passing = status == 0 || status >= 500;
                    let Some(pause) = pauses.next().filter(|_| is_passing) else {
                        client.net.log(format!(
                            "Apple did not take note of a play: it answered {status}."
                        ));
                        return;
                    };
                    client.net.pause(*pause).await;
                }
            });
        }
    }
}
