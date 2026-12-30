//! The player every shell drives: it opens songs and videos, moves on to the next one without a
//! gap or with a crossfade, and keeps songs at one loudness. The shell draws the picture.

use std::collections::BTreeMap;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Arc, Condvar, Mutex, Weak};
use std::thread::JoinHandle;
use std::time::{Duration, Instant};

use rise_core::media::spherical::Layout;
use rise_core::media::{display_aspect, formats, source};
use rise_core::playback::actions;
use rise_core::playback::chapters::{chapters, Chapter};
use rise_core::playback::loudness::REPLAY_GAIN_PREAMP;
use rise_core::playback::plugins::plugins_in;
use rise_core::streaming::versions::{
    self, mesh_layout, qualities, Check, Listed, OnlineVideo, Preview, Projection, Quality,
};
use serde::{Deserialize, Serialize};

use crate::controls::Controls;
use crate::covers::Covers;
use crate::disc::{is_disc, place_in_picture, Disc};
use crate::meter::{lock, LoudnessMeter};
use crate::place::{Deck, Place};
use crate::{stream, Event as MpvEvent, Mpv, MpvError};

/// mpv honours volumes up to this, which is what the boost above 100 uses.
const VOLUME_CEILING: i32 = 200;
const LONGEST_CROSSFADE_SECONDS: u32 = 60;
const LOAD_TIMEOUT: Duration = Duration::from_secs(45);
/// How long the next song may take to follow on by itself before the shell is asked to open it.
const FOLLOW_ON_TIMEOUT: Duration = Duration::from_secs(1);
const HAND_OVER: Duration = Duration::from_millis(250);
const FADE_STEP: Duration = Duration::from_millis(50);
const FADE_OUT_CHECK: Duration = Duration::from_secs(1);
/// How soon to look where a seek has ended up.
const SEEK_CHECK: Duration = Duration::from_millis(100);
/// How long mpv may take to get to a place before what it says itself is believed again.
const SEEK_PATIENCE: Duration = Duration::from_secs(3);
/// This close to the place it was sent to, mpv has got there.
const SEEK_REACH_MS: i64 = 2_000;
const GAIN_STEP: Duration = Duration::from_millis(40);
const GAIN_STEPS: u32 = 20;
const OPTIONS: &[(&str, &str)] = &[
    ("config", "no"),
    ("terminal", "no"),
    // The shell draws the picture itself, through the render interface.
    ("vo", "libmpv"),
    ("hwdec", "no"),
    ("input-default-bindings", "no"),
    ("input-vo-keyboard", "no"),
    ("network-timeout", "10"),
    // The shell shows covers itself. Without this, mpv decodes a song's embedded cover as a video
    // at full size, which holds about 170 MB for a 3000 x 3000 picture that is never seen.
    ("audio-display", "no"),
    ("demuxer-readahead-secs", "2"),
    ("video-timing-offset", "0"),
    ("hls-bitrate", "max"),
    // What is read ahead of a stream, and kept behind it for a quick step back. Local files are
    // read as they play.
    ("demuxer-max-bytes", "32MiB"),
    ("demuxer-max-back-bytes", "8MiB"),
    // What is drawn on the way to the screen takes half as much memory with 10 bits a colour as
    // with 16, and looks the same. Light has to stay as it is stored for that: dark parts would
    // show bands otherwise.
    ("fbo-format", "rgb10_a2"),
    ("linear-downscaling", "no"),
];

// Not in every build of libmpv.
const OPTIONAL: &[(&str, &str)] = &[
    ("osc", "no"),
    ("ytdl", "yes"),
    // Keeps the audio device open between files and opens the next one ahead, so a song of the
    // same format follows on without a gap.
    ("gapless-audio", "yes"),
    ("prefetch-playlist", "yes"),
    // A small buffer leaves the device less to play out at a change of song.
    ("audio-buffer", "0.05"),
];

/// The title of captions that a machine made. A shell has its own words for it.
pub const HEARD_CAPTIONS: &str = "auto-generated";
/// What yt-dlp said about the open item.
const ONLINE_ANSWER: &str = "user-data/mpv/ytdl/json-subprocess-result/stdout";
/// These choose tracks while a file opens, and are gone with it.
const OPENING_PICTURE: &str = "file-local-options/vid";
const OPENING_SOUND: &str = "file-local-options/aid";
/// Whether it was asked, which stays known once the answer has been read.
const ONLINE_STATUS: &str = "user-data/mpv/ytdl/json-subprocess-result/status";
/// A 360° video shows only a part of its picture at a time, so it needs more lines to look as sharp.
const SPHERE_LINES: i64 = 2;
const MOST_SPHERE_LINES: i64 = 2160;

const DECODER_THREADS: &str = "vd-lavc-threads";
/// What one thread can be relied on to decode in a second, on a slow processor.
const PIXELS_PER_THREAD: f64 = 1e8;

const PICTURE_SUBTITLES: &[&str] = &["dvd_subtitle", "hdmv_pgs_subtitle", "dvb_subtitle", "xsub"];

const CHROMA_SCALER: &str = "cscale";
/// The colour of a video larger than this already has more detail than most screens. Enlarging it the plain way looks
/// the same and saves the graphics card a full-size copy, 75 MB for a 4K video.
const LARGE_PICTURE: f64 = 1920.0 * 1200.0;

/// How many threads decode a video of this size. 0, for mpv to choose, when the size is not known.
fn decoder_threads(pixels: f64, fps: f64) -> usize {
    if pixels <= 0.0 {
        return 0;
    }
    let fps = if fps > 0.0 { fps.min(120.0) } else { 60.0 };
    let wanted = 2 + (pixels * fps / PIXELS_PER_THREAD) as usize;
    let cores = std::thread::available_parallelism().map_or(1, usize::from);
    wanted.min(cores)
}

/// What a player starts with.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Settings {
    /// mpv options of the shell's own, such as the audio device. They win over the player's.
    pub options: BTreeMap<String, String>,
    /// Where measured loudness is kept. Songs are not measured without it.
    pub loudness_log: Option<PathBuf>,
    /// The folder with the listener's own mpv scripts and plugins.
    pub plugins: Option<PathBuf>,
    /// 0 to 100, or more with a boost.
    pub volume: i32,
    /// How far the volume may go above 100.
    pub volume_boost: i32,
    /// 0 plays songs one after the other without a gap.
    pub crossfade_seconds: u32,
    /// Plays every local song at about the same loudness.
    pub smart_volume: bool,
}

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Kind {
    #[default]
    File,
    Stream,
    /// A song on a video site, of which only the sound is wanted.
    Music,
    /// A DVD or Blu-ray.
    Disc,
    AudioCd,
}

/// A media address that was looked up ahead of time, and the browser name it was given out to.
#[derive(Debug, Clone, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Direct {
    pub url: String,
    pub user_agent: Option<String>,
}

#[derive(Debug, Clone, Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct LoadRequest {
    pub kind: Kind,
    /// What the shell knows the item by.
    pub path: String,
    /// What mpv opens, when that is something else.
    pub url: Option<String>,
    pub direct: Option<Direct>,
    pub referrer: String,
    /// The drive, image file or folder of a disc.
    pub device: Option<String>,
    /// Whether a disc starts with its menu, if it has one, and not with its longest film.
    pub disc_menu: bool,
    pub position_ms: i64,
    pub paused: bool,
    /// Preferred languages, as mpv's `alang` and `slang`. `None` leaves them as they are.
    pub audio_languages: Option<String>,
    pub subtitle_languages: Option<String>,
    /// Which quality an online video starts in.
    pub quality: QualityLimit,
}

/// The most lines to play an online video with. `None` is no limit.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct QualityLimit {
    pub lines: Option<i64>,
    /// The limit is what the screen can show, and not what someone chose.
    pub is_of_screen: bool,
}

/// What an online video offers beside its picture and sound.
#[derive(Debug, Clone, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Online {
    /// Best first.
    pub qualities: Vec<Quality>,
    /// The track of the quality that plays.
    pub playing: i64,
    /// How a 360° or 180° video is laid out.
    pub layout: Option<Layout>,
    /// It is a 360° or 180° video, but only a decoded picture will tell the layout.
    pub is_layout_open: bool,
    pub preview: Option<Preview>,
}

/// The song to play after this one.
#[derive(Debug, Clone, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct NextSong {
    pub path: String,
    #[serde(default)]
    pub direct: Option<Direct>,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum LoadError {
    /// Something else was opened, or the load was cancelled.
    Superseded,
    TimedOut,
    Failed(String),
    Closed,
}

impl std::fmt::Display for LoadError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            Self::Superseded => f.write_str("the load was superseded"),
            Self::TimedOut => write!(f, "nothing opened within {} s", LOAD_TIMEOUT.as_secs()),
            Self::Failed(message) => f.write_str(message),
            Self::Closed => f.write_str("the player is closed"),
        }
    }
}

impl std::error::Error for LoadError {}

impl From<MpvError> for LoadError {
    fn from(error: MpvError) -> Self {
        Self::Failed(error.to_string())
    }
}

/// What can be done with the open item.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Features {
    pub audio: u32,
    pub video: u32,
    pub subtitles: u32,
    pub chapters: u32,
    pub seekable: bool,
    /// All of it, in the bits of [`rise_core::playback::actions::has`].
    pub bits: u32,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum TrackKind {
    Audio,
    Subtitle,
    Video,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Track {
    pub kind: TrackKind,
    pub id: i64,
    pub title: String,
    pub language: String,
    pub codec: String,
    /// Subtitles that are pictures have no text for a shell to show, so mpv has to draw them.
    pub is_picture: bool,
    pub selected: bool,
    /// Shown as the second line of subtitles.
    pub secondary: bool,
    pub width: i64,
    pub height: i64,
    pub bitrate: i64,
}

#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Metadata {
    pub title: String,
    /// The title, or the file name without one.
    pub media_title: String,
    pub artist: String,
    pub album: String,
    /// One `type: codec` for each track.
    pub tracks: Vec<String>,
}

#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Loaded {
    pub features: Features,
    pub metadata: Metadata,
    /// Why the address that was looked up ahead of time did not work, when it did not.
    pub direct_problem: Option<String>,
}

/// What a shell shows of the playback itself.
#[derive(Debug, Clone, Default, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Readings {
    /// The line that is said now, in the languages of both subtitle tracks.
    pub subtitle: String,
    pub second_subtitle: String,
    pub muted: bool,
    pub speed: Option<f64>,
    pub keeps_pitch: bool,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct AudioDevice {
    pub name: String,
    #[serde(default)]
    pub description: String,
}

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct State {
    pub playing: bool,
    pub seekable: bool,
    pub position_ms: i64,
    pub duration_ms: i64,
}

/// An item that was let go of, and how it was playing.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Held {
    pub path: String,
    pub position_ms: i64,
    pub paused: bool,
}

/// Something that happened while playing. Each comes on the player's own thread.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase", tag = "event")]
pub enum Event {
    /// The item played to its end, and nothing follows by itself.
    Completed,
    /// The next song is playing now.
    Advanced { path: String },
    /// The item broke off.
    Failed { path: String, message: String },
    /// The picture is this large.
    VideoSize { width: i64, height: i64 },
}

type Events = Box<dyn Fn(Event) + Send + Sync>;

/// Plays one item at a time. Every method may be called from any thread.
pub struct Player {
    shared: Arc<Shared>,
    worker: Mutex<Option<JoinHandle<()>>>,
}

impl std::fmt::Debug for Player {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("Player").finish_non_exhaustive()
    }
}

struct Shared {
    mpv: Mpv,
    library: PathBuf,
    meter: Option<Arc<LoudnessMeter>>,
    events: Events,
    session: Mutex<Session>,
    load_changed: Condvar,
    place: Arc<Place>,
    covers: Arc<Covers>,
    controls: Mutex<Controls>,
    /// Goes up when something else is about to be opened, so that what was meant for the item before
    /// is let go of.
    opens: AtomicU64,
}

#[derive(Default)]
struct Session {
    closed: bool,
    volume: i32,
    boost: i32,
    crossfade: Duration,
    smart_volume: bool,

    current: Option<Source>,
    // The oldest playlist entry whose events are about the current item, and the one being played.
    entry: i64,
    playing_entry: i64,
    open: bool,
    // It ended or was stopped. mpv itself says so only a moment later.
    over: bool,
    duration_ms: i64,
    /// Where the item was sent to and since when, until mpv is there. Until then mpv gives no place,
    /// or the one from before.
    sought: Option<(i64, Instant)>,
    load_ticket: u64,
    loading: Option<Loading>,
    // The open item came from a video site, or is a playlist with several qualities.
    online: Option<Arc<Versions>>,
    /// How the stream being opened is to be played, until it is known what there is of it.
    quality: Option<QualityLimit>,

    next: Option<NextSong>,
    // `next` is to be put in mpv's playlist once the current item is open.
    next_waits: bool,
    incoming: Option<Incoming>,

    gain: f64,
    fade: Option<Fade>,
    fading_out: bool,
    fade_out_check: Option<Instant>,
    overlap: Option<Overlap>,
    easing: Option<Easing>,

    // Properties as they were last set, by name.
    set: BTreeMap<&'static str, String>,
}

/// The versions of an online video.
#[derive(Debug, Default)]
struct Versions {
    video: Option<OnlineVideo>,
    qualities: Vec<Quality>,
    /// The uncertain qualities can be played to the end too.
    is_whole: Arc<AtomicBool>,
}

/// One of mpv's tracks, as its list has it.
#[derive(Debug, Default, Deserialize)]
#[serde(rename_all = "kebab-case", default)]
struct TrackEntry {
    id: i64,
    r#type: String,
    title: String,
    lang: String,
    codec: String,
    selected: bool,
    main_selection: i64,
    albumart: bool,
    demux_w: i64,
    demux_h: i64,
    demux_fps: f64,
    demux_bitrate: f64,
    /// The versions of a stream it belongs to. Empty where they all share it.
    program_ids: Vec<i64>,
}

impl TrackEntry {
    fn goes_with(&self, other: &Self) -> bool {
        self.program_ids.is_empty()
            || self
                .program_ids
                .iter()
                .any(|own| other.program_ids.contains(own))
    }
}

/// How an item is opened again.
#[derive(Debug, Clone, Default)]
struct Source {
    path: String,
    url: String,
    options: String,
}

struct Loading {
    ticket: u64,
    entry: i64,
    result: Option<Result<(), String>>,
}

/// A song that takes over from the current one inside mpv.
struct Incoming {
    source: Source,
    entry: i64,
    // Set once the song before it has ended.
    due: Option<Instant>,
}

struct Fade {
    from: f64,
    to: f64,
    started: Instant,
    length: Duration,
    tick: Instant,
}

/// The next song, played by a second mpv while the current one fades out. When that is silent it
/// opens the song itself, at the same place, and the second one goes.
struct Overlap {
    mpv: Mpv,
    path: String,
    swap_at: Option<Instant>,
}

/// A song measured while it is being heard is brought to its level gently.
struct Easing {
    path: String,
    gain_db: f64,
    step: u32,
    tick: Instant,
}

impl Player {
    /// Loads libmpv from `library` and starts it. `events` is called on the player's own thread.
    pub fn open(
        library: &Path,
        settings: &Settings,
        events: impl Fn(Event) + Send + Sync + 'static,
    ) -> Result<Self, MpvError> {
        let mut options: BTreeMap<&str, &str> = OPTIONS.iter().copied().collect();
        let preamp = decibels(REPLAY_GAIN_PREAMP);
        let ceiling = VOLUME_CEILING.to_string();
        options.insert("volume-max", &ceiling);
        options.insert("replaygain-preamp", &preamp);
        options.insert("replaygain", replay_gain(settings.smart_volume));
        for (name, value) in &settings.options {
            options.insert(name, value);
        }
        let options: Vec<_> = options.into_iter().collect();
        let optional: Vec<_> = OPTIONAL
            .iter()
            .copied()
            .filter(|(name, _)| !settings.options.contains_key(*name))
            .collect();

        let mut session = Session {
            boost: settings.volume_boost.clamp(0, VOLUME_CEILING - 100),
            crossfade: crossfade(settings.crossfade_seconds),
            smart_volume: settings.smart_volume,
            gain: 1.0,
            ..Session::default()
        };
        session.volume = settings.volume.clamp(0, 100 + session.boost);
        let shared = Arc::new(Shared {
            mpv: Mpv::new(library, &options, &optional)?,
            library: library.to_path_buf(),
            meter: settings
                .loudness_log
                .as_deref()
                .map(|log| Arc::new(LoudnessMeter::new(library, log))),
            events: Box::new(events),
            session: Mutex::new(session),
            load_changed: Condvar::new(),
            place: Arc::new(Place::new()),
            covers: Arc::default(),
            controls: Mutex::default(),
            opens: AtomicU64::new(0),
        });
        shared.apply_volume(&lock(&shared.session))?;
        if !settings.options.contains_key(DECODER_THREADS) {
            shared.mpv.wait_before_decoding()?;
        }
        for plugin in settings.plugins.iter().flat_map(|own| plugins_in(own)) {
            // The player is as good without one that does not work.
            let _ = shared
                .mpv
                .command(&["load-script", &plugin.to_string_lossy()]);
        }
        let running = Arc::clone(&shared);
        let worker = std::thread::Builder::new()
            .name("Rise player".to_owned())
            .spawn(move || running.run())
            .map_err(|error| MpvError::Load(error.to_string()))?;
        Ok(Self {
            shared,
            worker: Mutex::new(Some(worker)),
        })
    }

    pub(crate) fn covers(&self) -> &Arc<Covers> {
        &self.shared.covers
    }

    pub(crate) fn controls(&self) -> &Mutex<Controls> {
        &self.shared.controls
    }

    /// Everything in mpv that needs no rules: its properties, commands and render interface.
    pub fn mpv(&self) -> &Mpv {
        &self.shared.mpv
    }

    /// Opens an item and waits until it plays (or is ready, if paused). Whatever was being opened
    /// gives up at once. An address that was looked up ahead of time can be refused, as when it has
    /// expired: then mpv looks the item up itself.
    pub fn load(&self, request: &LoadRequest) -> Result<Loaded, LoadError> {
        let loaded = self.load_either_way(request);
        self.shared.place.read(&*self.shared);
        loaded
    }

    fn load_either_way(&self, request: &LoadRequest) -> Result<Loaded, LoadError> {
        let (ticket, result) = self.load_once(request, None);
        match result {
            Err(LoadError::Failed(problem)) if request.direct.is_some() => {
                let request = LoadRequest {
                    direct: None,
                    ..request.clone()
                };
                let loaded = self.load_once(&request, Some(ticket)).1?;
                Ok(Loaded {
                    direct_problem: Some(problem),
                    ..loaded
                })
            }
            result => result,
        }
    }

    /// Gives the number of this load too. With the number of an earlier one, it gives up when
    /// something else was opened since.
    fn load_once(
        &self,
        request: &LoadRequest,
        after: Option<u64>,
    ) -> (u64, Result<Loaded, LoadError>) {
        let shared = &*self.shared;
        let mut session = lock(&shared.session);
        if session.closed {
            return (session.load_ticket, Err(LoadError::Closed));
        }
        if after.is_some_and(|ticket| ticket != session.load_ticket) {
            return (session.load_ticket, Err(LoadError::Superseded));
        }
        session.load_ticket += 1;
        let ticket = session.load_ticket;
        session.loading = None;
        shared.load_changed.notify_all();
        if let Err(error) = shared.begin_load(&mut session, request) {
            shared.reset(&mut session);
            return (ticket, Err(error.into()));
        }
        shared.mpv.wake();

        let (mut session, _) = shared
            .load_changed
            .wait_timeout_while(session, LOAD_TIMEOUT, |session| {
                !session.closed
                    && session
                        .loading
                        .as_ref()
                        .is_some_and(|load| load.ticket == ticket && load.result.is_none())
            })
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        if session.closed {
            return (ticket, Err(LoadError::Closed));
        }
        if session.load_ticket != ticket {
            return (ticket, Err(LoadError::Superseded));
        }
        let opened = match session.loading.take().and_then(|load| load.result) {
            Some(Ok(())) => shared
                .finish_load(&mut session, request)
                .map_err(LoadError::from),
            Some(Err(message)) => Err(LoadError::Failed(message)),
            None => Err(LoadError::TimedOut),
        };
        if opened.is_err() {
            shared.reset(&mut session);
        }
        (ticket, opened)
    }

    /// Says that something else is about to be opened, which can take a while to be found. What is
    /// being opened gives up, and seeks and next songs that still wait were not meant for it.
    pub fn begin_open(&self) {
        self.shared.opens.fetch_add(1, Ordering::SeqCst);
        self.cancel_load();
    }

    /// Gives up a [`Player::load`] in progress, as when something else is about to be opened.
    pub fn cancel_load(&self) {
        let mut session = lock(&self.shared.session);
        if session.loading.is_some() {
            session.load_ticket += 1;
            self.shared.reset(&mut session);
            self.shared.load_changed.notify_all();
        }
    }

    /// Says what follows the current song, so it can be got ready.
    pub fn set_next(&self, next: Option<NextSong>) {
        self.shared.set_next(next);
    }

    /// The same, without waiting for mpv. Only the latest counts.
    pub fn set_next_soon(&self, next: Option<NextSong>) {
        if let Some(next) = &next {
            self.shared.covers.begin(&next.path);
        }
        let (shared, opened) = (&self.shared, self.shared.opens.load(Ordering::SeqCst));
        shared.place.set_next(next, opened, shared);
    }

    /// Where the item is, without waiting for mpv: as it was read last, and as far on as it has
    /// played since. It is read again in the background.
    pub fn now(&self) -> State {
        self.shared.place.now(&self.shared)
    }

    /// Has [`Player::now`] know where the item is by now. This waits for mpv.
    pub fn look(&self) {
        self.shared.place.read(&*self.shared);
    }

    /// Goes there without waiting for mpv, and [`Player::now`] is there at once. While a seek bar is
    /// dragged, only the latest place is gone to.
    pub fn seek_soon(&self, position_ms: i64) {
        let (shared, opened) = (&self.shared, self.shared.opens.load(Ordering::SeqCst));
        shared.place.seek(position_ms, opened, shared);
    }

    pub fn state(&self) -> State {
        self.shared.state()
    }

    /// Pauses or resumes, or plays the item again when it is over.
    pub fn toggle_pause(&self) -> Result<(), MpvError> {
        let shared = &*self.shared;
        let mut session = lock(&shared.session);
        shared.abandon_crossfade(&mut session)?;
        if shared.is_over(&session) {
            if let Some(source) = session.current.clone() {
                session.entry = shared.send(&source, "replace")?;
                session.over = false;
                return shared.mpv.set_property("pause", "no");
            }
        }
        let paused = shared.mpv.is_set("pause");
        shared
            .mpv
            .set_property("pause", if paused { "no" } else { "yes" })
    }

    pub fn stop(&self) -> Result<(), MpvError> {
        let mut session = lock(&self.shared.session);
        if session.loading.take().is_some() {
            session.load_ticket += 1;
            self.shared.load_changed.notify_all();
        }
        self.shared.abandon_crossfade(&mut session)?;
        session.close_item();
        // It empties the playlist too.
        session.incoming = None;
        self.shared.mpv.command(&["stop"])
    }

    /// Stops the open item when it is one of `paths`, so that its file can be written to. Opened
    /// again as this says, it goes on where it was.
    pub fn let_go(&self, paths: &[String]) -> Result<Option<Held>, MpvError> {
        let session = lock(&self.shared.session);
        let open = session.current.as_ref().filter(|_| session.open);
        let Some(path) = open.map(|it| it.path.clone()) else {
            return Ok(None);
        };
        drop(session);
        let is_open = |it: &String| it.to_lowercase() == path.to_lowercase();
        if !paths.iter().any(is_open) {
            return Ok(None);
        }
        let state = self.state();
        self.stop()?;
        Ok(Some(Held {
            path,
            position_ms: state.position_ms,
            paused: !state.playing,
        }))
    }

    pub fn seek(&self, position_ms: i64) -> Result<(), MpvError> {
        self.shared.seek(position_ms)
    }

    /// The volume in percent, as last set.
    pub fn volume(&self) -> i32 {
        lock(&self.shared.session).volume
    }

    pub fn set_volume(&self, percent: i32) -> Result<(), MpvError> {
        let mut session = lock(&self.shared.session);
        session.volume = percent.clamp(0, 100 + session.boost);
        self.shared.apply_volume(&session)
    }

    /// Sets how far the volume may go above 100.
    pub fn set_volume_boost(&self, percent: i32) -> Result<(), MpvError> {
        let mut session = lock(&self.shared.session);
        session.boost = percent.clamp(0, VOLUME_CEILING - 100);
        session.volume = session.volume.clamp(0, 100 + session.boost);
        self.shared.apply_volume(&session)
    }

    pub fn set_crossfade(&self, seconds: u32) {
        let shared = &*self.shared;
        let mut session = lock(&shared.session);
        session.crossfade = crossfade(seconds);
        session.next_waits =
            seconds == 0 && session.next.as_ref().is_some_and(NextSong::can_follow);
        shared.queue_next(&mut session);
        session.fade_out_check = None;
        shared.mpv.wake();
    }

    pub fn set_smart_volume(&self, on: bool) -> Result<(), MpvError> {
        let mut session = lock(&self.shared.session);
        if session.smart_volume == on {
            return Ok(());
        }
        session.smart_volume = on;
        session.easing = None;
        self.shared
            .mpv
            .set_property("replaygain", replay_gain(on))?;
        self.shared.apply_song_gain(&session);
        if let (true, Some(next)) = (on, &session.next) {
            self.shared.measure(&next.path);
        }
        Ok(())
    }

    pub fn features(&self) -> Features {
        self.shared.features()
    }

    /// What can change at any moment while something plays.
    pub fn readings(&self, is_video: bool) -> Readings {
        let mpv = &self.shared.mpv;
        // Nothing can be read while no line is showing.
        let line = |name| match is_video {
            true => mpv.text(name).trim().to_owned(),
            false => String::new(),
        };
        Readings {
            subtitle: line("sub-text"),
            second_subtitle: line("secondary-sub-text"),
            muted: mpv.is_set("mute"),
            speed: mpv.number("speed"),
            keeps_pitch: mpv.is_set("audio-pitch-correction"),
        }
    }

    /// The shape of the picture as it is shown, turned and with its pixels as wide as they are
    /// meant to be. 0 until that is known.
    ///
    /// Goes by `video-out-params`: until a stream's first picture is there, mpv has no
    /// `video-params/aspect` at all, rather than one without a value.
    pub fn video_aspect(&self) -> f64 {
        let size = |name| self.shared.mpv.number(name).filter(|it| *it > 0.0);
        let size = |name| size(name).unwrap_or(0.0);
        display_aspect(
            size("dwidth"),
            size("dheight"),
            size("video-out-params/rotate"),
            size("video-out-params/aspect"),
        )
    }

    pub fn tracks(&self) -> Vec<Track> {
        let versions = lock(&self.shared.session).online.clone();
        let entries = self.shared.track_list();
        let sounds = versions
            .as_ref()
            .and_then(|versions| versions.video.as_ref())
            .map(|video| video.sounds(&listed(&entries, TrackKind::Audio)));
        let track = |entry: &TrackEntry| {
            let kind = entry.kind()?;
            // mpv marks both subtitle tracks as selected; this tells the second one.
            let secondary =
                entry.selected && kind == TrackKind::Subtitle && entry.main_selection == 1;
            Some(Track {
                kind,
                id: entry.id,
                title: entry.title.clone(),
                language: actions::language_tag(&entry.lang).to_owned(),
                codec: entry.codec.clone(),
                is_picture: kind == TrackKind::Subtitle
                    && PICTURE_SUBTITLES.contains(&entry.codec.as_str()),
                selected: entry.selected && !secondary,
                secondary,
                width: entry.demux_w,
                height: entry.demux_h,
                bitrate: entry.demux_bitrate as i64,
            })
        };
        let Some(sounds) = sounds else {
            // In a playlist each quality can have a sound of its own, all of them the same.
            let playing = entries
                .iter()
                .find(|entry| entry.selected && entry.kind() == Some(TrackKind::Video));
            let is_own = |entry: &&TrackEntry| {
                versions.is_none()
                    || entry.kind() != Some(TrackKind::Audio)
                    || entry.selected
                    || playing.map_or(true, |playing| entry.goes_with(playing))
            };
            return entries.iter().filter(is_own).filter_map(track).collect();
        };
        // A video site has every quality as a track, dozens in all. The picture's are for
        // `online`, and a language of the sound is one to the viewer.
        let of_sound = sounds.into_iter().filter_map(|sound| {
            let entry = entries
                .iter()
                .find(|entry| entry.kind() == Some(TrackKind::Audio) && entry.id == sound.track)?;
            Some(Track {
                title: sound.name,
                language: actions::language_tag(&sound.language).to_owned(),
                ..track(entry)?
            })
        });
        let others = entries.iter().filter(|entry| match entry.kind() {
            Some(TrackKind::Video) => entry.selected,
            kind => kind == Some(TrackKind::Subtitle),
        });
        of_sound.chain(others.filter_map(track)).collect()
    }

    /// What the open online video offers. `None` for anything else.
    pub fn online(&self) -> Option<Online> {
        let versions = lock(&self.shared.session).online.clone()?;
        let video = versions.video.as_ref();
        let (layout, is_layout_open) = match video.map(OnlineVideo::projection) {
            Some(Projection::Known(layout)) => (Some(layout), false),
            Some(Projection::Mesh) => {
                let layout = mesh_layout(&self.shared.mpv.text("video-params/stereo-in"));
                (layout, layout.is_none())
            }
            _ => (None, false),
        };
        let is_whole = versions.is_whole.load(Ordering::Relaxed);
        let playing = self.shared.whole("vid");
        let is_offered =
            |quality: &&Quality| is_whole || !quality.is_uncertain || quality.track == playing;
        Some(Online {
            qualities: versions
                .qualities
                .iter()
                .filter(is_offered)
                .cloned()
                .collect(),
            playing,
            layout,
            is_layout_open,
            preview: video.and_then(OnlineVideo::preview),
        })
    }

    /// Some qualities may break off after a minute, and are only offered once this has been checked:
    /// the byte to ask for, and what to set if it is served.
    pub fn uncertain(&self) -> Option<(Check, Arc<AtomicBool>)> {
        let versions = lock(&self.shared.session).online.clone()?;
        let is_uncertain = versions.qualities.iter().any(|own| own.is_uncertain);
        let check = versions.video.as_ref()?.check()?;
        is_uncertain.then(|| (check, Arc::clone(&versions.is_whole)))
    }

    /// Plays an online video in another quality from where it is. Without a track, in the best one
    /// within the limit.
    pub(crate) fn show_quality(
        &self,
        track: Option<i64>,
        limit: QualityLimit,
    ) -> Result<(), MpvError> {
        let Some(versions) = lock(&self.shared.session).online.clone() else {
            return Ok(());
        };
        match track.or_else(|| versions.best(limit)) {
            Some(track) => self.shared.show_track(track),
            None => Ok(()),
        }
    }

    /// The open item's chapters. Its length is asked for because mpv may not know it yet.
    pub fn chapters(&self, duration_ms: f64) -> Vec<Chapter> {
        let list = self.shared.mpv.text("chapter-list");
        chapters(serde_json::from_str(&list).unwrap_or_default(), duration_ms)
    }

    // ---- Discs ----

    /// The DVD or Blu-ray that is open. `None` when something else is.
    pub fn disc(&self) -> Option<Disc> {
        if !lock(&self.shared.session).is_disc() {
            return None;
        }
        let mpv = &self.shared.mpv;
        let current = mpv.number("current-edition").map(|id| id as u32);
        let in_menu = mpv.is_set("disc-menu-active");
        Some(Disc::read(&mpv.text("edition-list"), current, in_menu))
    }

    /// Plays a title of the disc, by its number.
    pub fn play_title(&self, number: u32) -> Result<(), MpvError> {
        let id = number.saturating_sub(1).to_string();
        let mpv = &self.shared.mpv;
        // For this disc only. The next one starts by itself.
        mpv.set_property("file-local-options/edition", &id)?;
        mpv.set_property("pause", "no")
    }

    pub fn open_disc_menu(&self) -> Result<(), MpvError> {
        let mpv = &self.shared.mpv;
        // On a DVD "menu" is the one of the film that plays, which few have.
        let is_dvd = mpv.text("path").starts_with("dvd");
        mpv.command(&["discnav", if is_dvd { "title-menu" } else { "menu" }])?;
        mpv.set_property("pause", "no")
    }

    /// Does what a key does in the disc's menu: `up`, `down`, `left`, `right`, `select` or `prev`.
    pub fn press_in_disc_menu(&self, key: &str) -> Result<(), MpvError> {
        let mpv = &self.shared.mpv;
        mpv.command(&["discnav", key])?;
        // What was chosen only starts while playing.
        if key == "select" {
            mpv.set_property("pause", "no")?;
        }
        Ok(())
    }

    /// Points at a place in the disc's menu, or clicks it. `x` and `y` go from 0 to 1 over the view.
    pub fn point_in_disc_menu(&self, x: f64, y: f64, click: bool) -> Result<(), MpvError> {
        let mpv = &self.shared.mpv;
        let of = |name: &str| mpv.number(&format!("osd-dimensions/{name}")).unwrap_or(0.0);
        let place = (
            place_in_picture(x, (of("w"), of("ml"), of("mr"))),
            place_in_picture(y, (of("h"), of("mt"), of("mb"))),
        );
        let (Some(x), Some(y)) = place else {
            return Ok(());
        };
        let action = if click { "mouse-click" } else { "mouse-move" };
        mpv.command(&["discnav", action, &x.to_string(), &y.to_string()])?;
        if click {
            mpv.set_property("pause", "no")?;
        }
        Ok(())
    }

    pub fn metadata(&self) -> Metadata {
        self.shared.metadata()
    }

    pub fn audio_devices(&self) -> Vec<AudioDevice> {
        let list = self.shared.mpv.text("audio-device-list");
        let mut devices: Vec<AudioDevice> = serde_json::from_str(&list).unwrap_or_default();
        devices.retain(|device| !device.name.is_empty());
        for device in &mut devices {
            if device.description.is_empty() {
                device.description.clone_from(&device.name);
            }
        }
        devices
    }

    /// Stops the player for good. No event comes after this returns, unless it is called from one.
    /// The render interface must have been let go of before the player itself is dropped.
    pub fn close(&self) {
        {
            let mut session = lock(&self.shared.session);
            session.closed = true;
            session.overlap = None;
            self.shared.load_changed.notify_all();
        }
        self.shared.place.close();
        self.shared.mpv.wake();
        let worker = lock(&self.worker).take();
        if let Some(worker) = worker {
            if worker.thread().id() != std::thread::current().id() {
                // It only fails if an event handler panicked, which was reported then.
                let _ = worker.join();
            }
        }
    }
}

impl Drop for Player {
    fn drop(&mut self) {
        self.close();
    }
}

impl NextSong {
    /// Whether mpv can go on to it by itself: a local song, or one whose address is known.
    fn can_follow(&self) -> bool {
        self.direct.is_some() || self.is_local()
    }

    fn is_local(&self) -> bool {
        formats::is_local_song(&self.path) && Path::new(&self.path).is_file()
    }

    fn source(&self) -> Source {
        Source::new(&self.path, None, self.direct.as_ref(), Kind::File)
    }
}

impl TrackEntry {
    fn kind(&self) -> Option<TrackKind> {
        match self.r#type.as_str() {
            "audio" => Some(TrackKind::Audio),
            "sub" => Some(TrackKind::Subtitle),
            "video" if !self.albumart => Some(TrackKind::Video),
            _ => None,
        }
    }
}

/// The sound to change to with a picture that has one of its own, in the language that plays.
fn sound_of<'a>(video: &TrackEntry, entries: &'a [TrackEntry]) -> Option<&'a TrackEntry> {
    let sounds = || {
        entries
            .iter()
            .filter(|entry| entry.kind() == Some(TrackKind::Audio))
    };
    if video.title.contains(" muxed-") {
        return sounds().find(|sound| sound.title == video.title);
    }
    let playing = sounds().find(|sound| sound.selected);
    if playing.is_some_and(|playing| playing.goes_with(video)) {
        return None;
    }
    let own = || sounds().filter(|sound| !sound.program_ids.is_empty() && sound.goes_with(video));
    match playing {
        Some(playing) => own()
            .find(|sound| sound.lang == playing.lang)
            .or_else(|| own().next()),
        // mpv chooses well between several by itself.
        None => own().next().filter(|_| own().count() == 1),
    }
}

fn listed(entries: &[TrackEntry], kind: TrackKind) -> Vec<Listed<'_>> {
    entries
        .iter()
        .filter(|entry| entry.kind() == Some(kind))
        .map(|entry| Listed {
            id: entry.id,
            title: &entry.title,
            language: &entry.lang,
            selected: entry.selected,
            width: entry.demux_w,
            height: entry.demux_h,
            fps: entry.demux_fps,
        })
        .collect()
}

impl Versions {
    fn best(&self, limit: QualityLimit) -> Option<i64> {
        let is_sphere = self
            .video
            .as_ref()
            .is_some_and(|video| video.projection() != Projection::Flat);
        let lines = match limit.lines {
            Some(lines) if limit.is_of_screen && is_sphere => {
                Some((lines * SPHERE_LINES).min(MOST_SPHERE_LINES).max(lines))
            }
            lines => lines,
        };
        versions::pick(&self.qualities, lines).map(|quality| quality.track)
    }
}

impl Session {
    fn is_disc(&self) -> bool {
        self.current.as_ref().is_some_and(|s| is_disc(&s.url))
    }

    fn close_item(&mut self) {
        self.open = false;
        self.over = true;
        self.sought = None;
    }

    /// Where the item is, going by where mpv says that it is.
    fn place(&mut self, said_ms: i64) -> i64 {
        let Some((sought_ms, since)) = self.sought else {
            return said_ms;
        };
        let is_there = (said_ms - sought_ms).abs() <= SEEK_REACH_MS;
        if is_there || since.elapsed() > SEEK_PATIENCE {
            self.sought = None;
            return said_ms;
        }
        sought_ms
    }
}

impl Source {
    fn new(path: &str, url: Option<&str>, direct: Option<&Direct>, kind: Kind) -> Self {
        let (url, options) = match direct {
            // Opened with the browser name its address is bound to, and without looking it up.
            Some(Direct { url, user_agent }) => {
                let agent = user_agent
                    .as_deref()
                    .filter(|agent| !agent.is_empty())
                    .map(|agent| format!(",user-agent=%{}%{agent}", agent.len()));
                let options = format!("ytdl=no{}", agent.unwrap_or_default());
                (url.as_str(), options)
            }
            None if kind == Kind::Music => {
                (url.unwrap_or(path), "ytdl-format=bestaudio/best".to_owned())
            }
            None => (url.unwrap_or(path), String::new()),
        };
        Self {
            path: path.to_owned(),
            url: stream::address_for(url).into_owned(),
            options,
        }
    }
}

/// What was meant for an item that is not open any more is passed over.
impl Deck for Shared {
    fn read(&self) -> (State, f64) {
        let state = self.state();
        // It stands still while a stream has to wait for more.
        let goes_on = state.playing && !self.mpv.is_set("core-idle");
        let speed = self.mpv.number("speed").filter(|speed| *speed > 0.0);
        (state, speed.filter(|_| goes_on).unwrap_or(0.0))
    }

    fn seek_in(&self, position_ms: i64, opened: u64) {
        if opened == self.opens.load(Ordering::SeqCst) {
            // As with every seek, a place that cannot be gone to is left.
            let _ = self.seek(position_ms);
        }
    }

    fn put_next(self: &Arc<Self>, next: Option<NextSong>, opened: u64) {
        if opened == self.opens.load(Ordering::SeqCst) {
            self.set_next(next);
        }
    }
}

impl Shared {
    fn set_next(self: &Arc<Self>, next: Option<NextSong>) {
        let shared = &**self;
        // The disk is asked before the lock is taken.
        let follows = next.as_ref().is_some_and(NextSong::can_follow);
        let mut session = lock(&shared.session);
        if session.closed {
            return;
        }
        session.next = next;
        session.next_waits = follows && session.crossfade.is_zero();
        shared.queue_next(&mut session);
        if session.smart_volume {
            if let Some(next) = &session.next {
                self.measure(&next.path);
            }
        }
    }

    fn state(&self) -> State {
        let mut session = lock(&self.session);
        if session.closed {
            return State::default();
        }
        let mpv = &self.mpv;
        // A menu has nowhere to seek to.
        let is_in_menu = session.is_disc() && mpv.is_set("disc-menu-active");
        let duration_ms = session.duration_ms.max(self.milliseconds("duration"));
        State {
            position_ms: session.place(self.milliseconds("time-pos")),
            duration_ms,
            playing: !mpv.is_set("pause") && !self.is_over(&session),
            seekable: mpv.is_set("seekable") && !is_in_menu,
        }
    }

    fn seek(&self, position_ms: i64) -> Result<(), MpvError> {
        let mut session = lock(&self.session);
        if !self.mpv.is_set("seekable") {
            return Ok(());
        }
        self.abandon_crossfade(&mut session)?;
        session.fade_out_check = Some(Instant::now() + SEEK_CHECK);
        self.go_to(position_ms)?;
        let end = match session.duration_ms {
            known if known > 0 => known,
            _ => i64::MAX,
        };
        session.sought = Some((position_ms.clamp(0, end), Instant::now()));
        Ok(())
    }

    // ---- Opening ----

    fn begin_load(&self, session: &mut Session, request: &LoadRequest) -> Result<(), MpvError> {
        self.end_crossfade(session);
        self.set(session, "referrer", &request.referrer);
        let source = Source::new(
            &request.path,
            request.url.as_deref(),
            request.direct.as_ref(),
            request.kind,
        );
        if let (Kind::Disc, Some(device)) = (request.kind, &request.device) {
            if source.url.starts_with("bd") {
                self.set(session, "bluray-device", device);
            } else if source.url.starts_with("dvd") {
                self.set(session, "dvd-device", device);
            }
            let menu = if request.disc_menu { "yes" } else { "no" };
            self.set(session, "disc-menu", menu);
        }
        // Every quality of an online video is then a track to switch to. A disc keeps its titles apart.
        let is_flat = request.kind == Kind::Stream;
        self.set(
            session,
            "flatten-editions",
            if is_flat { "yes" } else { "no" },
        );
        let disc = matches!(request.kind, Kind::Disc | Kind::AudioCd);
        // Reading a scratched disc can stall briefly, so its sound gets a larger buffer, and it is
        // read ahead like a stream. "auto" does so for network sources only.
        let buffer = if request.kind == Kind::AudioCd {
            "0.5"
        } else {
            "0.05"
        };
        self.set(session, "audio-buffer", buffer);
        self.set(session, "cache", if disc { "yes" } else { "auto" });
        if let Some(languages) = &request.audio_languages {
            self.set(session, "alang", languages);
        }
        if let Some(languages) = &request.subtitle_languages {
            self.set(session, "slang", languages);
        }
        self.set_paused(request.paused)?;

        if request.kind == Kind::File && !session.crossfade.is_zero() {
            self.start_fade(session, 0.0, 1.0, session.crossfade);
        }
        self.apply_volume(session)?;

        // The song may be open in the playlist already.
        let ready = session.incoming.take().filter(|incoming| {
            incoming.due.is_none()
                && !request.paused
                && request.position_ms == 0
                && same_file(&incoming.source.path, &request.path)
        });
        session.next_waits = false;
        let entry = match ready {
            Some(incoming) if self.mpv.command(&["playlist-next"]).is_ok() => incoming.entry,
            _ => self.send(&source, "replace")?,
        };
        session.current = Some(source);
        session.open = false;
        session.over = false;
        session.duration_ms = 0;
        session.online = None;
        session.quality = (request.kind == Kind::Stream).then_some(request.quality);
        session.entry = entry;
        session.loading = Some(Loading {
            ticket: session.load_ticket,
            entry,
            result: None,
        });
        Ok(())
    }

    fn finish_load(
        &self,
        session: &mut Session,
        request: &LoadRequest,
    ) -> Result<Loaded, MpvError> {
        let mut features = self.features();
        if request.kind == Kind::Stream {
            // Only the sound of a video was asked for.
            if session.online.is_some() && self.mpv.text("vid") == "no" {
                features.video = 0;
            }
        }
        if request.position_ms > 0 && features.seekable {
            self.go_to(request.position_ms)?;
            session.sought = Some((request.position_ms, Instant::now()));
        }
        self.set_paused(request.paused)?;
        Ok(Loaded {
            features,
            metadata: self.metadata(),
            direct_problem: None,
        })
    }

    /// Finds out which versions of a stream there are, and starts with the right one. This is before
    /// mpv connects to any of them.
    fn find_versions(&self, session: &mut Session, limit: QualityLimit) {
        // mpv gives the text as a JSON string, quotes and all.
        let answer = serde_json::from_str::<String>(&self.mpv.text(ONLINE_ANSWER));
        let video = answer.ok().and_then(|answer| OnlineVideo::parse(&answer));
        // Close to a megabyte, and not needed again.
        let _ = self.mpv.command(&["del", ONLINE_ANSWER]);
        let qualities = {
            let entries = self.track_list();
            qualities(video.as_ref(), &listed(&entries, TrackKind::Video))
        };
        if video.is_none() && qualities.len() < 2 {
            return;
        }
        if let Some((language, url)) = video.as_ref().and_then(OnlineVideo::heard_captions) {
            // Looked up only when they are chosen.
            let address = format!(
                "edl://!no_clip;!delay_open,media_type=sub,codec=subrip;%{}%{url}",
                url.len()
            );
            // A video plays without them just as well.
            let _ = self
                .mpv
                .command(&["sub-add", &address, "auto", HEARD_CAPTIONS, language]);
        }
        let versions = Versions {
            video,
            qualities,
            is_whole: Arc::default(),
        };
        if let Some(track) = self.first_sound(&versions) {
            let _ = self.mpv.set_property(OPENING_SOUND, &track.to_string());
        }
        let is_shown = self.mpv.text("vid") != "no";
        if let Some(track) = versions.best(limit).filter(|_| is_shown) {
            // mpv goes on with its own choice if this fails.
            let _ = self.select(track, OPENING_PICTURE, OPENING_SOUND);
        }
        session.online = Some(Arc::new(versions));
    }

    /// The sound to start with: the first wanted language there is, or the one the video was made in.
    fn first_sound(&self, versions: &Versions) -> Option<i64> {
        if self.mpv.text("aid") == "no" {
            return None;
        }
        let entries = self.track_list();
        let video = versions.video.as_ref()?;
        let sounds = video.sounds(&listed(&entries, TrackKind::Audio));
        let main = |language: &str| language.split('-').next().unwrap_or("").to_owned();
        let wanted = self.mpv.text("alang");
        wanted
            .split(',')
            .filter(|language| !language.is_empty())
            .find_map(|language| {
                sounds
                    .iter()
                    .find(|sound| main(&sound.language) == main(language))
            })
            .or_else(|| sounds.first())
            .map(|sound| sound.track)
    }

    /// Shows another picture track of an online video.
    fn show_track(&self, track: i64) -> Result<(), MpvError> {
        if self.whole("vid") == track {
            return Ok(());
        }
        self.prepare_for_video(Some(track));
        self.select(track, "vid", "aid")
    }

    /// Selects a picture track by setting these.
    fn select(&self, track: i64, picture: &str, sound: &str) -> Result<(), MpvError> {
        let entries = self.track_list();
        self.mpv.set_property(picture, &track.to_string())?;
        // Its sound comes along where they are one file, or both files would be loaded.
        let own = entries
            .iter()
            .find(|entry| entry.kind() == Some(TrackKind::Video) && entry.id == track)
            .and_then(|video| sound_of(video, &entries));
        match own {
            Some(own) => self.mpv.set_property(sound, &own.id.to_string()),
            None => Ok(()),
        }
    }

    fn track_list(&self) -> Vec<TrackEntry> {
        serde_json::from_str(&self.mpv.text("track-list")).unwrap_or_default()
    }

    /// Hands an item to mpv and gives the id of its playlist entry.
    fn send(&self, source: &Source, mode: &str) -> Result<i64, MpvError> {
        if source.options.is_empty() {
            self.mpv.command(&["loadfile", &source.url, mode])?;
        } else {
            self.mpv
                .command(&["loadfile", &source.url, mode, "-1", &source.options])?;
        }
        let last = self.whole("playlist-count") - 1;
        Ok(self.whole(&format!("playlist/{last}/id")))
    }

    /// Back to nothing being open.
    fn reset(&self, session: &mut Session) {
        self.end_crossfade(session);
        session.loading = None;
        session.incoming = None;
        session.next_waits = false;
        session.close_item();
        session.duration_ms = 0;
        // Only fails when mpv is gone, and then there is nothing to stop.
        let _ = self.mpv.command(&["stop"]);
    }

    // ---- Following on without a gap ----

    /// Puts the next song in mpv's playlist, or takes out one that is not next any more.
    fn queue_next(&self, session: &mut Session) {
        // While mpv is moving on, or a crossfade is, the playlist is left alone.
        let moving = session.incoming.as_ref().is_some_and(|i| i.due.is_some());
        if moving || session.overlap.is_some() {
            return;
        }
        let wanted = session.next.as_ref().filter(|_| session.next_waits);
        if let Some(incoming) = &session.incoming {
            let still_next = session.crossfade.is_zero()
                && session
                    .next
                    .as_ref()
                    .is_some_and(|next| next.path == incoming.source.path);
            if still_next {
                session.next_waits = false;
                return;
            }
        } else if wanted.is_none() || self.is_over(session) {
            return;
        }
        let source = wanted.map(NextSong::source);
        session.incoming = None;
        session.next_waits = false;
        // This keeps the entry that is playing.
        if self.mpv.command(&["playlist-clear"]).is_err() {
            return;
        }
        if let Some(source) = source {
            // Should it fail, the shell opens the song when this one is over.
            if let Ok(entry) = self.send(&source, "append") {
                session.incoming = Some(Incoming {
                    source,
                    entry,
                    due: None,
                });
            }
        }
    }

    // ---- Crossfade ----

    fn start_fade(&self, session: &mut Session, from: f64, to: f64, length: Duration) {
        let now = Instant::now();
        session.gain = from;
        session.fade = Some(Fade {
            from,
            to,
            started: now,
            length: length.max(Duration::from_millis(1)),
            tick: now,
        });
    }

    /// Fades the current item out if it is about to end, with the next one coming in if it can.
    fn check_fade_out(&self, session: &mut Session, now: Instant) {
        session.fade_out_check = None;
        let idle = !session.open || session.loading.is_some();
        if session.crossfade.is_zero() || session.fading_out || session.fade.is_some() || idle {
            return;
        }
        if self.mpv.is_set("seeking") {
            session.fade_out_check = Some(now + SEEK_CHECK);
            return;
        }
        let duration = session.duration_ms.max(self.milliseconds("duration"));
        let left = duration - self.milliseconds("time-pos");
        if duration <= 0 || left <= 0 || self.mpv.is_set("pause") {
            session.fade_out_check = Some(now + FADE_OUT_CHECK);
            return;
        }
        let left = Duration::from_millis(left.unsigned_abs());
        if left > session.crossfade {
            session.fade_out_check = Some(now + FADE_OUT_CHECK.min(left - session.crossfade));
            return;
        }
        session.fading_out = true;
        session.overlap = self.overlap(session, now + left);
        self.start_fade(session, session.gain, 0.0, left);
    }

    fn overlap(&self, session: &Session, swap_at: Instant) -> Option<Overlap> {
        let next = session.next.as_ref().filter(|next| next.is_local())?;
        let known = self.meter.as_ref().and_then(|m| m.known_gain(&next.path));
        let (ceiling, preamp) = (VOLUME_CEILING.to_string(), decibels(REPLAY_GAIN_PREAMP));
        let fallback = decibels(known.unwrap_or(0.0));
        let mut options = vec![
            ("config", "no"),
            ("terminal", "no"),
            ("video", "no"),
            ("input-default-bindings", "no"),
            ("volume-max", ceiling.as_str()),
            ("volume", "0"),
            ("replaygain", replay_gain(session.smart_volume)),
            ("replaygain-preamp", preamp.as_str()),
            ("replaygain-fallback", fallback.as_str()),
        ];
        // The two are heard together, so on the same device.
        let output = ["ao", "audio-device"].map(|name| (name, self.mpv.text(name)));
        for (name, value) in &output {
            if !value.is_empty() {
                options.push((name, value));
            }
        }
        let mpv = Mpv::new(&self.library, &options, &[("osc", "no"), ("ytdl", "no")]).ok()?;
        mpv.command(&["loadfile", &next.path]).ok()?;
        Some(Overlap {
            mpv,
            path: next.path.clone(),
            swap_at: Some(swap_at),
        })
    }

    /// The outgoing song is silent: this player takes the incoming one over from the second.
    fn swap(&self, session: &mut Session) {
        let Some(overlap) = &mut session.overlap else {
            return;
        };
        overlap.swap_at = None;
        let position = overlap.mpv.number("time-pos").unwrap_or(0.0);
        let mut source = Source::new(&overlap.path, None, None, Kind::File);
        source.options = format!("start={position:.3}");
        session.fade = None;
        session.gain = 0.0;
        let sent = self
            .apply_volume(session)
            .and_then(|()| self.send(&source, "replace"));
        source.options.clear();
        match sent {
            Ok(entry) => {
                session.entry = entry;
                session.open = false;
                session.incoming = Some(Incoming {
                    source,
                    entry,
                    due: Some(Instant::now() + LOAD_TIMEOUT),
                });
            }
            Err(_) => {
                // The song that was fading then ends by itself, and the shell opens the next.
                self.end_crossfade(session);
            }
        }
    }

    /// Drops whatever is fading, and gives the current item its full volume back.
    fn end_crossfade(&self, session: &mut Session) {
        session.overlap = None;
        session.fade = None;
        session.fading_out = false;
        session.fade_out_check = None;
        session.easing = None;
        session.gain = 1.0;
    }

    fn abandon_crossfade(&self, session: &mut Session) -> Result<(), MpvError> {
        if session.overlap.is_some() || session.fading_out {
            self.end_crossfade(session);
            self.apply_volume(session)?;
        }
        session.fade_out_check = Some(Instant::now());
        self.mpv.wake();
        Ok(())
    }

    fn apply_volume(&self, session: &Session) -> Result<(), MpvError> {
        let level = |gain: f64| {
            let volume = (f64::from(session.volume) * gain).round();
            volume
                .clamp(0.0, f64::from(100 + session.boost))
                .to_string()
        };
        self.mpv.set_property("volume", &level(session.gain))?;
        if let Some(overlap) = &session.overlap {
            overlap
                .mpv
                .set_property("volume", &level(1.0 - session.gain))?;
        }
        Ok(())
    }

    // ---- Smart volume ----

    /// Called as each file is opened, before it is heard. mpv uses this gain only when the file has
    /// no `ReplayGain` tags of its own.
    fn apply_song_gain(self: &Arc<Self>, session: &Session) {
        if !session.smart_volume {
            self.set_song_gain(0.0);
            return;
        }
        let Some(path) = session.current.as_ref().map(|source| &source.path) else {
            return;
        };
        let Some(meter) = self.meter.as_ref().filter(|_| formats::is_local_song(path)) else {
            return;
        };
        if let Some(gain) = meter.known_gain(path) {
            self.set_song_gain(gain);
        } else if self
            .mpv
            .text("current-tracks/audio/replaygain-track-gain")
            .is_empty()
        {
            self.measure(path);
        }
    }

    /// Only for the open file: mpv puts the option back when it moves on.
    fn set_song_gain(&self, gain_db: f64) {
        // Without it the song plays at its own level.
        let _ = self
            .mpv
            .set_property("file-local-options/replaygain-fallback", &decibels(gain_db));
    }

    /// The next song is measured while this one plays, so its gain is there from its first note.
    fn measure(self: &Arc<Self>, path: &str) {
        let Some(meter) = self.meter.as_ref().filter(|_| formats::is_local_song(path)) else {
            return;
        };
        let (player, wanted_path) = (Arc::downgrade(self), path.to_owned());
        let is_wanted = move || {
            Weak::upgrade(&player).is_some_and(|player| {
                let session = lock(&player.session);
                let current = session.current.as_ref().map(|source| &source.path);
                let next = session.next.as_ref().map(|next| &next.path);
                !session.closed
                    && session.smart_volume
                    && (current == Some(&wanted_path) || next == Some(&wanted_path))
            })
        };
        let (player, measured_path) = (Arc::downgrade(self), path.to_owned());
        let measured = move |gain_db| {
            let Some(player) = Weak::upgrade(&player) else {
                return;
            };
            let mut session = lock(&player.session);
            // The next song gets its gain when it is opened.
            let playing = session.current.as_ref().map(|source| &source.path);
            if playing != Some(&measured_path) {
                return;
            }
            session.easing = Some(Easing {
                path: measured_path,
                gain_db,
                step: 0,
                tick: Instant::now(),
            });
            drop(session);
            player.mpv.wake();
        };
        meter.measure(path, is_wanted, measured);
    }

    // ---- The player's own thread ----

    fn run(self: &Arc<Self>) {
        let mut events = Vec::new();
        loop {
            let wait = {
                let mut session = lock(&self.session);
                if session.closed {
                    return;
                }
                self.run_timers(&mut session, &mut events)
            };
            if events.is_empty() {
                let event = self.mpv.wait_event(wait);
                if event == MpvEvent::Shutdown {
                    return;
                }
                if let MpvEvent::Opened(number) = event {
                    let track = self.choose_versions(&mut lock(&self.session));
                    self.prepare_for_video(track);
                    self.mpv.go_on(number);
                    continue;
                }
                let mut session = lock(&self.session);
                if session.closed {
                    return;
                }
                self.handle(&mut session, event, &mut events);
            }
            // Raised without the lock, because a shell answers by calling the player.
            for event in events.drain(..) {
                if lock(&self.session).closed {
                    return;
                }
                if matches!(event, Event::Advanced { .. }) {
                    self.place.refresh(self);
                }
                (self.events)(event);
            }
        }
    }

    /// Chooses what to play of an online video that was just opened. This is its picture track.
    fn choose_versions(&self, session: &mut Session) -> Option<i64> {
        // What was open before can still announce itself.
        if session.playing_entry < session.entry {
            return None;
        }
        let limit = session.quality.take()?;
        self.find_versions(session, limit);
        let versions = session.online.as_ref()?;
        versions.best(limit)
    }

    /// Fits what decodes and draws a video to its size, before either starts.
    ///
    /// Each thread of a decoder holds pictures of its own, and mpv starts one for every core: over
    /// 400 MB for a 4K video on a large processor. Only as many are started as the video needs.
    /// Without a track, for the largest there is.
    fn prepare_for_video(&self, track: Option<i64>) {
        let of = |track: i64, name: &str| {
            let name = format!("track-list/{track}/{name}");
            self.mpv.number(&name).unwrap_or(0.0)
        };
        let videos: Vec<(f64, f64)> = (0..self.whole("track-list/count"))
            .filter(|&own| self.mpv.text(&format!("track-list/{own}/type")) == "video")
            .filter(|&own| track.map_or(true, |track| of(own, "id") as i64 == track))
            .map(|track| {
                let pixels = of(track, "demux-w") * of(track, "demux-h");
                (pixels, of(track, "demux-fps"))
            })
            .collect();
        let threads = videos
            .iter()
            .map(|&(pixels, fps)| decoder_threads(pixels, fps))
            .max()
            .unwrap_or(0);
        // Without these, the video is decoded and drawn as mpv would by itself.
        let _ = self.mpv.set_property(DECODER_THREADS, &threads.to_string());

        // One chosen by hand is left alone.
        if matches!(self.mpv.text(CHROMA_SCALER).as_str(), "" | "bilinear") {
            let is_large = videos.iter().any(|&(pixels, _)| pixels > LARGE_PICTURE);
            let _ = self
                .mpv
                .set_property(CHROMA_SCALER, if is_large { "bilinear" } else { "" });
        }
    }

    fn handle(self: &Arc<Self>, session: &mut Session, event: MpvEvent, out: &mut Vec<Event>) {
        match event {
            MpvEvent::Started(entry) => session.playing_entry = entry,
            MpvEvent::FileLoaded => {
                self.file_loaded(session, out);
                out.extend(self.video_size());
            }
            MpvEvent::VideoReconfig => out.extend(self.video_size()),
            MpvEvent::Ended(entry) => {
                let crossfading = session
                    .overlap
                    .as_ref()
                    .is_some_and(|overlap| overlap.swap_at.is_some());
                if entry < session.entry || crossfading {
                    return;
                }
                if let Some(incoming) = &mut session.incoming {
                    incoming.due = Some(Instant::now() + FOLLOW_ON_TIMEOUT);
                } else {
                    session.close_item();
                    out.push(Event::Completed);
                }
            }
            MpvEvent::Broken(entry, error) => self.broken(session, entry, error, out),
            MpvEvent::Shutdown | MpvEvent::Opened(_) | MpvEvent::Other => {}
        }
    }

    fn file_loaded(self: &Arc<Self>, session: &mut Session, out: &mut Vec<Event>) {
        let entry = session.playing_entry;
        if entry < session.entry {
            return;
        }
        let arrived = session.incoming.take_if(|incoming| entry >= incoming.entry);
        if let Some(incoming) = arrived {
            // Cleared before the change is announced: the shell answers it with the next song.
            session.next = None;
            session.next_waits = false;
            session.entry = incoming.entry;
            out.push(Event::Advanced {
                path: incoming.source.path.clone(),
            });
            session.current = Some(incoming.source);
            session.online = None;
            session.fading_out = false;
            if session.overlap.is_some() {
                self.start_fade(session, 0.0, 1.0, HAND_OVER);
            }
        }
        if let Some(loading) = &mut session.loading {
            if entry >= loading.entry && loading.result.is_none() {
                loading.result = Some(Ok(()));
                self.load_changed.notify_all();
            }
        }
        session.open = true;
        session.over = false;
        session.sought = None;
        // The menu, the film and the extras of a disc each have a length of their own.
        session.duration_ms = if session.is_disc() {
            0
        } else {
            self.milliseconds("duration")
        };
        session.easing = None;
        session.fade_out_check = Some(Instant::now());
        if session.smart_volume {
            self.apply_song_gain(session);
        }
        self.queue_next(session);
    }

    fn broken(&self, session: &mut Session, entry: i64, error: MpvError, out: &mut Vec<Event>) {
        if entry < session.entry {
            return;
        }
        let message = match error {
            MpvError::Api(_, text) => text,
            other => other.to_string(),
        };
        if let Some(loading) = &mut session.loading {
            if entry >= loading.entry {
                if loading.result.is_none() {
                    loading.result = Some(Err(message));
                    self.load_changed.notify_all();
                }
                return;
            }
        }
        session.close_item();
        if session.incoming.take_if(|i| entry >= i.entry).is_some() {
            // The shell opens the song itself, and finds out what is wrong with it.
            self.end_crossfade(session);
            let _ = self.apply_volume(session);
            out.push(Event::Completed);
            return;
        }
        out.push(Event::Failed {
            path: session
                .current
                .as_ref()
                .map(|source| source.path.clone())
                .unwrap_or_default(),
            message,
        });
    }

    /// Does what is due, and gives how many seconds may pass until the next thing is; negative for
    /// as long as it takes.
    fn run_timers(&self, session: &mut Session, out: &mut Vec<Event>) -> f64 {
        let now = Instant::now();
        if let Some(fade) = session.fade.as_mut().filter(|fade| fade.tick <= now) {
            let part = (now - fade.started).as_secs_f64() / fade.length.as_secs_f64();
            fade.tick = now + FADE_STEP;
            session.gain = fade.from + (fade.to - fade.from) * part.min(1.0);
            if part >= 1.0 {
                session.fade = None;
                // Handed over: the second player is silent now.
                session.overlap.take_if(|o| o.swap_at.is_none());
                session.fade_out_check = Some(now);
            }
            let _ = self.apply_volume(session);
        }
        let swap_at = session.overlap.as_ref().and_then(|o| o.swap_at);
        if swap_at.is_some_and(|at| at <= now) {
            self.swap(session);
        }
        let late = |incoming: &mut Incoming| incoming.due.is_some_and(|due| due <= now);
        if session.incoming.take_if(late).is_some() {
            self.end_crossfade(session);
            session.close_item();
            out.push(Event::Completed);
        }
        self.ease(session, now);
        if session.fade_out_check.is_some_and(|at| at <= now) {
            self.check_fade_out(session, now);
        }

        [
            session.fade.as_ref().map(|fade| fade.tick),
            session.overlap.as_ref().and_then(|o| o.swap_at),
            session.incoming.as_ref().and_then(|i| i.due),
            session.easing.as_ref().map(|easing| easing.tick),
            session.fade_out_check,
        ]
        .into_iter()
        .flatten()
        .min()
        .map_or(-1.0, |at| at.saturating_duration_since(now).as_secs_f64())
    }

    fn ease(&self, session: &mut Session, now: Instant) {
        let playing = session.current.as_ref().map(|source| &source.path);
        let Some(easing) = &mut session.easing else {
            return;
        };
        if !session.smart_volume || playing != Some(&easing.path) {
            session.easing = None;
        } else if easing.tick <= now {
            easing.step += 1;
            easing.tick = now + GAIN_STEP;
            self.set_song_gain(easing.gain_db * f64::from(easing.step) / f64::from(GAIN_STEPS));
            if easing.step >= GAIN_STEPS {
                session.easing = None;
            }
        }
    }

    // ---- Reading and setting properties ----

    /// Sets a property unless it already has the value. An unsupported one is no reason not to play.
    fn set(&self, session: &mut Session, name: &'static str, value: &str) {
        // Unset ones are empty, or as in `OPTIONAL`.
        let first = || {
            OPTIONAL
                .iter()
                .find(|(n, _)| *n == name)
                .map_or("", |o| o.1)
        };
        let known = session.set.get(name).map_or_else(first, String::as_str);
        if known != value && self.mpv.set_property(name, value).is_ok() {
            session.set.insert(name, value.to_owned());
        }
    }

    fn set_paused(&self, paused: bool) -> Result<(), MpvError> {
        self.mpv
            .set_property("pause", if paused { "yes" } else { "no" })
    }

    fn go_to(&self, position_ms: i64) -> Result<(), MpvError> {
        let seconds = Duration::from_millis(position_ms.max(0).unsigned_abs()).as_secs_f64();
        self.mpv.set_property("time-pos", &seconds.to_string())
    }

    fn milliseconds(&self, name: &str) -> i64 {
        (self.mpv.number(name).unwrap_or(0.0).max(0.0) * 1000.0).round() as i64
    }

    fn whole(&self, name: &str) -> i64 {
        self.mpv.number(name).unwrap_or(0.0) as i64
    }

    fn is_over(&self, session: &Session) -> bool {
        session.over || self.mpv.is_set("idle-active")
    }

    fn video_size(&self) -> Option<Event> {
        let (mut width, mut height) = (self.whole("dwidth"), self.whole("dheight"));
        if width <= 0 || height <= 0 {
            return None;
        }
        if matches!(self.whole("video-out-params/rotate"), 90 | 270) {
            std::mem::swap(&mut width, &mut height);
        }
        Some(Event::VideoSize { width, height })
    }

    fn track_prefixes(&self) -> impl Iterator<Item = String> {
        (0..self.whole("track-list/count")).map(|index| format!("track-list/{index}/"))
    }

    fn track_kind(&self, prefix: &str) -> Option<TrackKind> {
        match self.mpv.text(&format!("{prefix}type")).as_str() {
            "audio" => Some(TrackKind::Audio),
            "sub" => Some(TrackKind::Subtitle),
            "video" if !self.mpv.is_set(&format!("{prefix}albumart")) => Some(TrackKind::Video),
            _ => None,
        }
    }

    fn features(&self) -> Features {
        let mut features = Features {
            chapters: self.whole("chapter-list/count").max(0) as u32,
            seekable: self.mpv.is_set("seekable"),
            ..Features::default()
        };
        for prefix in self.track_prefixes() {
            match self.track_kind(&prefix) {
                Some(TrackKind::Audio) => features.audio += 1,
                Some(TrackKind::Subtitle) => features.subtitles += 1,
                Some(TrackKind::Video) => features.video += 1,
                None => {}
            }
        }
        let Features {
            audio,
            video,
            subtitles,
            chapters,
            seekable,
            ..
        } = features;
        features.bits = actions::features(audio, video, subtitles, chapters, seekable);
        features
    }

    fn metadata(&self) -> Metadata {
        // A video site has dozens of tracks, and all but those that play are other versions.
        let is_online = !self.mpv.text(ONLINE_STATUS).is_empty();
        let describe = |prefix: String| {
            if is_online && !self.mpv.is_set(&format!("{prefix}selected")) {
                return None;
            }
            let kind = self.mpv.text(&format!("{prefix}type"));
            let codec = self.mpv.text(&format!("{prefix}codec"));
            match (kind.is_empty(), codec.is_empty()) {
                (true, _) => None,
                (false, true) => Some(kind),
                (false, false) => Some(format!("{kind}: {codec}")),
            }
        };
        let (path, title) = (self.mpv.text("path"), self.mpv.text("metadata/title"));
        let is_disc = is_disc(&path);
        Metadata {
            title: if is_disc {
                source::title_of_label(&title)
            } else {
                title
            },
            // Without a label mpv calls a disc by its address.
            media_title: stream::name_for(&path)
                .or(is_disc.then(String::new))
                .unwrap_or_else(|| self.mpv.text("media-title")),
            artist: self.mpv.text("metadata/artist"),
            album: self.mpv.text("metadata/album"),
            tracks: self.track_prefixes().filter_map(describe).collect(),
        }
    }
}

fn crossfade(seconds: u32) -> Duration {
    Duration::from_secs(seconds.min(LONGEST_CROSSFADE_SECONDS).into())
}

fn replay_gain(on: bool) -> &'static str {
    if on {
        "track"
    } else {
        "no"
    }
}

fn decibels(value: f64) -> String {
    format!("{value:.2}")
}

fn same_file(a: &str, b: &str) -> bool {
    if cfg!(windows) {
        a.to_lowercase() == b.to_lowercase()
    } else {
        a == b
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_picture_brings_its_own_sound() {
        let entry = |id, kind: &str, lang: &str, selected, programs: &[i64]| TrackEntry {
            id,
            r#type: kind.into(),
            lang: lang.into(),
            selected,
            program_ids: programs.to_vec(),
            ..TrackEntry::default()
        };
        let picture = entry(2, "video", "", false, &[1]);
        let mut entries = vec![
            entry(1, "audio", "en", false, &[0]),
            entry(2, "audio", "de", true, &[0]),
            entry(3, "audio", "en", false, &[1]),
            entry(4, "audio", "de", false, &[1]),
        ];
        let own = |entries: &[TrackEntry]| sound_of(&picture, entries).map(|sound| sound.id);
        assert_eq!(own(&entries), Some(4));
        entries[1].selected = false;
        assert_eq!(own(&entries), None);
        // One that all pictures share goes on.
        entries[1].selected = true;
        entries[1].program_ids.clear();
        assert_eq!(own(&entries), None);
    }
}
