//! What the shell does for the client: network requests, secrets and the log. A request is handed
//! over with an id, and its answer comes back whenever the shell has it.

use std::collections::HashMap;
use std::future::{poll_fn, Future};
use std::pin::pin;
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::{Arc, Mutex};
use std::task::{Poll, Waker};

use serde::{Deserialize, Serialize};

use super::connect::ChannelOrder;
use super::direct::DirectOrder;
use super::sessions::Session;
use super::soloist::SoloistOrder;
use super::web_player::{Order, PlayerEvent};
use super::Failure;
use crate::streaming::model::Provider;
use crate::tasks::{lock, Slots};

/// The platform's side of the client. Calls come from whatever thread brought an answer.
pub trait Shell: Send + Sync {
    /// Makes a request, and gives the answer to `Client::answer` with this id, once, however it
    /// ends. It may do so before this returns.
    fn send(&self, id: u64, request: &Request);

    /// Gives `Client::answer` this id after `ms` milliseconds.
    fn wait(&self, id: u64, ms: u64);

    /// Nobody needs the answer to this id any more.
    fn abandon(&self, id: u64);

    /// Encrypts a secret so that only this user on this computer can read it back; `None` when that
    /// fails.
    fn protect(&self, plain: &[u8]) -> Option<Vec<u8>>;

    fn unprotect(&self, secret: &[u8]) -> Option<Vec<u8>>;

    /// Somebody signed in to a service, or out of it.
    fn session_changed(&self, provider: Provider);

    /// The songs of the fused library are not the ones they were.
    fn library_changed(&self);

    /// [`Client::library_status`](super::Client::library_status) has something new to say.
    fn library_status_changed(&self);

    /// Does something with the web view a service's player runs in. The shell does it later, on its
    /// own thread for windows, in the order it was told; it must not call the client before this
    /// returns. An order with an `id` other than 0 is answered with `Client::answer`.
    fn player_order(&self, id: u64, provider: Provider, order: &Order);

    /// Does something with Spotify's player without a browser, in the order it was told. It must not
    /// call the client before this returns, but for an order with an `id` other than 0, which is
    /// answered with `Client::answer`.
    fn soloist_order(&self, id: u64, order: &SoloistOrder);

    /// Does something with the channel that Spotify tells of the listener's devices on. It must not
    /// call the client before this returns.
    fn channel_order(&self, order: &ChannelOrder);

    /// Whether the system has a player for Apple Music's songs that needs no browser.
    fn has_direct_player(&self) -> bool {
        false
    }

    /// Does something with that player, in the order it was told. It must not call the client before
    /// this returns.
    fn direct_order(&self, _order: &DirectOrder) {}

    /// How far the listener's clock is ahead of UTC, in seconds; `None` when it is not known.
    fn utc_offset(&self) -> Option<i32> {
        None
    }

    /// Something happened in a service's player.
    fn player_event(&self, provider: Provider, event: &PlayerEvent);

    fn log(&self, line: &str);
}

/// A request for the shell to make.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Request {
    pub url: String,
    pub headers: Vec<(String, String)>,
    /// Set when it is neither a GET nor a POST.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub method: Option<String>,
    /// The type of `body`, for a POST; a GET has none.
    pub content_type: Option<String>,
    #[serde(skip)]
    pub body: Vec<u8>,
    /// An answer longer than this is cut off there.
    pub max_bytes: Option<usize>,
    /// How long to wait, when that is less than the shell's usual.
    pub timeout_ms: Option<u64>,
    /// Whether it only adds to what is shown, so it need not be tried while the computer is
    /// offline.
    pub is_extra: bool,
    /// When set, the answer's body is read only if its media type contains one of these. Anything
    /// else could be a broadcast that never ends.
    pub only_types: Vec<String>,
}

/// What waits for a public page or picture: something the listener has open comes before a long
/// list filling in its pictures.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Priority {
    Page,
    List,
    /// The covers in what is open. There are many, and each is small.
    #[serde(skip)]
    Cover,
}

/// Some public pages are served whole only to a desktop browser.
pub(super) const BROWSER: &str = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36";
const PAGE_PATIENCE_MS: u64 = 8_000;
/// How long to leave a service that is busy alone before it is asked again, each time.
const BUSY_PAUSES_MS: [u64; 3] = [400, 1_200, 3_000];

impl Request {
    pub fn get(url: impl Into<String>) -> Self {
        Self {
            url: url.into(),
            ..Self::default()
        }
    }

    pub fn post(url: impl Into<String>, content_type: &str, body: Vec<u8>) -> Self {
        Self {
            url: url.into(),
            content_type: Some(content_type.to_owned()),
            body,
            ..Self::default()
        }
    }

    pub fn header(mut self, name: &str, value: impl Into<String>) -> Self {
        self.headers.push((name.to_owned(), value.into()));
        self
    }

    pub fn at_most(mut self, bytes: usize) -> Self {
        self.max_bytes = Some(bytes);
        self
    }

    /// The address without its query, which can hold what the listener searched for.
    pub fn place(&self) -> &str {
        self.url.split(['?', '#']).next().unwrap_or(&self.url)
    }
}

/// How a request ended. A status of 0 is one that got no answer.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct Response {
    pub status: u16,
    pub body: Vec<u8>,
    /// Where the answer came from in the end; empty when that is the address that was asked.
    pub url: String,
    /// The answer's media type, without its parameters; empty when it did not say.
    pub media_type: String,
}

impl Response {
    pub fn is_ok(&self) -> bool {
        (200..300).contains(&self.status)
    }
}

type Slot = Mutex<(Option<Response>, Option<Waker>)>;

/// Requests that wait for the shell.
pub(super) struct Net {
    pub shell: Box<dyn Shell>,
    // Lists have places of their own, so a library full of artists waiting for pictures never holds
    // up the page that is open.
    pages: Slots,
    lists: Slots,
    covers: Slots,
    waiting: Mutex<HashMap<u64, Arc<Slot>>>,
    last: AtomicU64,
}

impl std::fmt::Debug for Net {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("Net").finish_non_exhaustive()
    }
}

/// Tells the shell when the task that asked is dropped before its answer came.
struct Asked<'a> {
    net: &'a Net,
    id: u64,
    slot: Arc<Slot>,
}

impl Drop for Asked<'_> {
    fn drop(&mut self) {
        if lock(&self.net.waiting).remove(&self.id).is_some() {
            self.net.shell.abandon(self.id);
        }
    }
}

impl Net {
    pub fn new(shell: Box<dyn Shell>) -> Self {
        Self {
            shell,
            pages: Slots::new(8),
            lists: Slots::new(4),
            covers: Slots::new(12),
            waiting: Mutex::default(),
            last: AtomicU64::new(0),
        }
    }

    pub fn answer(&self, id: u64, mut response: Response) {
        // Text can start with a byte order mark, which JSON must not.
        if response.body.starts_with(b"\xEF\xBB\xBF") {
            response.body.drain(..3);
        }
        let Some(slot) = lock(&self.waiting).remove(&id) else {
            return;
        };
        let waker = {
            let mut slot = lock(&slot);
            slot.0 = Some(response);
            slot.1.take()
        };
        if let Some(waker) = waker {
            waker.wake();
        }
    }

    pub async fn ask(&self, start: impl FnOnce(&dyn Shell, u64)) -> Response {
        let id = self.last.fetch_add(1, Ordering::Relaxed) + 1;
        let asked = Asked {
            net: self,
            id,
            slot: Arc::default(),
        };
        lock(&self.waiting).insert(id, Arc::clone(&asked.slot));
        start(self.shell.as_ref(), id);
        poll_fn(|context| {
            let mut slot = lock(&asked.slot);
            if let Some(response) = slot.0.take() {
                return Poll::Ready(response);
            }
            slot.1 = Some(context.waker().clone());
            Poll::Pending
        })
        .await
    }

    pub async fn send(&self, request: &Request) -> Response {
        self.ask(|shell, id| shell.send(id, request)).await
    }

    pub async fn pause(&self, ms: u64) {
        self.ask(|shell, id| shell.wait(id, ms)).await;
    }

    /// Waits for `work`, but no longer than `ms`; `None` when it takes longer.
    pub async fn within<T>(&self, ms: u64, work: impl Future<Output = T>) -> Option<T> {
        let (mut work, mut pause) = (pin!(work), pin!(self.pause(ms)));
        poll_fn(|context| {
            if let Poll::Ready(answer) = work.as_mut().poll(context) {
                return Poll::Ready(Some(answer));
            }
            pause.as_mut().poll(context).map(|()| None)
        })
        .await
    }

    pub fn log(&self, line: impl AsRef<str>) {
        self.shell.log(line.as_ref());
    }

    /// The answer to a request made with a signed-in session; `None` when there is none.
    pub async fn authorized(
        &self,
        session: &Session,
        request: Request,
    ) -> Result<Option<Vec<u8>>, Failure> {
        let request = request.header("Authorization", format!("Bearer {}", session.access_token));
        let mut response = self.send(&request).await;
        // Asked too much at once, a service says so rather than that there is nothing. That passes.
        let can_repeat = request.method.is_none() && request.content_type.is_none();
        for pause in BUSY_PAUSES_MS {
            if !can_repeat || !matches!(response.status, 429 | 503) {
                break;
            }
            self.pause(pause).await;
            response = self.send(&request).await;
        }
        match response.status {
            _ if response.is_ok() => Ok(Some(response.body)),
            401 | 403 => Err(Failure::SignedOut(format!(
                "{} returned {}.",
                request.place(),
                response.status
            ))),
            0 => Ok(None),
            status => {
                self.log(format!("{} returned HTTP {status}.", request.place()));
                Ok(None)
            }
        }
    }

    /// The answer to a request anyone can make; `None` when there is none.
    pub async fn public(&self, request: Request) -> Option<Vec<u8>> {
        let response = self.send(&request).await;
        response.is_ok().then_some(response.body)
    }

    /// The bytes at a public address, asked for as a browser would; `None` when there are none.
    pub async fn page(&self, url: impl Into<String>, priority: Priority) -> Option<Vec<u8>> {
        let places = match priority {
            Priority::Page => &self.pages,
            Priority::List => &self.lists,
            Priority::Cover => &self.covers,
        };
        let _place = places.take().await;
        let mut request = Request::get(url).header("User-Agent", BROWSER);
        request.timeout_ms = Some(PAGE_PATIENCE_MS);
        request.is_extra = true;
        self.public(request).await
    }

    /// As [`Net::public`], for JSON. The limit is far more than any that is read here runs to.
    pub async fn public_json(&self, url: impl Into<String>) -> Option<Vec<u8>> {
        self.public(Request::get(url).at_most(2 * 1024 * 1024))
            .await
    }
}
