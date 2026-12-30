//! Apple Music and Spotify songs, played in full by the service's own web player. It runs out of
//! sight in a web view, where the browser streams and decrypts the sound; the shell only opens the
//! view, runs the scripts it is given there, and passes on what the page says. When the view is
//! opened and closed, who is signed in to it, and what is playing, is decided here.

use std::collections::HashMap;
use std::future::Future;
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

use serde::{Deserialize, Serialize};
use serde_json::Value;
use url::Url;

use super::direct::DirectOrder;
use super::sessions::Session;
use super::soloist::Opening;
use super::{now_ms, Client, Response};
use crate::playback::web::{linear_gain, Toggle, WebService, WebSession, WebState};
use crate::streaming::apple::link::{
    is_library_id, queue_path, song_id_of, station_id_of, DEFAULT_STOREFRONT,
};
use crate::streaming::apple::plays::Happened;
use crate::streaming::apple::{bridge as apple_bridge, token};
use crate::streaming::model::Provider;
use crate::streaming::spotify::{bridge as spotify_bridge, playable_id};
use crate::tasks::{both, lock, Shared, Task};

const START_PATIENCE_MS: u64 = 45_000;
const LOAD_PATIENCE_MS: u64 = 30_000;
const LOOKUP_PATIENCE_MS: u64 = 10_000;
/// The app's window gets to come up first. After that, a listener can pick a song at any moment.
const WARM_UP_AFTER_MS: u64 = 700;
/// The view takes a few hundred megabytes, so it is closed once nothing has used it for a while.
/// The listener may only be picking another song, and opening takes seconds, so not at once.
const IDLE_MS: u64 = 40_000;
/// A song that is this far from where it was thought to be was moved.
const NOTICEABLE_MS: i64 = 1_500;
/// As above, for Spotify's page when it only renews the sign-in and Soloist plays the songs.
const RENEWED_IDLE_MS: u64 = 3_000;
/// How long after a song has started the other service's view is closed.
const OTHER_AFTER_MS: u64 = 5_000;
/// How long before a song ends the other service gets ready for its own that comes next. It takes a
/// few seconds, and both together take a lot of memory.
const OPEN_BEFORE_MS: i64 = 25_000;
/// The song can be moved or paused while its end is waited for, so it is looked at this often.
const LOOK_AGAIN_MS: i64 = 10_000;
/// How long a song is paused before its player is closed. It is opened again where it was.
const PAUSED_MS: u64 = 300_000;
/// How long before a Spotify sign-in runs out the page is opened to renew it.
const RENEWAL_MARGIN_MS: i64 = 120_000;
/// Apple's web app hands out developer tokens that last weeks. It is opened again a while before
/// the saved one runs out.
const RENEW_TOKEN_BEFORE_S: i64 = 7 * 24 * 3600;

/// A text file on Apple's site: `MusicKit` needs the site's origin and cookies, not its web app,
/// which takes far more memory.
const LIGHT_PAGE: &str = "https://music.apple.com/robots.txt";
const SPOTIFY_PAGE: &str = "https://open.spotify.com/";
/// Likewise for the small player Spotify makes for other sites to embed.
const SPOTIFY_LIGHT_PAGE: &str = "https://open.spotify.com/robots.txt";
/// How long Spotify's web app is used once the light page has not worked.
const WEB_APP_FOR: Duration = Duration::from_secs(30 * 60);
/// How often, and how many times, a page is asked whether it has renewed the sign-in.
const RENEWED_EVERY_MS: u64 = 250;
const RENEWED_CHECKS: usize = 40;

/// Nobody sees the page, so it is not laid out or painted. Its scripts, and the sound they play,
/// go on.
const HIDE_PAGE: &str = "if (window.top === window) {
    const sheet = new CSSStyleSheet();
    sheet.replaceSync('body { display: none !important; }');
    document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
}
";

/// What the shell does with a player's web view.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase", tag = "kind")]
pub enum Order {
    /// Open the view at `url`, with `script` run in every page before the page's own scripts.
    /// Answered with a status of 200 once it is on its way there, or of 0 and the reason in words.
    Start { url: String, script: String },
    /// Go to `url`, also when the view is there already.
    Go { url: String },
    /// Run `script` in the page, after those before it. When the order has an id it is answered, as
    /// `Start` is. `starts_item` is set for the one that starts a song.
    #[serde(rename_all = "camelCase")]
    Run { script: String, starts_item: bool },
    /// Close the view and let go of its memory.
    Close,
}

/// What the shell hears from a player.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase", tag = "kind")]
pub enum PlayerEvent {
    /// The song has finished.
    Completed,
    /// The player broke down, for the reason in `detail`.
    Failed { detail: String },
    /// The service only played a clip of the song, which was stopped.
    PreviewOnly,
    /// A station has moved on to another song.
    NowPlaying { song: NowPlaying },
    /// The listener has put a song on from another of Spotify's apps.
    Remote {
        song: NowPlaying,
        /// It plays on another device, and is only shown and controlled here.
        #[serde(rename = "isElsewhere")]
        is_elsewhere: bool,
    },
    /// The listener's Spotify devices are not the ones they were, or another is active.
    Devices,
    /// The listener has changed what comes next in one of Spotify's apps.
    Queue,
    /// The song was paused, resumed or moved from somewhere else than here.
    Changed,
}

/// The song a station is on.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct NowPlaying {
    /// The station's place in the queue.
    pub path: String,
    pub title: String,
    pub artist: String,
    pub album: String,
    pub artwork_url: Option<String>,
}

/// Why an item was not opened. The shell has the words for each.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum PlayerProblem {
    /// Not something this service's player plays.
    NotSupported,
    /// The web view could not be opened.
    NoView,
    /// The page took too long to get ready.
    NotStarted,
    /// The listener has to sign in again.
    SignIn,
    /// The item took too long to start.
    TooSlow,
    /// The station would not play, and nothing else can play it.
    StationFailed,
    /// The song would not play here; another source can play it.
    SongFailed,
    /// No song can play here, such as without Spotify Premium; another source can play it.
    Unavailable,
}

impl PlayerProblem {
    /// Whether another source can play what this service's player could not. Spotify has no stations, so
    /// what is slow there is always a song.
    fn plays_elsewhere(self, provider: Option<Provider>) -> bool {
        match self {
            Self::SongFailed | Self::Unavailable => true,
            Self::TooSlow => provider == Some(Provider::Spotify),
            _ => false,
        }
    }
}

/// An item that was opened, or why it was not.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct PlayerOpened {
    pub title: String,
    pub artist: String,
    pub album: String,
    pub problem: Option<PlayerProblem>,
    /// What the service said about the problem.
    pub detail: String,
    /// Whether another source can play it instead.
    pub plays_elsewhere: bool,
}

/// Settings of a player; one that is not given stays as it is.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct PlayerSettings {
    /// In percent.
    pub volume: Option<i32>,
    pub is_muted: Option<bool>,
    /// How long songs fade in and out; 0 turns that off.
    pub crossfade_seconds: Option<u32>,
    /// Whether songs louder than most are turned down.
    pub smart_volume: Option<bool>,
    /// In percent. Only Apple's player can play a song faster or slower.
    pub speed: Option<u32>,
    /// Whether voices sound the same at another speed.
    pub keeps_pitch: Option<bool>,
}

/// What a path in the queue has a player play.
#[derive(Debug, Clone, PartialEq, Eq)]
enum PlayerItem {
    AppleSong(String),
    Station(String),
    SpotifyTrack(String),
}

impl PlayerItem {
    fn parse(path: &str) -> Option<Self> {
        let station = station_id_of(path).map(|id| Self::Station(id.to_owned()));
        station
            .or_else(|| song_id_of(path).map(|id| Self::AppleSong(id.to_owned())))
            .or_else(|| playable_id(path).map(Self::SpotifyTrack))
    }

    fn provider(&self) -> Provider {
        match self {
            Self::AppleSong(_) | Self::Station(_) => Provider::AppleMusic,
            Self::SpotifyTrack(_) => Provider::Spotify,
        }
    }

    /// The service's name for its kind, and its id.
    fn parts(&self) -> (&'static str, &str) {
        match self {
            Self::AppleSong(id) => ("song", id),
            Self::Station(id) => ("station", id),
            Self::SpotifyTrack(id) => ("track", id),
        }
    }
}

struct Trouble(PlayerProblem, String);

/// Whether the page is signed in with a player.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
enum Readiness {
    SignedIn,
    SignedOut,
    /// It broke down, or could not be loaded, before it could say.
    #[default]
    Lost,
}

type Tried<T> = Result<T, Trouble>;

/// A load that the page did not manage.
struct FailedLoad {
    trouble: Trouble,
    /// Its number, by which a later one is told from it.
    load: u64,
    /// Whether a new page may manage it.
    is_worth_retry: bool,
}

fn trouble<T>(problem: PlayerProblem, detail: impl Into<String>) -> Tried<T> {
    Err(Trouble(problem, detail.into()))
}

/// How opening the view went.
#[derive(Debug, Clone)]
struct Start(Result<(), String>);

impl Default for Start {
    fn default() -> Self {
        Self(Err("The player was stopped.".into()))
    }
}

/// How the page says a load went.
#[derive(Debug, Clone, Default)]
pub(super) struct Loaded {
    failure: Option<String>,
    /// Another try would fail in the same way.
    is_final: bool,
    song: NowPlaying,
    duration: i64,
}

impl Loaded {
    pub fn song(title: String, artist: String, album: String, duration: i64) -> Self {
        Self {
            song: NowPlaying {
                title,
                artist,
                album,
                ..NowPlaying::default()
            },
            duration,
            ..Self::default()
        }
    }
}

/// A load the page has yet to answer.
#[derive(Debug, Clone)]
struct Load {
    path: String,
    is_station: bool,
    answer: Arc<Shared<Loaded>>,
}

#[derive(Debug)]
struct State {
    /// Set while the shell has a place for the view.
    is_attached: bool,
    session: WebSession,
    /// The view, from when it is first asked for until it is closed.
    view: Option<Arc<Shared<Start>>>,
    /// Whether the page is signed in, once it has said so.
    ready: Arc<Shared<Readiness>>,
    /// The sign-in Apple's light page was last started with; `None` while the web app is open.
    light: Option<Session>,
    /// Whether Spotify's page was last its light one, not the web app.
    is_spotify_light: bool,
    /// A sign-in Apple's light page did not work with. The web app is used until there is another.
    rejected: Option<Session>,
    /// Until when Spotify's web app is used, as its light page did not work.
    web_app_until: Option<Instant>,
    /// The last song did not start on the light page. It can be a moment's trouble, such as another
    /// device taking over, so a new one is tried before the web app, which takes far more memory.
    is_light_in_doubt: bool,
    /// Set once the page has not been ready in time.
    is_late: bool,
    /// Why no song can play here, as the page last said.
    unavailable: Option<String>,
    loads: HashMap<String, Load>,
    last_load: u64,
    /// The song the open station is on.
    station: Option<NowPlaying>,
    /// The song that was opened last, until it is stopped.
    song: Option<String>,
    /// Where a paused song was when its page was lost. It is opened again there when it goes on.
    lost_at: Option<i64>,
    /// What is using the view for a moment.
    users: usize,
    /// Set from opening an item until it is stopped.
    has_item: bool,
    /// Whether Soloist plays the item, so that the view is not needed for it.
    is_soloist: bool,
    /// Whether the system's own player plays the item, so that the view is not needed for it.
    is_direct: bool,
    /// Whether the song that comes next is one of this service's.
    is_next: bool,
    /// Counts what is said to come next, so that waiting to prepare it ends once that changes.
    nexts: u64,
    /// Counts the times it was played or paused.
    toggles: u64,
    /// Counts the times the view was used, so that a wait for it to be idle knows it was not.
    uses: u64,
    tasks: Vec<Arc<Task>>,
    volume: i32,
    is_muted: bool,
    crossfade: u32,
    smart_volume: bool,
    speed: u32,
    keeps_pitch: bool,
}

/// One service's player.
#[derive(Debug)]
pub(super) struct Player(Mutex<State>);

impl Player {
    pub fn new(provider: Provider) -> Self {
        Self(Mutex::new(State {
            is_attached: false,
            session: WebSession::new(match provider {
                Provider::AppleMusic => WebService::AppleMusic,
                Provider::Spotify => WebService::Spotify,
            }),
            view: None,
            ready: Shared::empty(),
            light: None,
            is_spotify_light: false,
            rejected: None,
            web_app_until: None,
            is_light_in_doubt: false,
            is_late: false,
            unavailable: None,
            loads: HashMap::new(),
            last_load: 0,
            station: None,
            song: None,
            lost_at: None,
            users: 0,
            has_item: false,
            is_soloist: false,
            is_direct: false,
            is_next: false,
            nexts: 0,
            toggles: 0,
            uses: 0,
            tasks: Vec::new(),
            volume: 100,
            is_muted: false,
            crossfade: 0,
            smart_volume: false,
            speed: 100,
            keeps_pitch: true,
        }))
    }
}

impl State {
    /// The next page has yet to say whether it is signed in.
    fn expect_ready(&mut self) {
        self.is_late = false;
        self.ready = Shared::empty();
    }

    fn is_idle(&self) -> bool {
        self.users == 0 && (!self.has_item || self.is_soloist || self.is_direct) && !self.is_next
    }

    /// Spotify's light page did not work; its web app takes over for a while.
    fn leave_light_page(&mut self) {
        if std::mem::take(&mut self.is_spotify_light) {
            self.web_app_until = Some(Instant::now() + WEB_APP_FOR);
        }
    }

    fn volume_call(&self) -> String {
        format!("setVolume({})", linear_gain(self.volume, self.is_muted))
    }

    fn speed_call(&self) -> String {
        let (whole, rest) = (self.speed / 100, self.speed % 100);
        format!("setSpeed({whole}.{rest:02}, {})", self.keeps_pitch)
    }

    fn direct_volume(&self) -> u32 {
        (linear_gain(self.volume, self.is_muted) * 1e6) as u32
    }

    /// Soloist has a volume slider's curve of its own.
    fn soloist_volume(&self) -> i32 {
        if self.is_muted {
            0
        } else {
            self.volume.min(100)
        }
    }
}

/// The view is in use while this is around.
struct Use<'a>(&'a Arc<Client>, Provider);

impl Drop for Use<'_> {
    fn drop(&mut self) {
        lock(&self.0.player(self.1).0).users -= 1;
        self.0.rest(self.1);
    }
}

fn other(provider: Provider) -> Provider {
    match provider {
        Provider::AppleMusic => Provider::Spotify,
        Provider::Spotify => Provider::AppleMusic,
    }
}

fn name(provider: Provider) -> &'static str {
    match provider {
        Provider::AppleMusic => "Apple Music",
        Provider::Spotify => "Spotify",
    }
}

/// The object the script defines in the page; what the app has the player do are its methods.
fn bridge(provider: Provider) -> &'static str {
    match provider {
        Provider::AppleMusic => "__riseAppleMusic",
        Provider::Spotify => "__riseSpotify",
    }
}

fn page_script(provider: Provider) -> String {
    let script = match provider {
        Provider::AppleMusic => include_str!("../apple/bridge.js"),
        Provider::Spotify => concat!(
            include_str!("../spotify/sound.js"),
            include_str!("../spotify/light.js"),
            include_str!("../spotify/bridge.js")
        ),
    };
    // Kept out of the page's own names.
    format!("(() => {{\n{HIDE_PAGE}{script}}})();")
}

/// The text as a script has it.
fn quoted(text: &str) -> String {
    Value::from(text).to_string()
}

impl Client {
    fn player(&self, provider: Provider) -> &Player {
        match provider {
            Provider::AppleMusic => &self.apple_player,
            Provider::Spotify => &self.spotify_player,
        }
    }

    /// The shell has a place for this service's web view, or no longer does.
    pub fn attach_player(&self, provider: Provider, is_attached: bool) {
        let tasks = {
            let mut state = lock(&self.player(provider).0);
            state.is_attached = is_attached;
            if is_attached {
                return;
            }
            state.is_direct = false;
            state.view = None;
            state.session.close();
            state.expect_ready();
            state.loads.clear();
            std::mem::take(&mut state.tasks)
        };
        tasks.iter().for_each(|task| task.cancel());
        if provider == Provider::AppleMusic {
            self.close_direct();
        }
    }

    pub(super) fn close_players(&self) {
        self.stop_soloist();
        self.attach_player(Provider::AppleMusic, false);
        self.attach_player(Provider::Spotify, false);
    }

    /// Whether full Spotify songs can play here, as far as is known.
    pub fn spotify_plays(&self) -> bool {
        lock(&self.spotify_player.0).unavailable.is_none()
    }

    /// Opens the view in the background when the listener is signed in, so that the first song
    /// starts as quickly as the rest. Spotify's page also renews the sign-in, which lasts an hour.
    pub fn warm_up_player(self: &Arc<Self>, provider: Provider) {
        if !self.is_signed_in(provider) {
            return;
        }
        if provider == Provider::Spotify && self.has_soloist() {
            self.start_soloist();
            self.rest_soloist();
            // The page is only opened when the sign-in has to be renewed.
            if self.session(provider).is_some() {
                self.rest(provider);
            } else {
                self.warm_up(provider, false, false);
            }
            return;
        }
        if !self.is_direct_service(provider) {
            self.warm_up(provider, false, true);
        }
    }

    /// Has the system get ready for the first song as far as that takes no memory.
    pub fn ready_player(&self, provider: Provider) {
        if self.is_direct_service(provider) {
            self.ready_direct();
        }
    }

    /// Whether the next song of this service is played by the system's own player.
    fn is_direct_service(&self, provider: Provider) -> bool {
        provider == Provider::AppleMusic && self.plays_direct()
    }

    fn is_signed_in(&self, provider: Provider) -> bool {
        match provider {
            Provider::AppleMusic => self.session(provider).is_some(),
            Provider::Spotify => self.has_signed_in(provider),
        }
    }

    /// A new sign-in reaches the page only when it is loaded again, which is done now rather than
    /// for the next song.
    pub(super) fn player_follows(self: &Arc<Self>, provider: Provider) {
        if self.session(provider).is_none() {
            return;
        }
        {
            let mut state = lock(&self.player(provider).0);
            if state.ready.known().is_some() {
                state.expect_ready();
            }
            // Another account may have Premium.
            state.unavailable = None;
            state.web_app_until = None;
            state.is_light_in_doubt = false;
        }
        if provider == Provider::AppleMusic {
            self.trust_direct();
        }
        // A page that is open would go on with the sign-in from before.
        self.ready_player(provider);
        if self.is_direct_service(provider) && lock(&self.player(provider).0).view.is_none() {
            return;
        }
        let for_song = provider != Provider::Spotify || !self.has_soloist();
        self.warm_up(provider, true, for_song);
    }

    /// `for_song` also has the player get ready for the first song, not only the sign-in.
    fn warm_up(self: &Arc<Self>, provider: Provider, reload: bool, for_song: bool) {
        self.in_background(provider, move |client| async move {
            client.net.pause(WARM_UP_AFTER_MS).await;
            let _use = client.use_player(provider);
            // The first item opens the view itself when this does not.
            if let Err(Trouble(problem, detail)) =
                client.try_warm_up(provider, reload, for_song).await
            {
                client.net.log(format!(
                    "Warming the {} player failed: {problem:?} {detail}",
                    name(provider)
                ));
            }
        });
    }

    async fn try_warm_up(
        self: &Arc<Self>,
        provider: Provider,
        reload: bool,
        for_song: bool,
    ) -> Tried<()> {
        self.open_view(provider, reload).await?;
        self.ready(provider).await?;
        if for_song {
            self.tell_page(provider, "warmUp()");
        }
        Ok(())
    }

    pub(super) fn in_background<F: Future<Output = ()> + Send + 'static>(
        self: &Arc<Self>,
        provider: Provider,
        work: impl FnOnce(Arc<Self>) -> F,
    ) {
        if !lock(&self.player(provider).0).is_attached {
            return;
        }
        let task = Task::start(work(Arc::clone(self)));
        let mut state = lock(&self.player(provider).0);
        state.tasks.retain(|task| !task.is_over());
        if state.is_attached {
            state.tasks.push(task);
        } else {
            drop(state);
            task.cancel();
        }
    }

    // How long the view is kept.

    fn use_player(self: &Arc<Self>, provider: Provider) -> Use<'_> {
        let mut state = lock(&self.player(provider).0);
        state.users += 1;
        state.uses += 1;
        Use(self, provider)
    }

    /// Closes the view when nothing uses it for a while from now on.
    fn rest(self: &Arc<Self>, provider: Provider) {
        let uses = {
            let mut state = lock(&self.player(provider).0);
            if !state.is_idle() {
                return;
            }
            state.uses += 1;
            state.uses
        };
        let idle = if provider == Provider::Spotify && self.has_soloist() {
            RENEWED_IDLE_MS
        } else {
            IDLE_MS
        };
        self.in_background(provider, move |client| async move {
            client.net.pause(idle).await;
            if client.close_view(provider, uses) {
                client.renew_later(provider, uses).await;
            }
        });
    }

    /// Stops Soloist when no song was opened in it for a while from now on.
    fn rest_soloist(self: &Arc<Self>) {
        let toggles = {
            let mut state = lock(&self.spotify_player.0);
            state.toggles += 1;
            state.toggles
        };
        self.in_background(Provider::Spotify, move |client| async move {
            client.net.pause(IDLE_MS).await;
            let is_unused = {
                let state = lock(&client.spotify_player.0);
                state.toggles == toggles && !state.has_item && !state.is_next
            };
            if is_unused && client.can_stop_soloist() {
                client.stop_soloist();
            }
        });
    }

    /// Closes the player of a song that stays paused. Playing it opens the player again.
    fn rest_paused(self: &Arc<Self>, provider: Provider) {
        let toggles = {
            let mut state = lock(&self.player(provider).0);
            state.toggles += 1;
            state.toggles
        };
        self.in_background(provider, move |client| async move {
            client.net.pause(PAUSED_MS).await;
            let (is_soloist, is_direct) = {
                let state = lock(&client.player(provider).0);
                let song = state.session.state(Instant::now());
                let is_paused = song.has_media && !song.is_playing && !song.is_station;
                if state.toggles != toggles || !is_paused || !state.loads.is_empty() {
                    return;
                }
                (state.is_soloist, state.is_direct)
            };
            if is_soloist && !client.can_stop_soloist() {
                return;
            }
            {
                let mut state = lock(&client.player(provider).0);
                let position = state.session.state(Instant::now()).position;
                state.session.hold(position);
                state.lost_at = Some(position);
                if !is_soloist && !is_direct && state.view.take().is_some() {
                    state.expect_ready();
                    client.shell().player_order(0, provider, &Order::Close);
                }
            }
            if is_soloist {
                client.stop_soloist();
            }
            if is_direct {
                client.close_direct();
            }
            client
                .net
                .log(format!("{} player closed while paused.", name(provider)));
        });
    }

    /// False when the view was used meanwhile.
    fn close_view(&self, provider: Provider, uses: u64) -> bool {
        {
            let mut state = lock(&self.player(provider).0);
            if state.uses != uses || !state.is_idle() {
                return false;
            }
            // One that never opened has nothing to close.
            if !matches!(
                state.view.as_ref().and_then(|v| v.known()),
                Some(Start(Ok(())))
            ) {
                return true;
            }
            state.view = None;
            state.expect_ready();
            // Said before anyone can ask for the view again, so that the shell hears it in order.
            self.shell().player_order(0, provider, &Order::Close);
        }
        self.net
            .log(format!("{} player closed while unused.", name(provider)));
        true
    }

    /// Only Spotify's page can renew its sign-in, so it is opened shortly before that runs out.
    async fn renew_later(self: &Arc<Self>, provider: Provider, uses: u64) {
        let expiry = self.session(provider).and_then(|s| s.expires_at);
        let (Provider::Spotify, Some(expiry)) = (provider, expiry) else {
            return;
        };
        let wait = expiry - now_ms() - RENEWAL_MARGIN_MS;
        self.net.pause(u64::try_from(wait).unwrap_or(0)).await;
        if lock(&self.player(provider).0).uses == uses && self.has_signed_in(provider) {
            self.warm_up(provider, false, false);
        }
    }

    // The page.

    /// Opens the view, or loads its page again so that it picks up a newer sign-in.
    async fn open_view(self: &Arc<Self>, provider: Provider, reload: bool) -> Tried<()> {
        let (view, is_new) = {
            let mut state = lock(&self.player(provider).0);
            if !state.is_attached {
                return trouble(PlayerProblem::NoView, "The player is shutting down.");
            }
            let known = state.view.clone();
            match known.filter(|v| !matches!(v.known(), Some(Start(Err(_))))) {
                Some(view) => (view, false),
                None => {
                    let view = Shared::empty();
                    state.view = Some(Arc::clone(&view));
                    (view, true)
                }
            }
        };
        if is_new {
            let (client, order) = (
                Arc::clone(self),
                Order::Start {
                    url: self.first_url(provider),
                    script: page_script(provider),
                },
            );
            view.run(async move { Start(client.do_order(provider, &order).await) });
        }
        if let Err(why) = view.get().await.0 {
            return trouble(PlayerProblem::NoView, why);
        }
        if reload && !is_new {
            let url = self.start_url(provider);
            self.shell().player_order(0, provider, &Order::Go { url });
        }
        Ok(())
    }

    /// As [`Self::start_url`], for a view that is only now opened. Spotify's light page is told which
    /// song waits for it, to open that while it signs in.
    fn first_url(&self, provider: Provider) -> String {
        let url = self.start_url(provider);
        match self.waiting_song(provider) {
            Some(PlayerItem::SpotifyTrack(id)) if url == SPOTIFY_LIGHT_PAGE => {
                format!("{url}#{id}")
            }
            _ => url,
        }
    }

    fn waiting_song(&self, provider: Provider) -> Option<PlayerItem> {
        PlayerItem::parse(lock(&self.player(provider).0).song.as_deref()?)
    }

    fn start_url(&self, provider: Provider) -> String {
        if provider == Provider::Spotify {
            // The light page has the sign-in from the browser, and renews one that has run out. It
            // says so when there is none. The web app takes twice the memory, and is slower to start.
            let mut state = lock(&self.player(provider).0);
            let web_app = state.web_app_until.is_some_and(|end| Instant::now() < end);
            state.is_spotify_light = !web_app;
            return if web_app {
                SPOTIFY_PAGE
            } else {
                SPOTIFY_LIGHT_PAGE
            }
            .into();
        }
        let saved = self.session(provider);
        let mut state = lock(&self.player(provider).0);
        state.light = saved
            .clone()
            .filter(|saved| works_on_light_page(saved) && state.rejected.as_ref() != Some(saved));
        if state.light.is_some() {
            return LIGHT_PAGE.into();
        }
        // Any page of the web app has the player. The search page has the least else on it.
        let storefront = saved.and_then(|saved| saved.storefront);
        let storefront = storefront.filter(|s| !s.trim().is_empty());
        let storefront = storefront.as_deref().unwrap_or(DEFAULT_STOREFRONT);
        format!("https://music.apple.com/{storefront}/search")
    }

    async fn do_order(&self, provider: Provider, order: &Order) -> Result<(), String> {
        let Response { status, body, .. } = self
            .net
            .ask(|shell, id| shell.player_order(id, provider, order))
            .await;
        if status == 200 {
            Ok(())
        } else {
            Err(String::from_utf8_lossy(&body).into_owned())
        }
    }

    /// Has the page do something, if its script is there.
    fn tell_page(&self, provider: Provider, call: &str) {
        if lock(&self.player(provider).0).view.is_none() {
            return;
        }
        self.shell()
            .player_order(0, provider, &run_order(provider, call, false));
    }

    /// The page has loaded, and is now at `url`.
    pub fn player_page_loaded(&self, provider: Provider, url: &str) {
        let light = lock(&self.player(provider).0).light.clone();
        if let Some(session) = light.filter(|_| url == LIGHT_PAGE) {
            let user = session.secondary_token.unwrap_or_default();
            let tokens = (quoted(&session.access_token), quoted(&user));
            // The song that waits is looked up while the player starts.
            let song = match (self.waiting_song(provider), session.storefront) {
                (Some(PlayerItem::AppleSong(id)), Some(storefront)) if !is_library_id(&id) => {
                    format!(", {}, {}", quoted(&storefront), quoted(&id))
                }
                _ => String::new(),
            };
            let call = format!("configure({}, {}{song})", tokens.0, tokens.1);
            self.tell_page(provider, &call);
        }
    }

    /// Waits for the page to say whether it is signed in with a player.
    async fn is_ready(self: &Arc<Self>, provider: Provider) -> Tried<bool> {
        let ready = Arc::clone(&lock(&self.player(provider).0).ready);
        match self.net.within(START_PATIENCE_MS, ready.get()).await {
            Some(Readiness::SignedIn) => Ok(true),
            Some(Readiness::SignedOut) => Ok(false),
            Some(Readiness::Lost) => trouble(PlayerProblem::NotStarted, ""),
            None => {
                // A slow connection can still get it there. The one after that gets a new page.
                let was_late = std::mem::replace(&mut lock(&self.player(provider).0).is_late, true);
                if was_late {
                    self.player_page_lost(provider, "It took too long to get ready.");
                }
                trouble(PlayerProblem::NotStarted, "")
            }
        }
    }

    /// Opens the view and waits for its player. A page that is not signed in is loaded again once:
    /// the listener may have signed in since, and the web app takes over from a light page that did
    /// not work.
    async fn ready(self: &Arc<Self>, provider: Provider) -> Tried<()> {
        self.open_view(provider, false).await?;
        if self.is_ready(provider).await? {
            return Ok(());
        }
        self.check_available(provider)?;
        let saved = self.session(provider);
        {
            let mut state = lock(&self.player(provider).0);
            // The light page has failed with this sign-in, unless there has been another since.
            if provider == Provider::Spotify {
                state.leave_light_page();
            } else if state.light.is_some() && state.light == saved {
                state.rejected = saved;
            }
            state.expect_ready();
        }
        self.open_view(provider, true).await?;
        if self.is_ready(provider).await? {
            return Ok(());
        }
        self.check_available(provider)?;
        trouble(PlayerProblem::SignIn, "")
    }

    /// The session, renewed first when it has run out. A Spotify sign-in lasts an hour, and only its
    /// page can renew it.
    pub(super) async fn renewed_session(self: &Arc<Self>, provider: Provider) -> Option<Session> {
        if let Some(session) = self.usable(provider) {
            return Some(session);
        }
        let _use = self.use_player(provider);
        self.ready(provider).await.ok()?;
        let mut session = self.usable(provider);
        if session.is_none() {
            // A page that was open already may have slept through its own renewal.
            self.tell_page(provider, "renew()");
        }
        for _ in 0..RENEWED_CHECKS {
            if session.is_some() {
                break;
            }
            self.net.pause(RENEWED_EVERY_MS).await;
            session = self.usable(provider);
        }
        session
    }

    fn check_available(&self, provider: Provider) -> Tried<()> {
        match lock(&self.player(provider).0).unavailable.clone() {
            Some(why) => trouble(PlayerProblem::Unavailable, why),
            None => Ok(()),
        }
    }

    // Playing.

    /// Opens an item and starts it. It is played by the service its path belongs to.
    pub async fn open_in_player(self: &Arc<Self>, path: &str) -> PlayerOpened {
        let item = PlayerItem::parse(path);
        let opened = match &item {
            Some(item) => self.try_open(path, item).await,
            None => trouble(PlayerProblem::NotSupported, path),
        };
        opened.unwrap_or_else(|Trouble(problem, detail)| PlayerOpened {
            problem: Some(problem),
            detail,
            plays_elsewhere: problem.plays_elsewhere(item.as_ref().map(PlayerItem::provider)),
            ..PlayerOpened::default()
        })
    }

    async fn try_open(self: &Arc<Self>, path: &str, item: &PlayerItem) -> Tried<PlayerOpened> {
        let provider = item.provider();
        // What the page cannot play, Soloist may.
        if provider != Provider::Spotify || !self.has_soloist() {
            self.check_available(provider)?;
        }
        {
            let mut state = lock(&self.player(provider).0);
            state.has_item = true;
            state.uses += 1;
            state.song = Some(path.to_owned());
            state.lost_at = None;
        }
        let opened = self.load(path, item, None).await?;
        self.close_other(provider);
        Ok(opened)
    }

    /// Each view takes a lot of memory, and only one service plays at a time.
    fn close_other(self: &Arc<Self>, playing: Provider) {
        let provider = other(playing);
        self.in_background(playing, move |client| async move {
            client.net.pause(OTHER_AFTER_MS).await;
            // The listener may have gone over to it meanwhile, or stopped.
            if !lock(&client.player(playing).0).has_item {
                return;
            }
            if provider == Provider::Spotify && !lock(&client.player(provider).0).is_next {
                client.stop_soloist();
            }
            if provider == Provider::AppleMusic {
                let is_unused = {
                    let state = lock(&client.player(provider).0);
                    !state.is_next && !state.has_item
                };
                if is_unused {
                    client.close_direct();
                }
            }
            let uses = {
                let mut state = lock(&client.player(provider).0);
                if !state.is_idle() || state.view.is_none() {
                    return;
                }
                state.uses += 1;
                state.uses
            };
            if client.close_view(provider, uses) {
                client.renew_later(provider, uses).await;
            }
        });
    }

    /// Loads an item, and once more when its page was at fault. A song that lost its page goes on
    /// at `start_at`.
    async fn load(
        self: &Arc<Self>,
        path: &str,
        item: &PlayerItem,
        start_at: Option<i64>,
    ) -> Tried<PlayerOpened> {
        if let PlayerItem::SpotifyTrack(id) = item {
            let opening = self.open_in_soloist(id, start_at).await;
            let is_soloist = matches!(opening, Opening::Opened(_));
            if !matches!(opening, Opening::Replaced) {
                lock(&self.player(Provider::Spotify).0).is_soloist = is_soloist;
            }
            match opening {
                Opening::Opened(loaded) => return Ok(opened(loaded.song)),
                Opening::Replaced => {
                    return trouble(PlayerProblem::SongFailed, "Another song was picked.")
                }
                Opening::Elsewhere => {}
            }
        }
        if item.provider() == Provider::AppleMusic {
            if let Some(opened) = self.load_direct(item, start_at).await {
                return opened;
            }
        }
        match self.try_load(path, item, start_at).await? {
            Ok(opened) => Ok(opened),
            Err(failed) => {
                let provider = item.provider();
                let is_wanted = {
                    let state = lock(&self.player(provider).0);
                    state.last_load == failed.load && state.has_item
                };
                if !failed.is_worth_retry || !is_wanted {
                    return Err(failed.trouble);
                }
                self.net
                    .log(format!("Trying again with a new {} page.", name(provider)));
                self.try_load(path, item, start_at)
                    .await?
                    .map_err(|failed| failed.trouble)
            }
        }
    }

    /// Has the system's own player play a song. `None` when it is up to the page.
    async fn load_direct(
        self: &Arc<Self>,
        item: &PlayerItem,
        start_at: Option<i64>,
    ) -> Option<Tried<PlayerOpened>> {
        let provider = Provider::AppleMusic;
        self.end_direct(Happened::Left);
        let turn = self.direct_turns();
        let id = match item {
            PlayerItem::AppleSong(id) if self.plays_direct() => {
                if start_at.is_none() {
                    // What was on is not heard while the next one starts.
                    let mut state = lock(&self.player(provider).0);
                    state.session.close();
                    state.station = None;
                    drop(state);
                    self.tell_page(provider, "stop()");
                }
                if is_library_id(id) {
                    self.catalog_id_of(item).await
                } else {
                    Some(id.clone())
                }
            }
            _ => None,
        };
        let opening = match id {
            _ if self.direct_turns() != turn => Opening::Replaced,
            Some(id) => self.open_direct(&id, start_at).await,
            None => Opening::Elsewhere,
        };
        match opening {
            Opening::Opened(loaded) => {
                self.rest(provider);
                Some(Ok(opened(loaded.song)))
            }
            Opening::Replaced => Some(trouble(
                PlayerProblem::SongFailed,
                "Another song was picked.",
            )),
            Opening::Elsewhere => {
                lock(&self.player(provider).0).is_direct = false;
                self.close_direct();
                None
            }
        }
    }

    async fn try_load(
        self: &Arc<Self>,
        path: &str,
        item: &PlayerItem,
        start_at: Option<i64>,
    ) -> Tried<Result<PlayerOpened, FailedLoad>> {
        let provider = item.provider();
        let (kind, id) = item.parts();
        let is_station = matches!(item, PlayerItem::Station(_));
        let title = format!("{} {kind} {id}", name(provider));
        self.net.log(format!("Opening {title}."));
        // The catalogue's song is looked up while the player starts. A library song without one is
        // tried as it is.
        let (ready, catalog_id) = both(self.ready(provider), self.catalog_id_of(item)).await;
        ready?;
        let id = catalog_id.as_deref().unwrap_or(id);

        let load = Shared::empty();
        let (number, request, settings) = {
            let mut state = lock(&self.player(provider).0);
            state.last_load += 1;
            let request = state.last_load.to_string();
            let pending = Load {
                path: path.to_owned(),
                is_station,
                answer: Arc::clone(&load),
            };
            state.loads.insert(request.clone(), pending);
            if start_at.is_none() {
                state.session.close();
            }
            state.station = None;
            // Told before every item, as the page may have been loaded again since.
            let mut settings = vec![
                state.volume_call(),
                format!("setCrossfade({})", state.crossfade),
                format!("setSmartVolume({})", state.smart_volume),
            ];
            if state.speed != 100 {
                settings.push(state.speed_call());
            }
            (state.last_load, request, settings)
        };
        for call in &settings {
            self.tell_page(provider, call);
        }
        let call = match (provider, start_at) {
            (Provider::AppleMusic, _) => {
                format!("load({}, '{kind}', {})", quoted(&request), quoted(id))
            }
            (Provider::Spotify, None) => format!("load({}, {})", quoted(&request), quoted(id)),
            (Provider::Spotify, Some(at)) => {
                format!("load({}, {}, {at})", quoted(&request), quoted(id))
            }
        };
        let order = run_order(provider, &call, true);
        let loading = async {
            self.do_order(provider, &order).await?;
            Ok::<_, String>(load.get().await)
        };
        let loaded = self.net.within(LOAD_PATIENCE_MS, loading).await;
        lock(&self.player(provider).0).loads.remove(&request);
        let failed = |problem, detail: String, is_worth_retry| {
            Ok(Err(FailedLoad {
                trouble: Trouble(problem, detail),
                load: number,
                is_worth_retry,
            }))
        };
        let loaded = match loaded {
            None => {
                self.net.log(format!("{title} did not start in time."));
                // Spotify's page gives up sooner than this, so one that has not answered is stuck.
                let is_stuck = provider == Provider::Spotify;
                if is_stuck && lock(&self.player(provider).0).last_load == number {
                    self.player_page_lost(provider, "It did not answer.");
                }
                return failed(PlayerProblem::TooSlow, kind.into(), is_stuck);
            }
            Some(Err(why)) => return trouble(PlayerProblem::NoView, why),
            Some(Ok(loaded)) => loaded,
        };
        if let Some(why) = loaded.failure {
            self.net.log(format!("{title} could not be started: {why}"));
            self.check_available(provider)?;
            let is_lost = lock(&self.player(provider).0).view.is_none();
            let is_light_page_at_fault = provider == Provider::Spotify && !loaded.is_final && {
                let mut state = lock(&self.player(provider).0);
                let is_at_fault = state.is_spotify_light && state.last_load == number && !is_lost;
                if is_at_fault {
                    if std::mem::replace(&mut state.is_light_in_doubt, true) {
                        state.leave_light_page();
                    }
                    state.expect_ready();
                }
                is_at_fault
            };
            if is_light_page_at_fault {
                self.open_view(provider, true).await?;
            }
            let problem = if is_station {
                PlayerProblem::StationFailed
            } else {
                PlayerProblem::SongFailed
            };
            return failed(problem, why, is_lost || is_light_page_at_fault);
        }
        lock(&self.player(provider).0).is_light_in_doubt = false;
        if let Some(at) = start_at.filter(|_| provider == Provider::AppleMusic) {
            self.seek_player(provider, at);
        }
        Ok(Ok(opened(loaded.song)))
    }

    /// The page broke down, or could not be loaded. The next song gets a new one. The song that was
    /// playing goes on in it by itself, and a paused one once the listener wants it to.
    pub fn player_page_lost(self: &Arc<Self>, provider: Provider, why: &str) {
        let (ready, loads, resume_at, had_station) = {
            let mut state = lock(&self.player(provider).0);
            if state.view.take().is_none() {
                return;
            }
            let ready = Arc::clone(&state.ready);
            state.expect_ready();
            self.shell().player_order(0, provider, &Order::Close);
            // A load is tried again by the one waiting for it.
            let loads: Vec<Load> = state.loads.drain().map(|(_, load)| load).collect();
            let now = Instant::now();
            let song = state.session.state(now);
            let is_song =
                loads.is_empty() && song.has_media && !song.is_station && !state.is_direct;
            if is_song {
                state.session.hold(song.position);
                state.lost_at = Some(song.position);
            }
            let had_station = song.is_station && state.session.failed(now);
            let resume_at = song.position;
            let resumes = is_song && song.is_playing;
            (ready, loads, resumes.then_some(resume_at), had_station)
        };
        self.net
            .log(format!("The {} player was lost: {why}", name(provider)));
        ready.finish(Readiness::Lost);
        for load in loads {
            load.answer.finish(Loaded {
                failure: Some(why.to_owned()),
                ..Loaded::default()
            });
        }
        if resume_at.is_some() {
            self.resume_lost(provider);
        }
        self.on_error(provider, had_station, why.to_owned());
    }

    /// Opens the song that lost its page again, where it was. False when there is none.
    fn resume_lost(self: &Arc<Self>, provider: Provider) -> bool {
        let (path, at) = {
            let mut state = lock(&self.player(provider).0);
            let (Some(path), Some(at)) = (state.song.clone(), state.lost_at.take()) else {
                return false;
            };
            (path, at)
        };
        let Some(item) = PlayerItem::parse(&path) else {
            return false;
        };
        self.in_background(provider, move |client| async move {
            let Err(Trouble(_, why)) = client.load(&path, &item, Some(at)).await else {
                return;
            };
            let had_item = {
                let mut state = lock(&client.player(provider).0);
                // Another song may have been opened meanwhile.
                state.song.as_deref() == Some(path.as_str()) && state.session.failed(Instant::now())
            };
            client.on_error(provider, had_item, why);
        });
        true
    }

    /// `None` for what has a catalogue id already or no match there, and when the lookup fails: the
    /// song is then tried with the id it has.
    async fn catalog_id_of(self: &Arc<Self>, item: &PlayerItem) -> Option<String> {
        let PlayerItem::AppleSong(id) = item else {
            return None;
        };
        if !is_library_id(id) {
            return None;
        }
        let known = queue_path(id).and_then(|path| self.known_song(&path));
        let lookup = self.catalog_song_id(id, known);
        let why = match self.net.within(LOOKUP_PATIENCE_MS, lookup).await {
            Some(Ok(found)) => return found,
            Some(Err(error)) => error.to_string(),
            None => "it took too long".into(),
        };
        self.net
            .log(format!("Finding the catalog song for {id} failed: {why}"));
        None
    }

    /// Has the player look up the song that plays next, so that it starts sooner. A player that is
    /// not running is only opened for it while the other service plays.
    pub fn prepare_in_player(self: &Arc<Self>, path: &str) {
        let item = PlayerItem::parse(path);
        let Some(item) = item.filter(|item| !matches!(item, PlayerItem::Station(_))) else {
            return;
        };
        let provider = item.provider();
        let is_other_playing = {
            let mut state = lock(&self.player(other(provider)).0);
            state.is_next = false;
            state.nexts += 1;
            state.has_item
        };
        let nexts = {
            let mut state = lock(&self.player(provider).0);
            state.nexts += 1;
            state.nexts
        };
        if is_other_playing {
            self.in_background(provider, move |client| async move {
                if client.is_almost_over(other(provider), nexts).await {
                    client.prepare_now(item, true);
                }
            });
        } else {
            self.prepare_now(item, false);
        }
    }

    /// Waits until the song of `playing` nears its end. False when another one is to come next.
    async fn is_almost_over(self: &Arc<Self>, playing: Provider, nexts: u64) -> bool {
        loop {
            let song = self.player_state(playing);
            let wait = if song.has_media && song.is_playing && song.duration > 0 {
                song.duration - song.position - OPEN_BEFORE_MS
            } else {
                LOOK_AGAIN_MS
            };
            if wait > 0 {
                let wait = wait.clamp(1_000, LOOK_AGAIN_MS);
                self.net.pause(u64::try_from(wait).unwrap_or(0)).await;
            }
            let is_playing = lock(&self.player(playing).0).has_item;
            if !is_playing || lock(&self.player(other(playing)).0).nexts != nexts {
                return false;
            }
            if wait <= 0 {
                return true;
            }
        }
    }

    fn prepare_now(self: &Arc<Self>, item: PlayerItem, is_other_playing: bool) {
        let provider = item.provider();
        if let (PlayerItem::SpotifyTrack(id), true) = (&item, self.has_soloist()) {
            lock(&self.player(provider).0).is_next = is_other_playing;
            if is_other_playing {
                self.start_soloist();
            } else {
                self.prepare_in_soloist(id);
            }
            return;
        }
        if self.is_direct_service(provider) {
            lock(&self.player(provider).0).is_next = is_other_playing;
            self.in_background(provider, move |client| async move {
                let id = match item.parts().1 {
                    id if is_library_id(id) => client.catalog_id_of(&item).await,
                    id => Some(id.to_owned()),
                };
                if let Some(id) = id {
                    client.prepare_direct(&id);
                }
            });
            return;
        }
        let is_ready = {
            let mut state = lock(&self.player(provider).0);
            state.is_next = is_other_playing;
            state.ready.known() == Some(Readiness::SignedIn)
        };
        if !is_ready && !(is_other_playing && self.is_signed_in(provider)) {
            return;
        }
        self.in_background(provider, move |client| async move {
            let _use = client.use_player(provider);
            if !is_ready && client.try_warm_up(provider, false, false).await.is_err() {
                return;
            }
            // The id must be the one the song will be opened with.
            let catalog_id = client.catalog_id_of(&item).await;
            let id = catalog_id.as_deref().unwrap_or(item.parts().1);
            client.tell_page(provider, &format!("prepare({})", quoted(id)));
        });
    }

    pub fn player_state(&self, provider: Provider) -> WebState {
        lock(&self.player(provider).0).session.state(Instant::now())
    }

    /// The song the open station is on.
    pub fn player_station_song(&self, provider: Provider) -> Option<NowPlaying> {
        let state = lock(&self.player(provider).0);
        let is_open = state.session.state(Instant::now()).has_media;
        state.station.clone().filter(|_| is_open)
    }

    pub fn toggle_player(self: &Arc<Self>, provider: Provider) {
        let toggle = lock(&self.player(provider).0)
            .session
            .toggle(Instant::now());
        let (is_soloist, is_direct) = {
            let state = lock(&self.player(provider).0);
            (state.is_soloist, state.is_direct)
        };
        match toggle {
            Toggle::Nothing => {}
            Toggle::Pause => self.rest_paused(provider),
            Toggle::Play => lock(&self.player(provider).0).toggles += 1,
        }
        match toggle {
            Toggle::Nothing => {}
            Toggle::Play if self.resume_lost(provider) => {}
            Toggle::Play | Toggle::Pause if is_soloist => {
                self.toggle_soloist(toggle == Toggle::Play);
            }
            Toggle::Play | Toggle::Pause if is_direct => {
                self.toggle_direct(toggle == Toggle::Play);
            }
            Toggle::Play => self.tell_page(provider, "play()"),
            Toggle::Pause => self.tell_page(provider, "pause()"),
        }
    }

    /// Moves a station on to its next song.
    pub fn skip_in_player(self: &Arc<Self>, provider: Provider) {
        if provider == Provider::Spotify && self.follows_other_app() {
            self.skip_in_soloist();
            return;
        }
        if self.player_station_song(provider).is_some() {
            self.tell_page(provider, "skip()");
        }
    }

    pub fn stop_player(self: &Arc<Self>, provider: Provider) {
        if provider == Provider::AppleMusic {
            self.end_direct(Happened::Left);
        }
        let (had_item, was_soloist, was_direct) = {
            let mut state = lock(&self.player(provider).0);
            state.session.close();
            state.station = None;
            state.song = None;
            state.lost_at = None;
            let was_soloist = std::mem::take(&mut state.is_soloist);
            let was_direct = std::mem::take(&mut state.is_direct);
            (std::mem::take(&mut state.has_item), was_soloist, was_direct)
        };
        if was_direct {
            self.rest_direct();
        }
        if provider == Provider::Spotify {
            self.quiet_soloist();
            self.rest_soloist();
        }
        // Nothing follows on from what was stopped.
        let was_next = {
            let mut state = lock(&self.player(other(provider)).0);
            state.nexts += 1;
            std::mem::take(&mut state.is_next)
        };
        if was_next {
            self.rest(other(provider));
        }
        if had_item {
            self.rest(provider);
        }
        if !was_soloist && !was_direct {
            self.tell_page(provider, "stop()");
        }
    }

    pub fn seek_player(self: &Arc<Self>, provider: Provider, position: i64) {
        let position = position.max(0);
        let from = self.player_state(provider).position;
        {
            let mut state = lock(&self.player(provider).0);
            if !state.session.seek(position, Instant::now()) {
                return;
            }
            if state.lost_at.is_some() {
                state.lost_at = Some(position);
                return;
            }
        }
        if lock(&self.player(provider).0).is_soloist {
            self.seek_soloist(position);
            return;
        }
        if lock(&self.player(provider).0).is_direct {
            self.seek_direct(from, position);
            return;
        }
        match provider {
            Provider::AppleMusic => {
                let (seconds, rest) = (position / 1000, position % 1000);
                self.tell_page(provider, &format!("seek({seconds}.{rest:03})"));
            }
            Provider::Spotify => self.tell_page(provider, &format!("seek({position})")),
        }
    }

    pub fn set_up_player(self: &Arc<Self>, provider: Provider, settings: &PlayerSettings) {
        let calls = {
            let mut state = lock(&self.player(provider).0);
            let mut calls = Vec::new();
            state.volume = settings.volume.unwrap_or(state.volume).max(0);
            state.is_muted = settings.is_muted.unwrap_or(state.is_muted);
            if settings.volume.is_some() || settings.is_muted.is_some() {
                calls.push(state.volume_call());
            }
            if let Some(seconds) = settings.crossfade_seconds {
                state.crossfade = seconds;
                calls.push(format!("setCrossfade({seconds})"));
            }
            if let Some(is_on) = settings.smart_volume.filter(|on| *on != state.smart_volume) {
                state.smart_volume = is_on;
                calls.push(format!("setSmartVolume({is_on})"));
            }
            let speed = settings.speed.unwrap_or(state.speed).clamp(10, 400);
            let keeps_pitch = settings.keeps_pitch.unwrap_or(state.keeps_pitch);
            if (speed, keeps_pitch) != (state.speed, state.keeps_pitch)
                && provider == Provider::AppleMusic
            {
                (state.speed, state.keeps_pitch) = (speed, keeps_pitch);
                state.session.set_speed(speed, Instant::now());
                calls.push(state.speed_call());
            }
            calls
        };
        for call in &calls {
            self.tell_page(provider, call);
        }
        if provider == Provider::AppleMusic {
            self.set_up_direct(settings);
        }
        if provider == Provider::Spotify {
            let volume = lock(&self.player(provider).0).soloist_volume();
            self.set_soloist_volume(volume);
        }
    }

    // What the system's own player needs of the state that it shares with Apple's page.

    fn set_up_direct(self: &Arc<Self>, settings: &PlayerSettings) {
        let (volume, crossfade) = self.apple_sound();
        if settings.volume.is_some() || settings.is_muted.is_some() {
            self.tell_direct(&DirectOrder::Volume(volume));
        }
        if settings.crossfade_seconds.is_some() {
            self.tell_direct(&DirectOrder::Crossfade(crossfade));
        }
        // Only the page can play at another speed, or turn loud songs down.
        if lock(&self.apple_player.0).is_direct && !self.apple_sound_is_plain() {
            let position = self.player_state(Provider::AppleMusic).position;
            self.end_direct(Happened::Left);
            self.reopen_apple(position);
        }
    }

    /// The volume, in millionths, and how long songs fade.
    pub(super) fn apple_sound(&self) -> (u32, u32) {
        let state = lock(&self.apple_player.0);
        (state.direct_volume(), state.crossfade)
    }

    /// Whether songs are to be heard as they are, but for their volume.
    pub(super) fn apple_sound_is_plain(&self) -> bool {
        let state = lock(&self.apple_player.0);
        state.speed == 100 && !state.smart_volume
    }

    pub(super) fn direct_opened(&self, duration: i64, position: i64) {
        let mut state = lock(&self.apple_player.0);
        state.is_direct = true;
        state.session.opened(duration, false);
        let _ = state
            .session
            .report(position, duration, true, Instant::now());
    }

    pub(super) fn report_direct(&self, position: i64, duration: i64, is_playing: bool) {
        if lock(&self.apple_player.0).is_direct {
            let _ = self.report(Provider::AppleMusic, position, duration, is_playing);
        }
    }

    pub(super) fn hold_direct(&self, position: i64) {
        let mut state = lock(&self.apple_player.0);
        if state.is_direct {
            state.session.hold(position);
        }
    }

    /// Opens the song that was open once more, at this place, once the listener wants to hear it.
    pub(super) fn reopen_apple(self: &Arc<Self>, position: i64) {
        let is_playing = {
            let mut state = lock(&self.apple_player.0);
            let song = state.session.state(Instant::now());
            if !song.has_media {
                return;
            }
            state.session.hold(position);
            state.lost_at = Some(position);
            song.is_playing
        };
        if is_playing {
            self.resume_lost(Provider::AppleMusic);
        }
    }

    /// Lets go of the system's player when no song was opened in it for a while from now on.
    fn rest_direct(self: &Arc<Self>) {
        let turns = self.direct_turns();
        self.in_background(Provider::AppleMusic, move |client| async move {
            client.net.pause(IDLE_MS).await;
            if client.direct_turns() == turns {
                client.close_direct();
            }
        });
    }

    // What Soloist needs of the state that it shares with the page.

    /// The volume, and whether songs louder than most are turned down.
    pub(super) fn spotify_sound(&self) -> (i32, bool) {
        let state = lock(&self.spotify_player.0);
        (state.soloist_volume(), state.smart_volume)
    }

    pub(super) fn spotify_opened(&self, duration: i64, position: i64) {
        let mut state = lock(&self.spotify_player.0);
        state.is_soloist = true;
        state.session.opened(duration, false);
        let _ = state
            .session
            .report(position, duration, true, Instant::now());
    }

    pub(super) fn report_spotify(&self, position: i64, duration: i64, is_playing: bool) {
        // Spotify has no preview clips to tell from a song.
        if lock(&self.spotify_player.0).is_soloist {
            let _ = self.report(Provider::Spotify, position, duration, is_playing);
        }
    }

    /// A player says where it is. False when what it plays is only a preview clip.
    #[must_use]
    fn report(&self, provider: Provider, position: i64, duration: i64, is_playing: bool) -> bool {
        let (is_full, has_changed) = {
            let mut state = lock(&self.player(provider).0);
            let now = Instant::now();
            let before = state.session.state(now);
            let is_full = state.session.report(position, duration, is_playing, now);
            // The phone moves songs too, a page only does so for the app.
            let has_moved = state.is_soloist && (before.position - position).abs() > NOTICEABLE_MS;
            let is_other = before.is_playing != is_playing || has_moved;
            (is_full, is_full && before.has_media && is_other)
        };
        // A shell need not look at a song that is paused, but it can go on by itself, such as once
        // it has caught up with a slow connection.
        if has_changed {
            self.shell().player_event(provider, &PlayerEvent::Changed);
        }
        is_full
    }

    pub(super) fn hold_spotify(&self, position: i64) {
        let mut state = lock(&self.spotify_player.0);
        if state.is_soloist {
            state.session.hold(position);
        }
    }

    /// The song goes on elsewhere, or not at all.
    pub(super) fn spotify_stands(&self) {
        let now = Instant::now();
        let position = lock(&self.spotify_player.0).session.state(now).position;
        self.report_spotify(position, 0, false);
    }

    /// Opens the song that was open once more, at this place.
    pub(super) fn reopen_spotify(self: &Arc<Self>, position: i64) {
        {
            let mut state = lock(&self.spotify_player.0);
            state.session.hold(position);
            state.lost_at = Some(position);
        }
        self.resume_lost(Provider::Spotify);
    }

    // What the page says.

    /// A page of the view, at `source`, said something. Only the service's own page is listened to.
    pub fn player_message(self: &Arc<Self>, provider: Provider, source: &str, message: &Value) {
        let host = match provider {
            Provider::AppleMusic => "music.apple.com",
            Provider::Spotify => "open.spotify.com",
        };
        let is_own = Url::parse(source).is_ok_and(|url| url.host_str() == Some(host));
        if !is_own {
            return;
        }
        let json = message.to_string();
        match provider {
            Provider::AppleMusic => {
                if let Some(message) = apple_bridge::parse_message(json.as_bytes()) {
                    self.on_apple_message(message);
                }
            }
            Provider::Spotify => {
                if let Some(message) = spotify_bridge::parse_message(json.as_bytes()) {
                    self.on_spotify_message(message);
                }
            }
        }
    }

    fn on_apple_message(&self, message: apple_bridge::Message) {
        let provider = Provider::AppleMusic;
        // The page has nothing to say of a song that it does not play.
        let is_of_song = matches!(message.kind, "state" | "ended" | "error" | "nowPlaying");
        if is_of_song && lock(&self.player(provider).0).is_direct {
            return;
        }
        match message.kind {
            "ready" => {
                self.set_ready(provider, message.is_authorized);
                self.net.log(format!(
                    "Apple Music player ready, signed in: {}. {}",
                    message.is_authorized, message.message
                ));
            }
            "session" => self.on_apple_session(message),
            "loaded" => {
                self.net.log(format!(
                    "Apple Music started a {} s item: queued in {} ms, started in {} ms. {}",
                    message.catalog_duration_ms / 1000,
                    message.queue_ms,
                    message.start_ms,
                    message.diagnostics
                ));
                let loaded = Loaded {
                    failure: None,
                    is_final: false,
                    duration: message.catalog_duration_ms,
                    song: apple_song(&message, String::new()),
                };
                self.finish_load(provider, &message.request_id, loaded);
            }
            "loadFailed" => self.fail_load(provider, &message.request_id, message.message),
            "nowPlaying" => {
                let song = {
                    let mut state = lock(&self.player(provider).0);
                    let Some(path) = state.station.as_ref().map(|song| song.path.clone()) else {
                        return;
                    };
                    // Each song a station moves on to starts its own clock and preview check.
                    if !state.session.next_song(message.catalog_duration_ms) {
                        return;
                    }
                    let song = apple_song(&message, path);
                    state.station = Some(song.clone());
                    song
                };
                self.shell()
                    .player_event(provider, &PlayerEvent::NowPlaying { song });
            }
            "state" => {
                let (position, duration) = (message.position_ms, message.duration_ms);
                if !self.report(provider, position, duration, message.is_playing) {
                    self.net.log(format!(
                        "Apple Music played a {} s preview instead of the full song.",
                        message.duration_ms / 1000
                    ));
                    self.tell_page(provider, "stop()");
                    self.shell()
                        .player_event(provider, &PlayerEvent::PreviewOnly);
                }
            }
            "ended" => self.on_ended(provider),
            "warmedUp" => self.net.log(format!(
                "Apple Music warm-up {} ({} ms).",
                message.message, message.start_ms
            )),
            "note" => self.net.log(message.message),
            "error" => {
                self.net
                    .log(format!("Apple Music player error: {}", message.message));
                self.on_error(provider, true, message.message);
            }
            _ => {}
        }
    }

    /// Apple's web app renews the sign-in, and either page knows the account's country. Saving them
    /// keeps the light page and the app's other requests signed in, and in the right catalogue.
    fn on_apple_session(&self, message: apple_bridge::Message) {
        if message.developer_token.trim().is_empty() || message.user_token.trim().is_empty() {
            return;
        }
        let saved = self.session(Provider::AppleMusic);
        let storefront = Some(message.storefront).filter(|s| !s.trim().is_empty());
        let renewed = Session {
            provider: Provider::AppleMusic,
            access_token: message.developer_token,
            secondary_token: Some(message.user_token),
            storefront: storefront.or_else(|| saved.as_ref()?.storefront.clone()),
            expires_at: None,
        };
        if saved.as_ref() != Some(&renewed) {
            let mut state = lock(&self.player(Provider::AppleMusic).0);
            if state.light.is_some() {
                state.light = Some(renewed.clone());
            }
            drop(state);
            self.renew(renewed);
            self.net.log("Apple Music sign-in renewed.");
        }
    }

    fn on_spotify_message(self: &Arc<Self>, message: spotify_bridge::Message) {
        let provider = Provider::Spotify;
        match message.kind {
            "ready" => {
                self.set_ready(provider, true);
                self.net.log("Spotify player ready.");
            }
            "signedOut" => {
                self.net.log(format!(
                    "Spotify's light page did not work: {}",
                    message.message
                ));
                self.set_ready(provider, false);
            }
            "unreachable" => self.player_page_lost(provider, &message.message),
            "note" => self.net.log(message.message),
            "stalled" => lock(&self.player(provider).0)
                .session
                .hold(message.position_ms),
            "unavailable" => {
                self.net.log(format!(
                    "Spotify can't play full tracks here: {}",
                    message.message
                ));
                let ready = {
                    let mut state = lock(&self.player(provider).0);
                    state.unavailable = Some(message.message);
                    Arc::clone(&state.ready)
                };
                ready.finish(Readiness::SignedOut);
                // Spotify in Rise is for Premium accounts only; one signed in before that was
                // checked is signed out.
                if message.premium_required {
                    self.sign_out(provider);
                }
            }
            "token" => self.on_spotify_token(message),
            "loaded" => {
                self.net.log(format!(
                    "Spotify started a {} s track in {} ms. {}",
                    message.duration_ms / 1000,
                    message.start_ms,
                    message.message
                ));
                let loaded = Loaded {
                    failure: None,
                    is_final: false,
                    duration: message.duration_ms,
                    song: NowPlaying {
                        title: message.title,
                        artist: message.artist,
                        album: message.album,
                        ..NowPlaying::default()
                    },
                };
                self.finish_load(provider, &message.request_id, loaded);
            }
            "loadFailed" => {
                let loaded = Loaded {
                    failure: Some(message.message),
                    is_final: message.is_final,
                    ..Loaded::default()
                };
                self.finish_load(provider, &message.request_id, loaded);
            }
            "state" => {
                let (position, duration) = (message.position_ms, message.duration_ms);
                let _ = self.report(provider, position, duration, message.is_playing);
            }
            "ended" => self.on_ended(provider),
            "error" => {
                self.net
                    .log(format!("Spotify player error: {}", message.message));
                let had_item = lock(&self.player(provider).0)
                    .session
                    .failed(Instant::now());
                self.on_error(provider, had_item, message.message);
            }
            _ => {}
        }
    }

    /// The page renews its own token. Saving it keeps the app's other Spotify requests signed in.
    fn on_spotify_token(&self, message: spotify_bridge::Message) {
        if message.access_token.trim().is_empty() {
            return;
        }
        // Spotify's private endpoints need the client token of its web app too; without one, this
        // waits for the next renewal. The light page's token is good without.
        let is_light = lock(&self.player(Provider::Spotify).0).is_spotify_light;
        let client_token = Some(message.client_token).filter(|t| !t.trim().is_empty());
        let client_token = if is_light {
            None
        } else {
            let saved = || self.session(Provider::Spotify)?.secondary_token;
            let Some(token) = client_token.or_else(saved).filter(|t| !t.trim().is_empty()) else {
                return;
            };
            Some(token)
        };
        let expiry = message.expires_at_ms;
        self.renew(Session {
            provider: Provider::Spotify,
            access_token: message.access_token,
            secondary_token: client_token,
            storefront: None,
            expires_at: Some(if expiry > 0 {
                expiry
            } else {
                now_ms() + 50 * 60_000
            }),
        });
    }

    /// A later sign-in or sign-out inside the page replaces the answer the next item sees.
    fn set_ready(&self, provider: Provider, is_signed_in: bool) {
        let ready = {
            let mut state = lock(&self.player(provider).0);
            if state.ready.known().is_some() {
                state.expect_ready();
            }
            Arc::clone(&state.ready)
        };
        ready.finish(if is_signed_in {
            Readiness::SignedIn
        } else {
            Readiness::SignedOut
        });
    }

    /// The item counts as open from here on, so that the reports that follow are its own.
    fn finish_load(&self, provider: Provider, request: &str, loaded: Loaded) {
        let answer = {
            let mut state = lock(&self.player(provider).0);
            let Some(load) = state.loads.get(request).cloned() else {
                return;
            };
            if loaded.failure.is_none() {
                state.session.opened(loaded.duration, load.is_station);
                // The player names a station's first song before the station counts as open.
                state.station = load.is_station.then(|| NowPlaying {
                    path: load.path,
                    ..loaded.song.clone()
                });
            }
            load.answer
        };
        answer.finish(loaded);
    }

    fn fail_load(&self, provider: Provider, request: &str, why: String) {
        let loaded = Loaded {
            failure: Some(why),
            ..Loaded::default()
        };
        self.finish_load(provider, request, loaded);
    }

    pub(super) fn on_ended(&self, provider: Provider) {
        if lock(&self.player(provider).0).session.ended() {
            self.shell().player_event(provider, &PlayerEvent::Completed);
        }
    }

    /// A failure while an item is being loaded is reported by the load instead.
    fn on_error(&self, provider: Provider, had_item: bool, detail: String) {
        if had_item && lock(&self.player(provider).0).loads.is_empty() {
            self.shell()
                .player_event(provider, &PlayerEvent::Failed { detail });
        }
    }
}

fn opened(song: NowPlaying) -> PlayerOpened {
    PlayerOpened {
        title: song.title,
        artist: song.artist,
        album: song.album,
        ..PlayerOpened::default()
    }
}

fn run_order(provider: Provider, call: &str, starts_item: bool) -> Order {
    let bridge = bridge(provider);
    // The web app's script does not have everything the light page's does.
    let name = call.split('(').next().unwrap_or_default();
    Order::Run {
        script: format!("window.{bridge} && window.{bridge}.{name} && window.{bridge}.{call};"),
        starts_item,
    }
}

/// Whether `MusicKit` alone can be started with a sign-in.
pub(super) fn works_on_light_page(session: &Session) -> bool {
    let has_user = session
        .secondary_token
        .as_ref()
        .is_some_and(|t| !t.is_empty());
    let runs_out = token::expires_at(&session.access_token)
        .is_some_and(|expiry| expiry.saturating_sub(now_ms() / 1000) <= RENEW_TOKEN_BEFORE_S);
    !session.access_token.is_empty() && has_user && !runs_out
}

fn apple_song(message: &apple_bridge::Message, path: String) -> NowPlaying {
    NowPlaying {
        path,
        title: message.title.clone(),
        artist: message.artist.clone(),
        album: message.album.clone(),
        artwork_url: Some(message.artwork_url.clone()).filter(|url| !url.trim().is_empty()),
    }
}
