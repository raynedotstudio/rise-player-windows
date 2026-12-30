//! The streaming services (Apple Music and Spotify): the sign-ins, and everything asked with them.
//!
//! No thread waits for a network answer. A question is started with `rise_client_start`, and when it
//! is over, `Finished` or `Failed` comes with its id. The core makes the requests, unless the shell
//! wants to do that itself: then it is asked for each through [`RiseClientEvents`], and hands the
//! answer to `rise_client_answer`, which moves the question on.

use std::collections::HashMap;
use std::ffi::{c_char, c_void};
use std::future::Future;
use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex, OnceLock, Weak};
use std::time::Duration;

use rise_core::extensions::store::Store;
use rise_core::lyrics::services::Service;
use rise_core::pictures::ColourFor;
use rise_core::streaming::apple::link::{is_library_id, queue_path};
use rise_core::streaming::client::{
    ChannelOrder, Client, DirectOrder, Entry, Failure, HomeTitles, LyricsQuestion, OnAlbum, Order,
    PlayerEvent, Request, Response, SharedCatalog, Shell, SignInLook, SoloistOrder, StillReader,
};
use rise_core::streaming::model::Provider;
use rise_core::tasks::{aside, Task};
use rise_core::visualiser::shelf::Shelf;
use rise_http::{ChannelHappened, Http};
use rise_system::network;
use serde::Serialize;
use serde_json::Value;

use crate::abi::{
    bytes_arg, guard, handle_arg, json_arg, json_buffer, lock, str_arg, write_out, FfiError,
    FfiResult, RiseBuffer, RiseStatus,
};
use crate::call::{open_args, open_method, Args};
use crate::hub::RiseHubCatalog;
use crate::system;
use crate::system::{Browser, Direct, DirectTell, Happened, Soloist, SoloistHappened};
use crate::visualiser::picture_file;

/// For `rise_client_open`: the core makes the network requests and keeps the time itself, so
/// `Send`, `Wait` and `Abandon` only come for what the shell was asked to do. While the computer is
/// offline, it does not try what only adds to a page.
pub const RISE_CORE_NETWORK: u32 = 1;
/// For `rise_client_open`: the core encrypts the sign-ins itself, so `Protect` and `Unprotect` do not
/// come. On Linux and macOS the key is in the user's keyring or keychain.
pub const RISE_CORE_SECRETS: u32 = 2;
/// For `rise_client_open`: the core opens the web views of the services' players itself, so
/// `PlayerOrder` does not come. Not on Linux, whose web view has no DRM module. On macOS the app
/// has to run its main loop.
pub const RISE_CORE_BROWSER: u32 = 4;

/// What the client tells the shell, or asks of it.
#[repr(i32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RiseClientEvent {
    /// Make a request. `id` is the request's; `text` is a JSON object: `url`, `headers` (pairs),
    /// `method` (set when it is neither a GET nor a POST), `contentType` (set for one with a body, which is `data`), `maxBytes` (cut a longer answer off
    /// there), `timeoutMs`, `isExtra` (it need not be tried while the computer is offline) and
    /// `onlyTypes` (when not empty, read the answer's body only if its media type contains one of
    /// these: anything else could be a broadcast that never ends). Give the answer to `rise_client_answer` once, however the
    /// request ends; it may be before this returns.
    Send = 0,
    /// Give `rise_client_answer` this `id` after the milliseconds in `text`.
    Wait = 1,
    /// Nobody needs the answer to the request `id` any more.
    Abandon = 2,
    /// Encrypt `data` for this user on this computer, and give the result to `rise_sink_write` with
    /// `sink`. Writing nothing means it failed.
    Protect = 3,
    /// Decrypt `data` in the same way.
    Unprotect = 4,
    /// Somebody signed in to the service in `text` (JSON), or out of it.
    SessionChanged = 5,
    /// A line for the log is in `text`.
    Log = 6,
    /// `libraryStatus` has something new to say.
    LibraryStatusChanged = 7,
    /// The question `id` is over; `data` is its answer, as JSON unless the question says otherwise.
    Finished = 8,
    /// The question `id` failed, for the reason in `text`: the service answered with something that
    /// cannot be read.
    Failed = 9,
    /// The question `id` failed because the service no longer accepts the sign-in.
    SignedOut = 10,
    /// The songs of the fused library are not the ones they were, so pages should be read again.
    LibraryChanged = 11,
    /// Do something with the web view of a service's player: `text` is a JSON object with the
    /// `provider` and a `kind`, which is `start` (open the view at `url`, and run `script` in every
    /// page before the page's own), `go` (to `url`), `run` (`script`, in the page) or `close`. Do it
    /// after this returns, on the thread for windows, and in the order it was told. Unless `id` is
    /// 0, give `rise_client_answer` that id once it is done: with a status of 200, or of 0 and the
    /// reason in words as the body. A page posts its messages to `chrome.webview` or to the message
    /// handler `rise`; give them to `player.message`, and each page that has loaded to
    /// `player.pageLoaded`.
    PlayerOrder = 12,
    /// Something happened in a service's player: `text` is a JSON object with the `provider` and a
    /// `kind`, which is `completed`, `changed`, `failed` (for the reason in `detail`), `previewOnly` or
    /// `nowPlaying` (a station has moved on to `song`), `remote` (another app of the listener's has
    /// put `song` on, on another device when `isElsewhere`) or `devices` (`spotify.devices` changed).
    PlayerEvent = 13,
}

/// Where the shell puts the bytes an event asked for. Valid only during the event.
#[derive(Debug, Default)]
pub struct RiseSink(Option<Vec<u8>>);

/// Called for each event, on any thread. `text` (UTF-8 without a terminator) and `data` are valid
/// during the call; `sink` is null but where an event says otherwise.
pub type RiseClientEvents = extern "C" fn(
    context: *mut c_void,
    event: RiseClientEvent,
    id: u64,
    text: *const u8,
    text_len: usize,
    data: *const u8,
    data_len: usize,
    sink: *mut RiseSink,
);

const LOOK_FOR_DISCS_MS: u64 = 800;

#[derive(Clone, Copy)]
struct Listener {
    call: RiseClientEvents,
    context: *mut c_void,
}

// SAFETY: the context is only handed back to the caller, who agreed to be called on any thread.
unsafe impl Send for Listener {}
// SAFETY: as above, and at the same time from several.
unsafe impl Sync for Listener {}

impl Listener {
    fn tell(&self, event: RiseClientEvent, id: u64, text: &str, data: &[u8]) {
        self.call(event, id, text, data, std::ptr::null_mut());
    }

    fn call(&self, event: RiseClientEvent, id: u64, text: &str, data: &[u8], sink: *mut RiseSink) {
        (self.call)(
            self.context,
            event,
            id,
            text.as_ptr(),
            text.len(),
            data.as_ptr(),
            data.len(),
            sink,
        );
    }

    fn bytes(&self, event: RiseClientEvent, data: &[u8]) -> Option<Vec<u8>> {
        let mut sink = RiseSink::default();
        self.call(event, 0, "", data, &mut sink);
        sink.0
    }
}

#[derive(Serialize)]
struct OfPlayer<'a, T> {
    provider: Provider,
    #[serde(flatten)]
    what: &'a T,
}

fn to_json<T: Serialize>(value: &T) -> String {
    serde_json::to_string(value).unwrap_or_default()
}

/// The shell, with what the core does in its place.
struct Platform {
    listener: Listener,
    http: Option<Arc<Http>>,
    keeps_secrets: bool,
    browser: Option<Browser>,
    soloist: Soloist,
    direct: Direct,
    client: Arc<OnceLock<Weak<Client>>>,
}

impl std::ops::Deref for Platform {
    type Target = Listener;

    fn deref(&self) -> &Listener {
        &self.listener
    }
}

impl Platform {
    /// Answers an order for a player once it is done. Only one with an id wants to know.
    fn answer_to(&self, id: u64) -> Box<dyn FnOnce(Result<(), String>) + Send> {
        let place = Arc::clone(&self.client);
        Box::new(move |result| {
            let client = place.get().and_then(Weak::upgrade).filter(|_| id != 0);
            if let Some(client) = client {
                let (status, body) = match result {
                    Ok(()) => (200, Vec::new()),
                    Err(why) => (0, why.into_bytes()),
                };
                let response = Response {
                    status,
                    body,
                    ..Response::default()
                };
                client.answer(id, response);
            }
        })
    }
}

impl Shell for Platform {
    fn send(&self, id: u64, request: &Request) {
        match &self.http {
            Some(http) => http.send(id, request.clone()),
            None => self.tell(RiseClientEvent::Send, id, &to_json(request), &request.body),
        }
    }

    fn wait(&self, id: u64, ms: u64) {
        match &self.http {
            Some(http) => http.wait(id, ms),
            None => self.tell(RiseClientEvent::Wait, id, &ms.to_string(), &[]),
        }
    }

    fn abandon(&self, id: u64) {
        // An order for a player is the shell's in any case.
        if !self.http.as_ref().is_some_and(|http| http.abandon(id)) {
            self.tell(RiseClientEvent::Abandon, id, "", &[]);
        }
    }

    fn protect(&self, plain: &[u8]) -> Option<Vec<u8>> {
        if self.keeps_secrets {
            return system::protect(plain);
        }
        self.bytes(RiseClientEvent::Protect, plain)
    }

    fn unprotect(&self, secret: &[u8]) -> Option<Vec<u8>> {
        if self.keeps_secrets {
            return system::unprotect(secret);
        }
        self.bytes(RiseClientEvent::Unprotect, secret)
    }

    fn session_changed(&self, provider: Provider) {
        self.tell(RiseClientEvent::SessionChanged, 0, &to_json(&provider), &[]);
    }

    fn library_changed(&self) {
        self.tell(RiseClientEvent::LibraryChanged, 0, "", &[]);
    }

    fn library_status_changed(&self) {
        self.tell(RiseClientEvent::LibraryStatusChanged, 0, "", &[]);
    }

    fn player_order(&self, id: u64, provider: Provider, order: &Order) {
        if let Some(browser) = &self.browser {
            return browser.order(provider, order.clone(), self.answer_to(id));
        }
        let text = to_json(&OfPlayer {
            provider,
            what: order,
        });
        self.tell(RiseClientEvent::PlayerOrder, id, &text, &[]);
    }

    fn soloist_order(&self, id: u64, order: &SoloistOrder) {
        self.soloist.order(order, self.answer_to(id));
    }

    fn has_direct_player(&self) -> bool {
        system::PLAYS_DIRECT
    }

    fn direct_order(&self, order: &DirectOrder) {
        self.direct.order(order);
    }

    fn utc_offset(&self) -> Option<i32> {
        system::utc_offset()
    }

    fn channel_order(&self, order: &ChannelOrder) {
        // A shell with a network of its own does without the listener's other devices.
        let Some(http) = &self.http else { return };
        let ChannelOrder::Open {
            url,
            ping,
            ping_every_ms,
        } = order
        else {
            http.close_channel();
            return;
        };
        let place = Arc::clone(&self.client);
        let every = Duration::from_millis(*ping_every_ms);
        http.open_channel(url.clone(), (*ping).to_owned(), every, move |happened| {
            let Some(client) = place.get().and_then(Weak::upgrade) else {
                return;
            };
            match happened {
                ChannelHappened::Said(text) => {
                    if let Ok(message) = serde_json::from_str(&text) {
                        client.channel_said(&message);
                    }
                }
                ChannelHappened::Lost => client.channel_lost(),
            }
        });
    }

    fn player_event(&self, provider: Provider, event: &PlayerEvent) {
        let text = to_json(&OfPlayer {
            provider,
            what: event,
        });
        self.tell(RiseClientEvent::PlayerEvent, 0, &text, &[]);
    }

    fn log(&self, line: &str) {
        self.tell(RiseClientEvent::Log, 0, line, &[]);
    }
}

type Running = Arc<Mutex<HashMap<u64, Option<Arc<Task>>>>>;

/// A client. Opaque to callers. Every call is thread-safe.
pub struct RiseClient {
    pub(crate) client: Arc<Client>,
    listener: Listener,
    http: Option<Arc<Http>>,
    running: Running,
    /// The last question of extensions to each method that only wants its newest answered.
    asked: Mutex<HashMap<String, u64>>,
}

impl std::fmt::Debug for RiseClient {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("RiseClient").finish_non_exhaustive()
    }
}

impl RiseClient {
    /// Gives up the last question to `method`, as `id` now asks it.
    fn replace(&self, method: &str, id: u64) {
        let last = lock(&self.asked).insert(method.to_owned(), id);
        let Some(last) = last else { return };
        // One that is not running is over.
        let Some(task) = lock(&self.running).remove(&last) else {
            return;
        };
        if let Some(task) = task {
            task.cancel();
        }
        self.listener
            .tell(RiseClientEvent::Finished, last, "", b"null");
    }
}

/// Tells the shell that a question is over, whatever ends it.
struct Ending {
    listener: Listener,
    running: Running,
    id: u64,
    told: bool,
}

impl Ending {
    fn tell(mut self, event: RiseClientEvent, text: &str, data: &[u8]) {
        self.told = true;
        // A question that was cancelled has nobody to tell.
        if lock(&self.running).remove(&self.id).is_some() {
            self.listener.tell(event, self.id, text, data);
        }
    }
}

impl Drop for Ending {
    fn drop(&mut self) {
        if !self.told && lock(&self.running).remove(&self.id).is_some() {
            let text = "internal error: the question was dropped";
            self.listener
                .tell(RiseClientEvent::Failed, self.id, text, &[]);
        }
    }
}

/// Where the browser of the services' players keeps who is signed in to their pages.
fn browser_folder(folder: &Path) -> PathBuf {
    folder.join("StreamingWebView")
}

fn follow_browser(
    client: &Arc<Client>,
    listener: Listener,
    provider: Provider,
    happened: Happened,
) {
    match happened {
        Happened::Loaded { url } => client.player_page_loaded(provider, &url),
        Happened::Lost { why } => client.player_page_lost(provider, &why),
        Happened::Said { source, message } => client.player_message(provider, &source, &message),
        Happened::Noted { line } => {
            let line = format!("{}: {line}", to_json(&provider));
            listener.tell(RiseClientEvent::Log, 0, &line, &[]);
        }
    }
}

/// Opens a client whose sign-ins and library are kept in `folder`, and what can be found again in
/// `cache_folder`, and writes its handle to `out`. There should be one for the whole program: it
/// remembers what the services said. `core_does` is what the shell leaves to the core: a sum of
/// `RISE_CORE_NETWORK`, `RISE_CORE_SECRETS` and `RISE_CORE_BROWSER`, or 0.
///
/// # Safety
/// The folders must be valid string arguments and `out` writable. `events` must be callable from any
/// thread with `context` for as long as the program runs, or until `rise_client_close` returns and
/// every request has been answered.
#[no_mangle]
pub unsafe extern "C" fn rise_client_open(
    folder: *const c_char,
    cache_folder: *const c_char,
    core_does: u32,
    events: RiseClientEvents,
    context: *mut c_void,
    out: *mut *mut RiseClient,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (folder, cache_folder) = unsafe {
            (
                PathBuf::from(str_arg(folder, "folder")?),
                PathBuf::from(str_arg(cache_folder, "cache_folder")?),
            )
        };
        let listener = Listener {
            call: events,
            context,
        };
        let keeps_secrets = core_does & RISE_CORE_SECRETS != 0;
        let has_browser = core_does & RISE_CORE_BROWSER != 0;
        if core_does & !(RISE_CORE_NETWORK | RISE_CORE_SECRETS | RISE_CORE_BROWSER) != 0
            || (keeps_secrets && !system::KEEPS_SECRETS)
            || (has_browser && !system::HAS_BROWSER)
        {
            return Err(FfiError::invalid(
                "`core_does` has what this core cannot do",
            ));
        }
        // The answers go to a client that is made with what gives them.
        let place = Arc::new(OnceLock::<Weak<Client>>::new());
        let http = (core_does & RISE_CORE_NETWORK != 0).then(|| {
            let place = Arc::clone(&place);
            Arc::new(Http::new(system::proxy_script(), move |id, response| {
                if let Some(client) = place.get().and_then(Weak::upgrade) {
                    client.answer(id, response);
                }
            }))
        });
        if let Some(http) = &http {
            let http = Arc::downgrade(http);
            network::follow(move |is_online| {
                if let Some(http) = http.upgrade() {
                    http.set_online(is_online);
                }
            });
        }
        let browser = has_browser.then(|| {
            let place = Arc::clone(&place);
            let tell = move |provider, happened| {
                if let Some(client) = place.get().and_then(Weak::upgrade) {
                    follow_browser(&client, listener, provider, happened);
                }
            };
            Browser::new(&browser_folder(&folder), Arc::new(tell))
        });
        let soloist = {
            let place = Arc::clone(&place);
            Soloist::new(Arc::new(move |happened| {
                if let Some(client) = place.get().and_then(Weak::upgrade) {
                    match happened {
                        SoloistHappened::Said(message) => client.soloist_said(&message),
                        SoloistHappened::Lost(code) => client.soloist_lost(code),
                    }
                }
            }))
        };
        let direct = {
            let place = Arc::clone(&place);
            let tell: DirectTell = Arc::new(move |song, event| {
                if let Some(client) = place.get().and_then(Weak::upgrade) {
                    client.direct_said(song, event);
                }
            });
            Direct::new(&folder.join("PlayReady"), tell)
        };
        let platform = Platform {
            listener,
            http: http.clone(),
            keeps_secrets,
            browser,
            soloist,
            direct,
            client: Arc::clone(&place),
        };
        let shared = Client::new(folder, cache_folder, Box::new(platform));
        let _ = place.set(Arc::downgrade(&shared));
        let client = RiseClient {
            client: shared,
            listener,
            http,
            running: Running::default(),
            asked: Mutex::default(),
        };
        // SAFETY: caller contract.
        unsafe { write_out(out, Box::into_raw(Box::new(client)), "out") }
    })
}

/// Releases a client, and drops its questions without an answer. Null is ignored.
///
/// # Safety
/// `client` must be null or a handle from `rise_client_open` that is not in use and not used again.
#[no_mangle]
pub unsafe extern "C" fn rise_client_close(client: *mut RiseClient) {
    if client.is_null() {
        return;
    }
    // SAFETY: the caller hands back ownership of a pointer from Box::into_raw.
    let client = unsafe { Box::from_raw(client) };
    client.client.close();
    if let Some(http) = &client.http {
        http.close();
    }
    let running = std::mem::take(&mut *lock(&client.running));
    for task in running.into_values().flatten() {
        task.cancel();
    }
}

/// Puts the bytes an event asked for in its sink.
///
/// # Safety
/// `sink` must be the one of an event that has not returned, and `data` readable for `len` bytes.
#[no_mangle]
pub unsafe extern "C" fn rise_sink_write(
    sink: *mut RiseSink,
    data: *const u8,
    len: usize,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let bytes = unsafe { bytes_arg(data, len, "data") }?.to_vec();
        // SAFETY: caller contract; the event holds no other reference while it runs.
        let sink =
            unsafe { sink.as_mut() }.ok_or_else(|| FfiError::invalid("`sink` must not be null"))?;
        sink.0 = Some(bytes);
        Ok(())
    })
}

/// Hands over how the request `id` ended: its HTTP status, or 0 when there was no answer, and the
/// answer itself. `url` is where it came from after any redirects, and `media_type` its type without
/// parameters; either may be null when it is not known. Also ends a `Wait`, with a status of 0. What
/// was waiting for it goes on before this returns. An id that nobody waits for any more is ignored.
///
/// # Safety
/// `client` must be a live handle, `body` readable for `len` bytes, and `url` and `media_type` null
/// or valid string arguments.
#[no_mangle]
pub unsafe extern "C" fn rise_client_answer(
    client: *const RiseClient,
    id: u64,
    status: u16,
    body: *const u8,
    len: usize,
    url: *const c_char,
    media_type: *const c_char,
) -> RiseStatus {
    guard(|| {
        let text = |value: *const c_char, name| -> FfiResult<String> {
            if value.is_null() {
                return Ok(String::new());
            }
            // SAFETY: caller contract.
            Ok(unsafe { str_arg(value, name) }?.to_owned())
        };
        let response = Response {
            status,
            // SAFETY: caller contract.
            body: unsafe { bytes_arg(body, len, "body") }?.to_vec(),
            url: text(url, "url")?,
            media_type: text(media_type, "media_type")?,
        };
        // SAFETY: caller contract.
        let client = unsafe { handle_arg(client, "client") }?;
        client.client.answer(id, response);
        Ok(())
    })
}

/// Asks about the sign-ins and what is known already, which needs no network: calls the function named `method` with the
/// members of the JSON object `args`, and writes its result as JSON.
///
/// # Safety
/// `client` must be a live handle, `method` and `args` valid string arguments and `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_client_call(
    client: *const RiseClient,
    method: *const c_char,
    args: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (client, method, args) = unsafe {
            (
                handle_arg(client, "client")?,
                str_arg(method, "method")?,
                Args(json_arg(args, "args")?),
            )
        };
        let answer = call(&client.client, method, &args)?;
        // SAFETY: caller contract.
        unsafe { write_out(out, answer, "out") }
    })
}

fn call(client: &Arc<Client>, method: &str, a: &Args) -> FfiResult<RiseBuffer> {
    match method {
        "session" => return json_buffer(&client.session(a.get("provider")?)),
        "hasSignedIn" => return json_buffer(&client.has_signed_in(a.get("provider")?)),
        // The one the listener wants first is first, which `putFirst` says.
        "signedInProviders" => return json_buffer(&client.signed_in_providers()),
        "putFirst" => client.put_first(a.get("provider")?),
        "signIn" => client.sign_in(a.get("session")?),
        // A sign-in on the service's own page, which the shell shows. `lookAtSignIn` goes with it.
        "beginSignIn" => return json_buffer(&client.begin_sign_in(a.get("provider")?)),
        "leaveSignInPage" => client.leave_sign_in_page(),
        "renew" => client.renew(a.get("session")?),
        "signOut" => client.sign_out(a.get("provider")?),
        "keepSetUp" => client.keep_set_up(),
        "ytDlp" => return json_buffer(&client.yt_dlp_info()),
        "readyStream" => return json_buffer(&client.ready_stream(a.text("url")?)),
        "forgetStream" => client.forget_stream(a.text("url")?),
        "forgetPages" => client.forget_pages(),
        "forgetStills" => client.forget_stills(),
        // The fused library. The first time, this reads the library that was saved.
        "fuseLibrary" => client.fuse_library(a.get("isOn")?, a.get("coverFolder")?),
        "libraryStatus" => return json_buffer(&client.library_status()),
        "libraryStatuses" => return json_buffer(&client.library_statuses()),
        "fusedProviders" => return json_buffer(&client.fused_providers()),
        "libraryCover" => return json_buffer(&client.library_cover(a.text("path")?)),
        // What songs without a file are called, by path.
        "setTrackDetails" => client.set_track_details(a.text("path")?, a.get("details")?),
        // A page that searches the catalogue as the listener types.
        "searchPage.open" => return json_buffer(&client.open_search_page()),
        "searchPage.close" => client.close_search_page(a.get("page")?),
        "searchPage.look" => {
            let (query, provider, filter) =
                (a.text("query")?, a.get("provider")?, a.get("filter")?);
            return json_buffer(
                &client.with_search_page(a.get("page")?, |page| page.look(query, provider, filter)),
            );
        }
        "searchPage.answered" => {
            let (question, kinds) = (a.get("question")?, a.get("kinds")?);
            return json_buffer(
                &client.with_search_page(a.get("page")?, |page| page.answered(&question, kinds)),
            );
        }
        // The songs of playlists, as those have them.
        "noteSongs" => client.note_songs(a.get("songs")?),
        "noteStationSong" => {
            return json_buffer(&client.note_station_song(a.text("path")?, a.get("song")?));
        }
        "trackDetails" => return json_buffer(&client.track_details(a.text("path")?)),
        // What to show of an item, without waiting. `readSong` reads its file, so not on the thread that draws.
        "song" => return json_buffer(&client.song(a.text("path")?)),
        "readSong" => return json_buffer(&client.read_song(a.text("path")?)),
        "forgetSong" => client.forget_song(a.text("path")?),
        "openingDetails" => return json_buffer(&client.opening_details(a.text("path")?)),
        // The services' own players, each in a web view of the shell's. What they play is told by
        // `rise_client_player_state`.
        "player.attach" => client.attach_player(a.get("provider")?, a.get("isAttached")?),
        "player.ready" => client.ready_player(a.get("provider")?),
        "player.warmUp" => client.warm_up_player(a.get("provider")?),
        "player.pageLoaded" => client.player_page_loaded(a.get("provider")?, a.text("url")?),
        // `source` is the address of the page that said `message`, which is JSON as it was posted.
        "player.pageLost" => client.player_page_lost(a.get("provider")?, a.text("why")?),
        "player.message" => client.player_message(
            a.get("provider")?,
            a.text("source")?,
            &a.get::<Value>("message")?,
        ),
        "player.setUp" => client.set_up_player(a.get("provider")?, &a.get("settings")?),
        "player.prepare" => client.prepare_in_player(a.text("path")?),
        "player.toggle" => client.toggle_player(a.get("provider")?),
        "player.skip" => client.skip_in_player(a.get("provider")?),
        "player.stop" => client.stop_player(a.get("provider")?),
        "player.seek" => client.seek_player(a.get("provider")?, a.get("position")?),
        "player.stationSong" => {
            return json_buffer(&client.player_station_song(a.get("provider")?))
        }
        // Spotify's player without a browser. It is set up with the question `soloist.setUp`.
        // Whether the next song is up to another of Spotify's apps, which `player.skip` goes on in.
        "spotify.followsOtherApp" => return json_buffer(&client.follows_other_app()),
        // The listener's devices, which the event `devices` tells has changed.
        "spotify.devices" => return json_buffer(&client.spotify_devices()),
        // Of the other device that plays, from 0 to 100.
        "spotify.setVolume" => client.set_spotify_volume(a.get("volume")?),
        // Its volume afterwards, or null.
        "spotify.toggleMute" => return json_buffer(&client.toggle_spotify_mute()),
        // What the app has after the song that plays, for Spotify's other apps to show too.
        "spotify.setQueue" => client.set_spotify_queue(a.get("songs")?),
        "soloist.status" => return json_buffer(&client.soloist_status()),
        // Spotify's page with the listener's key. `soloist.lookAtKey` goes with it.
        "soloist.keyPage" => return json_buffer(&client.soloist_key_page()),
        "soloist.retry" => client.retry_soloist(),
        "soloist.forget" => client.forget_soloist(),
        // The picture itself, not JSON; empty when it is not here yet.
        "readyArtwork" => {
            let picture = client.ready_artwork(a.text("path")?);
            let picture = picture.map_or_else(Vec::new, Arc::unwrap_or_clone);
            return Ok(RiseBuffer::from_vec(picture));
        }
        // As above, by the `cover` of a song.
        "songCover" => {
            let picture = client.song_cover(a.text("cover")?);
            let picture = picture.map_or_else(Vec::new, |it| it.to_vec());
            return Ok(RiseBuffer::from_vec(picture));
        }
        _ => return Err(FfiError::invalid(format!("unknown method `{method}`"))),
    }
    json_buffer(&Value::Null)
}

/// Asks the streaming services something: starts the function named `method` with the members of
/// the JSON object `args`. `id` is the caller's own name for the question, not used by another that
/// is running. It ends with one event of `Finished`, `Failed` or `SignedOut`, which can come before
/// this returns; or with none, after `rise_client_cancel` or when this does not return `Ok`.
///
/// # Safety
/// `client` must be a live handle, `method` and `args` valid string arguments.
#[no_mangle]
pub unsafe extern "C" fn rise_client_start(
    client: *const RiseClient,
    id: u64,
    method: *const c_char,
    args: *const c_char,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (client, method, args) = unsafe {
            (
                handle_arg(client, "client")?,
                str_arg(method, "method")?,
                Args(json_arg(args, "args")?),
            )
        };
        let question = Question { client, id };
        question.start(method, &args)
    })
}

/// Asks something that the library helps to answer, as another question like those of
/// `rise_client_start`. The names and arguments are in the table in `ask_with_library`. `library` may
/// be null, and may be closed before the question is over.
///
/// # Safety
/// `client` must be a live handle, `library` null or a live handle, and `method` and `args` valid
/// string arguments.
#[no_mangle]
pub unsafe extern "C" fn rise_client_ask_library(
    client: *const RiseClient,
    id: u64,
    library: *const RiseHubCatalog,
    method: *const c_char,
    args: *const c_char,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (client, library, method, a) = unsafe {
            (
                handle_arg(client, "client")?,
                library.as_ref().map(|library| Arc::clone(&library.0)),
                str_arg(method, "method")?,
                Args(json_arg(args, "args")?),
            )
        };
        ask_with_library(&Question { client, id }, library, method, &a)
    })
}

/// Asks something that the library helps to answer and that needs no network, and writes the answer as
/// JSON. The only `method` is `knownSongs`: the songs that `entry` stands for, or null when a service
/// has to be asked.
///
/// # Safety
/// As `rise_client_ask_library`; `out` must be writable.
#[no_mangle]
pub unsafe extern "C" fn rise_client_call_library(
    client: *const RiseClient,
    library: *const RiseHubCatalog,
    method: *const c_char,
    args: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (client, library, method, a) = unsafe {
            (
                handle_arg(client, "client")?,
                library.as_ref().map(|library| Arc::clone(&library.0)),
                str_arg(method, "method")?,
                Args(json_arg(args, "args")?),
            )
        };
        let answer = match method {
            "knownSongs" => json_buffer(&client.client.known_songs(&library, &a.get("entry")?)),
            _ => Err(FfiError::invalid(format!("unknown method `{method}`"))),
        }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, answer, "out") }
    })
}

/// Windows has stills of its own, which the file manager shows too.
#[cfg(windows)]
const STILLS: StillReader = StillReader(rise_system::still::of);
#[cfg(not(windows))]
const STILLS: StillReader = StillReader(rise_mpv::still::of);

/// `isOnline` is whether to ask the services.
fn ask_with_library(
    question: &Question<'_>,
    library: SharedCatalog,
    method: &str,
    a: &Args,
) -> FfiResult<()> {
    let c = Arc::clone(&question.client.client);
    match method {
        // Songs for Smart queue to add, by path. `playing` is `{path, title, artist}`, `queued` an
        // array of the same, and `taste` is from the settings.
        "moreSongs" => {
            let (playing, queued) = (a.get("playing")?, a.get("queued")?);
            let (taste, is_online) = (a.get("taste")?, a.get("isOnline")?);
            question.run(async move {
                c.more_songs(library, playing, queued, taste, is_online)
                    .await
            })
        }
        // The page an item's album has: `{library?, service?, miss?}`, with an entry of the library or
        // an album of the service.
        "albumPlace" => {
            let (paths, is_online) = (a.get("paths")?, a.get("isOnline")?);
            let (title, artist) = (a.text("title")?.to_owned(), a.text("artist")?.to_owned());
            question.run(async move {
                c.album_place(library, paths, &title, &artist, is_online)
                    .await
            })
        }
        // As above, for its artist: `{name?, service?, miss?}`.
        "artistPlace" => {
            let (paths, is_online): (Vec<String>, _) = (a.get("paths")?, a.get("isOnline")?);
            let (title, artist) = (a.text("title")?.to_owned(), a.text("artist")?.to_owned());
            question.run(async move {
                c.artist_place(library, &paths, &title, &artist, is_online)
                    .await
            })
        }
        // The songs that `entry` stands for: `{songs, problem}`.
        "songsOf" => {
            let (entry, all) = (a.get::<Entry>("entry")?, a.get("all")?);
            question.run(async move { c.songs_behind(library, entry, all).await })
        }
        // Entries of the library, one for each of `paths`, which it need not have.
        "playlistRows" => {
            let paths = a.get("paths")?;
            question.run(async move { c.playlist_rows(library, paths).await })
        }
        // `{library, service, isSignedIn}`. `url` is the album's page on Apple Music, or null.
        "moreAlbums" => {
            let (title, artist) = (a.text("title")?.to_owned(), a.text("artist")?.to_owned());
            let url: Option<String> = a.get("url")?;
            question.run(async move {
                c.more_albums(library, &title, &artist, url.as_deref())
                    .await
            })
        }
        // `{path, title, artist}` for each of `paths`.
        "namesOf" => {
            let paths = a.get("paths")?;
            question.run(async move { c.names_of(library, paths) })
        }
        _ => Err(FfiError::invalid(format!("there is no method `{method}`"))),
    }
}

/// Stops a question. Nothing more is told of it, unless that is being told right now.
///
/// # Safety
/// `client` must be a live handle.
#[no_mangle]
pub unsafe extern "C" fn rise_client_cancel(client: *const RiseClient, id: u64) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let client = unsafe { handle_arg(client, "client") }?;
        let task = lock(&client.running).remove(&id).flatten();
        if let Some(task) = task {
            task.cancel();
        }
        Ok(())
    })
}

#[allow(clippy::unnecessary_wraps)] // As `Question::run_as` has it.
fn bytes_of(file: Option<Vec<u8>>) -> Result<Vec<u8>, String> {
    Ok(file.unwrap_or_default())
}

struct Question<'a> {
    client: &'a RiseClient,
    id: u64,
}

impl Question<'_> {
    /// Runs work whose answer always means something.
    fn run<T: Serialize>(&self, work: impl Future<Output = T> + Send + 'static) -> FfiResult<()> {
        self.try_run(async move { Ok(work.await) })
    }

    fn try_run<T: Serialize>(
        &self,
        work: impl Future<Output = Result<T, Failure>> + Send + 'static,
    ) -> FfiResult<()> {
        self.run_as(work, |answer| {
            serde_json::to_vec(&answer).map_err(|error| error.to_string())
        })
    }

    /// Runs work whose answer crosses as the bytes that `write` makes of it.
    fn run_as<T>(
        &self,
        work: impl Future<Output = Result<T, Failure>> + Send + 'static,
        write: impl FnOnce(T) -> Result<Vec<u8>, String> + Send + 'static,
    ) -> FfiResult<()> {
        let running = &self.client.running;
        if lock(running).insert(self.id, None).is_some() {
            return Err(FfiError::invalid(format!(
                "a question {} is running already",
                self.id
            )));
        }
        let ending = Ending {
            listener: self.client.listener,
            running: Arc::clone(running),
            id: self.id,
            told: false,
        };
        let task = Task::start(async move {
            match work.await {
                Ok(answer) => match write(answer) {
                    Ok(answer) => ending.tell(RiseClientEvent::Finished, "", &answer),
                    Err(error) => ending.tell(RiseClientEvent::Failed, &error, &[]),
                },
                Err(Failure::SignedOut(why)) => ending.tell(RiseClientEvent::SignedOut, &why, &[]),
                Err(Failure::Unreadable(why)) => ending.tell(RiseClientEvent::Failed, &why, &[]),
            }
        });
        // It may be over already, or have been cancelled on another thread meanwhile.
        let is_running = lock(running)
            .get_mut(&self.id)
            .map(|place| *place = Some(Arc::clone(&task)))
            .is_some();
        if !is_running {
            task.cancel();
        }
        Ok(())
    }

    /// The names in quotes after a method are its arguments.
    fn start(&self, method: &str, a: &Args) -> FfiResult<()> {
        let c = Arc::clone(&self.client.client);
        let text = |name: &str| a.text(name).map(str::to_owned);
        match method {
            // For an extension: another `method` with its `args`, if that is one it may use. With
            // `replacesLast`, an earlier question to the same method is given up, and answered null.
            "extensions.ask" => {
                let method = open_method(a)?;
                if a.get::<Option<bool>>("replacesLast")?.unwrap_or_default() {
                    self.client.replace(method, self.id);
                }
                self.start(method, &open_args(a)?)
            }

            // What a link plays, and what a playlist's page shows.
            "collection" => {
                let url = text("url")?;
                self.run(async move { c.collection(&url).await })
            }
            "playlistDetails" => {
                let url = text("url")?;
                self.run(async move { c.playlist_details(&url).await })
            }

            // Songs and albums from anywhere.
            "origin" => {
                let item = text("pathOrUrl")?;
                self.run(async move { c.origin(&item, c.known_song(&item)).await })
            }
            "catalogSongId" => {
                let id = text("libraryId")?;
                if !is_library_id(&id) {
                    return Err(FfiError::invalid("`libraryId` is not a library song's"));
                }
                let known = queue_path(&id).and_then(|path| c.known_song(&path));
                self.try_run(async move { c.catalog_song_id(&id, known).await })
            }
            "albumVideos" => {
                let (title, artist) = (text("title")?, text("artist")?);
                let paths: Vec<String> = a.get("paths")?;
                let known = c.known_apple_song(&paths);
                self.run(async move { c.album_videos(&title, &artist, &paths, known).await })
            }
            "canvas" => {
                let (title, artist) = (text("title")?, text("artist")?);
                let url: Option<String> = a.get("albumUrl")?;
                self.run(async move { c.canvas(&title, &artist, url.as_deref()).await })
            }
            "songCanvas" => {
                let (title, artist) = (text("title")?, text("artist")?);
                let path: Option<String> = a.get("path")?;
                self.run(async move { c.song_canvas(&title, &artist, path.as_deref()).await })
            }
            "artistPictures" => {
                let name = text("name")?;
                self.run(async move { c.artist_pictures(&name).await })
            }
            "storePage" => {
                let path = text("path")?;
                self.try_run(async move { c.store_page(&path, c.known_song(&path)).await })
            }
            // `ofAlbum` is for a song that stands for its album.
            "embedCode" => {
                let (item, of_album) = (text("item")?, a.get("ofAlbum")?);
                self.try_run(
                    async move { c.embed_code(&item, of_album, c.known_song(&item)).await },
                )
            }
            // `kind` is one of the library's, and `path` where the item is, if anywhere.
            "shareLink" => {
                let (title, artist) = (text("title")?, text("artist")?);
                let (service, kind) = (a.get("service")?, a.get("kind")?);
                let path: Option<String> = a.get("path")?;
                self.run(async move {
                    c.share_link(service, kind, &title, &artist, path.as_deref())
                        .await
                })
            }
            "discRelease" => {
                let (id, count) = (text("discId")?, a.get("trackCount")?);
                self.run(async move { c.disc_release(&id, count).await })
            }
            // Files. Their answers are the bytes themselves, not JSON; empty when there are none.
            "discCover" => {
                let release = text("releaseId")?;
                self.run_as(async move { Ok(c.disc_cover(&release).await) }, bytes_of)
            }
            "download" => {
                let (url, most) = (text("url")?, a.get("maxBytes")?);
                self.run_as(async move { Ok(c.download(url, most).await) }, bytes_of)
            }
            // Presets of the visualiser. The `shelf` is where the files are.
            "visualiser.install" => {
                let (shelf, url, name) =
                    (a.get::<Shelf>("shelf")?, text("url")?, text("fileName")?);
                self.run(async move { c.install_preset(&shelf, &url, &name).await })
            }
            // The file of a picture `of` one, which is drawn if it has not been. Null when it could
            // not be downloaded.
            "visualiser.picture" => {
                let (shelf, of) = (a.get("shelf")?, a.get("of")?);
                self.try_run(async move { picture_file(&c, shelf, of).await })
            }
            // The whole video of a playlist that `artworkStream` gave.
            "artworkFile" => {
                let playlist = text("playlist")?;
                self.run_as(async move { c.artwork_file(&playlist).await }, Ok)
            }

            // Lyrics and who made a song. A `song` has a `path`, `title`, `artist`, `album`, `seconds`.
            "lyrics.online" => {
                let (song, services) = (a.get("song")?, a.get::<Vec<Service>>("services")?);
                self.run(async move { c.online_lyrics(song, &services).await })
            }
            // As the listener's `settings` have it, which may also keep them in the song's file.
            "lyrics.find" => {
                let (song, settings) = (a.get::<LyricsQuestion>("song")?, a.get("settings")?);
                self.run(async move { c.find_lyrics(song, settings).await })
            }
            "lyrics.from" => {
                let (service, song) = (a.get("service")?, a.get::<LyricsQuestion>("song")?);
                self.run(async move { c.lyrics_from(service, &song).await })
            }
            "lyrics.credits" => {
                let (song, online) = (a.get("song")?, a.get("online")?);
                self.run(async move { c.song_credits(song, online).await })
            }

            "devices.firmware" => {
                let (product, current) = (text("productType")?, text("current")?);
                self.run(async move { c.device_firmware(&product, &current).await })
            }

            "newerExtensions" => {
                let (store, with_missing) = (Store::new(a.get("host")?)?, a.get("withMissing")?);
                self.run(async move { c.newer_extensions(&store, with_missing).await })
            }
            "installExtension" => {
                let (store, url) = (Store::new(a.get("host")?)?, text("url")?);
                self.try_run(async move { c.install_extension(store, &url).await })
            }
            "newerRelease" => {
                let current = text("current")?;
                self.run(async move { c.newer_release(&current).await })
            }

            // What plays an item.
            "playable" => {
                let track = a.get("track")?;
                self.run(async move { c.playable(track).await })
            }
            // The place and path of the song to start `tracks` with, which is the one `asked` for
            // when that plays.
            "firstPlayable" => {
                let (tracks, asked) = (a.get("tracks")?, a.get("asked")?);
                self.run(async move { c.first_playable(tracks, asked).await })
            }
            // The path of each of `tracks`, or null.
            "playables" => {
                let tracks = a.get("tracks")?;
                self.run(async move { c.playables(tracks).await })
            }
            // `paths` with the songs behind the links among them, and what was left out.
            "expand" => {
                let paths = a.get("paths")?;
                self.run(async move { c.expand(paths).await })
            }
            "fallback" => {
                let path = text("path")?;
                self.run(async move { c.fallback(&path, c.known_song(&path)).await })
            }
            "directStream" => {
                let (url, is_urgent) = (text("url")?, a.get("isUrgent")?);
                self.run(async move { c.direct_stream(&url, is_urgent).await })
            }
            "openStream" => {
                let url = text("url")?;
                self.run(async move { c.open_stream(&url).await })
            }
            // Looks up what a stream will need, so that it starts at once when its turn comes.
            "prepareStream" => {
                let url = text("url")?;
                self.run(async move { c.prepare_stream(&url).await })
            }
            "streamInfo" => {
                let url = text("url")?;
                self.run(async move { c.stream_info(&url).await })
            }

            // The answer is the picture itself, not JSON; empty when there is none.
            "trackArtwork" => {
                let path = text("path")?;
                let picture = async move { Ok(c.track_artwork(&path).await) };
                self.run_as(picture, |picture| {
                    Ok(picture.map_or_else(Vec::new, Arc::unwrap_or_clone))
                })
            }

            // Apple Music's public pages. A `folder` of null keeps nothing on disk.
            "artistPage" => {
                let (name, id) = (text("name")?, a.get("id")?);
                let (priority, folder) = (a.get("priority")?, a.get("folder")?);
                self.run(async move {
                    c.artist_page(&name, id, priority, folder)
                        .await
                        .as_deref()
                        .cloned()
                })
            }
            "albumPage" => {
                let (title, artist) = (text("title")?, text("artist")?);
                let (url, folder) = (a.get("url")?, a.get("folder")?);
                self.run(async move {
                    c.album_page(&title, &artist, url, folder)
                        .await
                        .as_deref()
                        .cloned()
                })
            }
            "artistUrl" => {
                let name = text("name")?;
                self.run(async move { c.artist_url(&name).await })
            }
            "publicArtistAlbums" => {
                let name = text("name")?;
                self.run(async move { c.public_artist_albums(&name).await })
            }
            // `{video, background}` for the top of a page. `motion` is how large its motion artwork is
            // shown, in pixels, or null to go without.
            "artistHero" => {
                let (name, id) = (text("name")?, a.get("id")?);
                let (folder, motion) = (a.get("folder")?, a.get("motion")?);
                self.run(async move { c.artist_hero(&name, id, folder, motion).await })
            }
            "albumHero" => {
                let (title, artist, url) = (text("title")?, text("artist")?, a.get("url")?);
                let (folder, motion) = (a.get("folder")?, a.get("motion")?);
                self.run(async move { c.album_hero(&title, &artist, url, folder, motion).await })
            }
            // As above, of the first album with motion artwork among `songs`.
            "firstMovingAlbum" => {
                let songs = a.get::<Vec<OnAlbum>>("songs")?;
                let (folder, motion) = (a.get("folder")?, a.get("motion")?);
                self.run(async move { c.first_moving_album(&songs, folder, motion).await })
            }
            // The colour of a picture at a web address or in a file, `for` a `page` or an `accent`.
            "pictureColour" => {
                let (picture, what) = (text("picture")?, a.get::<ColourFor>("for")?);
                self.run(async move { c.picture_colour(&picture, what).await })
            }
            // The file of a still of a video.
            "videoStill" => {
                let (video, folder) = (text("video")?, a.get("folder")?);
                self.run(async move { c.video_still(&video, folder, STILLS).await })
            }
            "artworkStream" => {
                let (url, size) = (text("url")?, a.get("shownSize")?);
                self.run(async move { c.artwork_stream(&url, size).await })
            }
            "artistPicture" => {
                let (name, picture, id) = (text("name")?, a.get("picture")?, a.get("id")?);
                let (priority, folder) = (a.get("priority")?, a.get("folder")?);
                let pages = a.get("pagesFolder")?;
                self.run(async move {
                    c.artist_picture(&name, picture, id, priority, folder, pages)
                        .await
                })
            }
            "smallCover" => {
                let (cover, pixels) = (text("cover")?, a.get("pixels")?);
                let folder = a.get("folder")?;
                self.run(async move { c.small_cover(&cover, pixels, folder).await })
            }

            // The whole catalogue.
            "search" => {
                let term = text("term")?;
                self.run(async move { c.search(&term).await.map(Arc::unwrap_or_clone) })
            }
            "searchFurther" => {
                let (term, category, known) = (text("term")?, a.get("category")?, a.get("known")?);
                self.run(async move { c.search_further(&term, category, known).await })
            }
            "artist" => {
                let (name, known) = (text("name")?, a.get("known")?);
                self.run(async move { c.artist(&name, known).await })
            }
            "artistWhole" => {
                let key = text("key")?;
                self.run(async move { c.artist_whole(&key).await })
            }
            "artistAlbums" => {
                let (artist, url): (_, Option<String>) = (text("artist")?, a.get("albumUrl")?);
                self.run(async move { c.artist_albums(&artist, url.as_deref()).await })
            }
            "songsOf" => {
                let releases = a.get("releases")?;
                self.run(async move { c.songs_of(releases).await })
            }

            // Opens an item in its service's own player, and starts it.
            "player.open" => {
                let path = text("path")?;
                self.run(async move { c.open_in_player(&path).await })
            }

            // What Spotify has after the song at `path`, which the app takes over. The event `queue`
            // tells when the listener has changed it.
            "spotify.queue" => {
                let path = text("path")?;
                self.run(async move { c.spotify_queue(&path).await })
            }
            "spotify.details" => {
                let path = text("path")?;
                self.run(async move { c.spotify_details(&path).await })
            }

            // Moves what plays to one of `spotify.devices`. False when Spotify did not.
            "spotify.playOn" => {
                let id = text("id")?;
                self.run(async move { c.play_spotify_on(&id).await })
            }

            // What to do next, by what the page with the key has now.
            "soloist.lookAtKey" => {
                let look = text("look")?;
                self.run(async move { c.look_at_soloist_key(&look).await })
            }

            // Gets Soloist and starts it with the listener's key. Null when that went well.
            "soloist.setUp" => {
                let key = text("key")?;
                self.run(async move { c.set_up_soloist(&key).await })
            }

            // The listener's own pages, library and account.
            "home" => {
                let (provider, tab) = (a.get("provider")?, a.get("tab")?);
                let (country, titles) = (text("country")?, a.get::<HomeTitles>("titles")?);
                let chip = text("chip")?;
                self.try_run(async move { c.home(provider, tab, &chip, &country, &titles).await })
            }
            "artistConcerts" => {
                let (name, id, country) = (text("name")?, a.get("id")?, text("country")?);
                self.run(async move { c.artist_concerts(&name, id, &country).await })
            }
            "artistStation" => {
                let (name, id) = (text("name")?, a.get("id")?);
                self.run(async move { c.artist_station(&name, id).await })
            }
            "concertCountry" => {
                let country = text("country")?;
                self.run(async move { c.concert_country(&country).await })
            }
            "concertsPage" => {
                let (place, city) = (
                    a.get::<Option<String>>("place")?,
                    a.get::<Option<String>>("city")?,
                );
                let (country, titles) = (text("country")?, a.get::<HomeTitles>("titles")?);
                self.try_run(async move {
                    c.concerts_page(place.as_deref(), city.as_deref(), &country, &titles)
                        .await
                })
            }
            "artistNearbyConcerts" => {
                let (name, id) = (text("name")?, a.get("id")?);
                let (place, country) = (text("place")?, text("country")?);
                self.run(async move { c.artist_nearby_concerts(&name, id, &place, &country).await })
            }
            "concert" => {
                let url = text("url")?;
                self.run(async move { c.concert(&url).await })
            }
            "account" => {
                let provider = a.get("provider")?;
                self.run(async move { c.account(provider).await })
            }
            "libraryPlaylists" => self.run(async move { c.library_playlists().await }),
            // The drive with an audio CD, or the address of the DVD or Blu-ray, once there is one.
            // Cancel the question to stop looking.
            "waitForDisc" => {
                let is_video = a.get("isVideo")?;
                self.run(async move { wait_for_disc(&c, is_video).await })
            }
            // What the services have as liked, or as favourites, and which of them did not say.
            "likedSongs" => self.run(async move { c.liked_on_services().await }),
            "lookAtSignIn" => {
                let (provider, look): (Provider, SignInLook) = (a.get("provider")?, a.get("look")?);
                self.run(async move { c.look_at_sign_in(provider, &look).await })
            }
            _ => Err(FfiError::invalid(format!("unknown method `{method}`"))),
        }
    }
}

async fn wait_for_disc(client: &Client, is_video: bool) -> String {
    loop {
        client.pause(LOOK_FOR_DISCS_MS).await;
        // A drive can take seconds to answer.
        let found = aside(rise_system::cd::inserted).await.unwrap_or_default();
        if let Some(disc) = if is_video {
            found.video
        } else {
            found.audio_cd
        } {
            return disc;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;
    use std::ffi::CString;
    use std::sync::atomic::{AtomicU64, Ordering};

    /// Answers every request with a 500, and keeps the last word on each question.
    #[derive(Default)]
    struct Heard {
        requests: Mutex<Vec<u64>>,
        endings: Mutex<Vec<(RiseClientEvent, u64, String)>>,
        abandoned: AtomicU64,
        library_changes: AtomicU64,
    }

    extern "C" fn hear(
        context: *mut c_void,
        event: RiseClientEvent,
        id: u64,
        text: *const u8,
        text_len: usize,
        data: *const u8,
        data_len: usize,
        sink: *mut RiseSink,
    ) {
        // SAFETY: the test's `Heard` outlives the client, and the slices are valid during the call.
        let (heard, text, data) = unsafe {
            (
                &*context.cast::<Heard>(),
                std::slice::from_raw_parts(text, text_len),
                std::slice::from_raw_parts(data, data_len),
            )
        };
        let words = |bytes: &[u8]| String::from_utf8_lossy(bytes).into_owned();
        match event {
            RiseClientEvent::Send => lock(&heard.requests).push(id),
            RiseClientEvent::Abandon => {
                heard.abandoned.fetch_add(1, Ordering::SeqCst);
            }
            RiseClientEvent::LibraryChanged => {
                heard.library_changes.fetch_add(1, Ordering::SeqCst);
            }
            RiseClientEvent::Protect | RiseClientEvent::Unprotect => {
                // SAFETY: the event's own sink.
                let status = unsafe { rise_sink_write(sink, data.as_ptr(), data.len()) };
                assert_eq!(status, RiseStatus::Ok);
            }
            RiseClientEvent::Finished => lock(&heard.endings).push((event, id, words(data))),
            RiseClientEvent::Failed | RiseClientEvent::SignedOut => {
                lock(&heard.endings).push((event, id, words(text)));
            }
            _ => {}
        }
    }

    struct Stage {
        heard: Box<Heard>,
        client: *mut RiseClient,
        folder: PathBuf,
    }

    impl Stage {
        fn new(name: &str) -> Self {
            Self::with(name, 0)
        }

        fn with(name: &str, core_does: u32) -> Self {
            let folder =
                std::env::temp_dir().join(format!("rise-client-ffi-{name}-{}", std::process::id()));
            let path = CString::new(folder.to_string_lossy().as_ref()).expect("path");
            let heard = Box::<Heard>::default();
            let mut client = std::ptr::null_mut();
            let context = std::ptr::from_ref(heard.as_ref()).cast_mut().cast();
            // SAFETY: valid arguments; `heard` lives as long as the client.
            let status = unsafe {
                rise_client_open(
                    path.as_ptr(),
                    path.as_ptr(),
                    core_does,
                    hear,
                    context,
                    &mut client,
                )
            };
            assert_eq!(status, RiseStatus::Ok);
            Self {
                heard,
                client,
                folder,
            }
        }

        fn call(&self, method: &str, args: &Value) -> Value {
            serde_json::from_slice(&self.bytes(method, args)).expect("json")
        }

        fn bytes(&self, method: &str, args: &Value) -> Vec<u8> {
            let method = CString::new(method).expect("method");
            let args = CString::new(args.to_string()).expect("args");
            let mut out = RiseBuffer::empty();
            // SAFETY: valid arguments, and the buffer is freed once.
            unsafe {
                let status =
                    rise_client_call(self.client, method.as_ptr(), args.as_ptr(), &mut out);
                assert_eq!(status, RiseStatus::Ok);
                if out.data.is_null() {
                    return Vec::new();
                }
                let bytes = std::slice::from_raw_parts(out.data, out.len).to_vec();
                crate::abi::rise_buffer_free(out);
                bytes
            }
        }

        fn start(&self, id: u64, method: &str, args: &Value) -> RiseStatus {
            let method = CString::new(method).expect("method");
            let args = CString::new(args.to_string()).expect("args");
            // SAFETY: valid arguments.
            unsafe { rise_client_start(self.client, id, method.as_ptr(), args.as_ptr()) }
        }

        fn answer(&self, status: u16) {
            self.answer_with(status, b"");
        }

        fn answer_with(&self, status: u16, body: &[u8]) {
            let ids = std::mem::take(&mut *lock(&self.heard.requests));
            for id in ids {
                // SAFETY: a live client, and a body that outlives the call.
                let done = unsafe {
                    rise_client_answer(
                        self.client,
                        id,
                        status,
                        body.as_ptr(),
                        body.len(),
                        std::ptr::null(),
                        std::ptr::null(),
                    )
                };
                assert_eq!(done, RiseStatus::Ok);
            }
        }
    }

    impl Drop for Stage {
        fn drop(&mut self) {
            // SAFETY: closed once.
            unsafe { rise_client_close(self.client) };
            let _ = std::fs::remove_dir_all(&self.folder);
        }
    }

    fn session() -> Value {
        json!({ "session": { "provider": "appleMusic", "accessToken": "a",
            "secondaryToken": "b", "storefront": "gb", "expiresAt": null } })
    }

    #[test]
    fn the_core_can_make_the_requests_itself() {
        use std::io::{Read, Write};
        let server = std::net::TcpListener::bind("127.0.0.1:0").expect("a port");
        let url = format!("http://{}/file", server.local_addr().expect("address"));
        let serving = std::thread::spawn(move || {
            let (mut stream, _) = server.accept().expect("a request");
            let _ = stream.read(&mut [0; 4096]);
            let answer = b"HTTP/1.1 200 OK\r\nContent-Length: 4\r\n\r\nfile";
            stream.write_all(answer).expect("answered");
        });
        let stage = Stage::with("network", RISE_CORE_NETWORK);
        let args = json!({ "url": url, "maxBytes": 10 });
        assert_eq!(stage.start(1, "download", &args), RiseStatus::Ok);
        for _ in 0..1000 {
            if !lock(&stage.heard.endings).is_empty() {
                break;
            }
            std::thread::sleep(std::time::Duration::from_millis(10));
        }
        assert_eq!(
            *lock(&stage.heard.endings),
            [(RiseClientEvent::Finished, 1, "file".to_owned())]
        );
        serving.join().expect("served");
        assert!(lock(&stage.heard.requests).is_empty());
    }

    #[test]
    #[cfg(windows)]
    fn the_core_can_keep_the_sign_ins_itself() {
        let stage = Stage::with("secrets", RISE_CORE_SECRETS);
        let mut session = session();
        session["session"]["accessToken"] = "a-long-token".into();
        stage.call("signIn", &session);
        let files = std::fs::read_dir(&stage.folder).expect("the folder");
        let kept: Vec<u8> = files
            .filter_map(|file| std::fs::read(file.ok()?.path()).ok())
            .flatten()
            .collect();
        assert!(!kept.is_empty());
        assert!(!kept.windows(12).any(|part| part == b"a-long-token"));
        let apple = json!({ "provider": "appleMusic" });
        assert_eq!(stage.call("session", &apple)["accessToken"], "a-long-token");
    }

    #[test]
    fn a_question_ends_with_one_event() {
        let stage = Stage::new("ends");
        assert_eq!(stage.call("signedInProviders", &json!({})), json!([]));
        stage.call("signIn", &session());
        assert_eq!(
            stage.call("signedInProviders", &json!({})),
            json!(["appleMusic"])
        );

        assert_eq!(
            stage.start(1, "libraryPlaylists", &json!({})),
            RiseStatus::Ok
        );
        assert_eq!(
            stage.start(1, "libraryPlaylists", &json!({})),
            RiseStatus::InvalidArgument
        );
        let args = json!({ "libraryId": "i.1" });
        assert_eq!(stage.start(2, "catalogSongId", &args), RiseStatus::Ok);
        assert!(lock(&stage.heard.endings).is_empty());
        stage.answer(401);
        let endings = lock(&stage.heard.endings);
        assert_eq!(
            endings[0],
            (RiseClientEvent::Finished, 1, "null".to_owned())
        );
        assert_eq!(endings[1].0, RiseClientEvent::SignedOut);
        assert_eq!(endings.len(), 2);
    }

    #[test]
    fn the_streaming_library_joins_the_catalog() {
        let stage = Stage::new("fused");
        stage.call("signIn", &session());
        let covers = stage.folder.join("covers");
        let settings = json!({ "isOn": true, "coverFolder": covers });
        stage.call("fuseLibrary", &settings);
        assert_eq!(stage.call("libraryStatus", &json!({}))["isReading"], true);
        let before = stage.heard.library_changes.load(Ordering::SeqCst);
        let page = json!({ "data": [{ "id": "i.1", "type": "library-songs", "attributes": {
            "name": "Fused", "artistName": "Sky", "albumName": "Cloud",
            "artwork": { "url": "https://a.example/1.jpg" } } }], "meta": { "total": 1 } });
        stage.answer_with(200, page.to_string().as_bytes());
        assert!(stage.heard.library_changes.load(Ordering::SeqCst) > before);
        assert_eq!(
            stage.call("fusedProviders", &json!({})),
            json!(["appleMusic"])
        );
        let path = json!({ "path": "applemusic://song/i.1" });
        assert_eq!(stage.call("trackDetails", &path)["artist"], "Sky");

        let text = |value: &str| CString::new(value).expect("text");
        let database = text(&stage.folder.join("library.db").to_string_lossy());
        let (hidden, albums) = (
            text("[]"),
            text(r#"{"kind":"albums","scope":{"source":"streaming"}}"#),
        );
        let mut library = std::ptr::null_mut();
        let mut catalog = std::ptr::null_mut();
        let mut out = RiseBuffer::empty();
        // SAFETY: valid arguments, and each handle and buffer is released once.
        let entries: Value = unsafe {
            use crate::{hub, library as index};
            assert_eq!(
                index::rise_library_open(database.as_ptr(), &mut library),
                RiseStatus::Ok
            );
            assert_eq!(
                hub::rise_hub_catalog_open(library, hidden.as_ptr(), stage.client, &mut catalog),
                RiseStatus::Ok
            );
            assert_eq!(
                hub::rise_hub_catalog_entries(catalog, albums.as_ptr(), &mut out),
                RiseStatus::Ok
            );
            let entries = serde_json::from_slice(std::slice::from_raw_parts(out.data, out.len));
            crate::abi::rise_buffer_free(out);
            hub::rise_hub_catalog_close(catalog);
            index::rise_library_close(library);
            entries.expect("json")
        };
        assert_eq!(entries[0]["title"], "Cloud");
        assert_eq!(entries[0]["artworkUrl"], "https://a.example/1.jpg");
        assert_eq!(entries.as_array().map(Vec::len), Some(1));

        assert!(stage.bytes("readyArtwork", &path).is_empty());
        assert_eq!(stage.start(9, "trackArtwork", &path), RiseStatus::Ok);
        stage.answer_with(200, b"picture");
        let last = lock(&stage.heard.endings).last().cloned();
        let picture = (RiseClientEvent::Finished, 9, "picture".to_owned());
        assert_eq!(last, Some(picture));
        assert_eq!(stage.bytes("readyArtwork", &path), b"picture");
    }

    #[test]
    fn a_cancelled_question_says_nothing_more() {
        let stage = Stage::new("cancel");
        stage.call("signIn", &session());
        stage.start(1, "libraryPlaylists", &json!({}));
        // SAFETY: a live client.
        unsafe {
            assert_eq!(rise_client_cancel(stage.client, 1), RiseStatus::Ok);
            assert_eq!(rise_client_cancel(stage.client, 1), RiseStatus::Ok);
        }
        assert_eq!(stage.heard.abandoned.load(Ordering::SeqCst), 1);
        stage.answer(200);
        assert!(lock(&stage.heard.endings).is_empty());
        // Its name can be used again.
        assert_eq!(
            stage.start(1, "libraryPlaylists", &json!({})),
            RiseStatus::Ok
        );
    }

    #[test]
    fn bad_questions_are_refused() {
        let stage = Stage::new("bad");
        assert_eq!(
            stage.start(1, "nonsense", &json!({})),
            RiseStatus::InvalidArgument
        );
        assert_eq!(
            stage.start(1, "collection", &json!({})),
            RiseStatus::InvalidArgument
        );
        // SAFETY: null is refused, not used.
        unsafe {
            assert_eq!(
                rise_sink_write(std::ptr::null_mut(), std::ptr::null(), 0),
                RiseStatus::InvalidArgument
            );
        }
    }
}
