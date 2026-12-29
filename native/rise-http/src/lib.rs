//! Makes the requests of `rise-core`'s streaming client, and keeps its time, so that a shell needs
//! no network code of its own. All of it runs on one thread, which is started for the first
//! request. The answers are given on others, as what waits for one goes on inside that call.

mod channel;
mod download;
mod proxy;
#[cfg(unix)]
mod script;

pub use channel::ChannelHappened;
pub use download::{download, has_byte, Failure};
pub use proxy::ask_script;
#[cfg(unix)]
pub use script::script_runner;

use std::collections::HashMap;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex, MutexGuard, OnceLock, PoisonError};
use std::time::Duration;

use reqwest::header::{HeaderMap, HeaderName, HeaderValue, CONTENT_TYPE, USER_AGENT};
use reqwest::redirect::Policy;
use rise_core::streaming::client::{Request, Response};
use tokio::runtime::{Builder, Runtime};
use tokio::task::AbortHandle;
use url::Url;

const HEADERS_PATIENCE: Duration = Duration::from_secs(15);
/// Apart from the wait for the headers, so that a server that goes quiet part way does not hold a
/// request open for ever.
const BODY_PATIENCE: Duration = Duration::from_secs(30);
const MOST_REDIRECTS: usize = 5;
const NAME: &str = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) RiseMediaPlayer/1.0";

/// Is given the answer to each request, by its id.
type OnAnswer = Arc<dyn Fn(u64, Response) + Send + Sync>;

/// Gives the proxy for an address, for a system whose settings leave that to a script.
pub type ProxyScript = Arc<dyn Fn(&Url) -> Option<Url> + Send + Sync>;

/// Makes requests until it is closed.
pub struct Http {
    on_answer: OnAnswer,
    proxy: Option<ProxyScript>,
    runtime: Mutex<Option<Runtime>>,
    client: Arc<OnceLock<Option<reqwest::Client>>>,
    running: Arc<Mutex<HashMap<u64, AbortHandle>>>,
    channel: Mutex<Option<AbortHandle>>,
    is_offline: AtomicBool,
    is_closed: AtomicBool,
}

impl std::fmt::Debug for Http {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("Http").finish_non_exhaustive()
    }
}

fn lock<T>(mutex: &Mutex<T>) -> MutexGuard<'_, T> {
    mutex.lock().unwrap_or_else(PoisonError::into_inner)
}

impl Http {
    /// `on_answer` is called once for every request and wait that is not abandoned, never before
    /// the call that asked for it returns, and from several threads at a time.
    pub fn new(
        proxy: Option<ProxyScript>,
        on_answer: impl Fn(u64, Response) + Send + Sync + 'static,
    ) -> Self {
        Self {
            on_answer: Arc::new(on_answer),
            proxy,
            runtime: Mutex::default(),
            client: Arc::default(),
            running: Arc::default(),
            channel: Mutex::default(),
            is_offline: AtomicBool::new(false),
            is_closed: AtomicBool::new(false),
        }
    }

    /// While the computer is offline, requests that only add to what is shown are not tried.
    pub fn set_online(&self, is_online: bool) {
        self.is_offline.store(!is_online, Ordering::Relaxed);
    }

    /// Makes a request. One that fails is answered with a status of 0.
    pub fn send(&self, id: u64, request: Request) {
        let is_skipped = request.is_extra && self.is_offline.load(Ordering::Relaxed);
        let (client, proxy) = (Arc::clone(&self.client), self.proxy.clone());
        self.run(id, async move {
            if is_skipped {
                return Response::default();
            }
            let client = client.get_or_init(|| new_client(proxy));
            match client {
                Some(client) => fetch(client, request).await.unwrap_or_default(),
                None => Response::default(),
            }
        });
    }

    /// Opens a `WebSocket` instead of the one there is, and says `ping` this often. `tell` is called
    /// for one thing at a time, from other threads.
    pub fn open_channel(
        &self,
        url: String,
        ping: String,
        every: Duration,
        tell: impl Fn(ChannelHappened) + Send + Sync + 'static,
    ) {
        self.close_channel();
        let mut runtime = lock(&self.runtime);
        if let Some(runtime) = self.running(&mut runtime) {
            let task = runtime.spawn(channel::follow(url, ping, every, Arc::new(tell)));
            *lock(&self.channel) = Some(task.abort_handle());
        }
    }

    pub fn close_channel(&self) {
        if let Some(task) = lock(&self.channel).take() {
            task.abort();
        }
    }

    /// Gives an answer without anything in it after `ms` milliseconds.
    pub fn wait(&self, id: u64, ms: u64) {
        self.run(id, async move {
            tokio::time::sleep(Duration::from_millis(ms)).await;
            Response::default()
        });
    }

    /// Stops a request. False when it is over, or was never made here.
    pub fn abandon(&self, id: u64) -> bool {
        let running = lock(&self.running).remove(&id);
        running.inspect(AbortHandle::abort).is_some()
    }

    /// Stops everything. No answer is given once this returns, unless one that was being given
    /// takes seconds to be read.
    pub fn close(&self) {
        self.is_closed.store(true, Ordering::Relaxed);
        lock(&self.running).clear();
        let runtime = lock(&self.runtime).take();
        if let Some(runtime) = runtime {
            // Closed from inside an answer, it cannot wait for that answer.
            if tokio::runtime::Handle::try_current().is_ok() {
                runtime.shutdown_background();
            } else {
                runtime.shutdown_timeout(Duration::from_secs(5));
            }
        }
    }

    /// `None` when there are no threads to be had, or it is closed.
    fn running<'a>(&self, runtime: &'a mut Option<Runtime>) -> Option<&'a Runtime> {
        if self.is_closed.load(Ordering::Relaxed) {
            return None;
        }
        if runtime.is_none() {
            *runtime = Builder::new_multi_thread()
                .worker_threads(1)
                .max_blocking_threads(64)
                .thread_keep_alive(Duration::from_secs(5))
                .thread_name("rise-http")
                .enable_all()
                .build()
                .ok();
        }
        runtime.as_ref()
    }

    fn run(&self, id: u64, work: impl std::future::Future<Output = Response> + Send + 'static) {
        let mut runtime = lock(&self.runtime);
        if self.is_closed.load(Ordering::Relaxed) {
            return;
        }
        let Some(runtime) = self.running(&mut runtime) else {
            // There are no threads to be had. A shell's own thread is still better than no answer.
            (self.on_answer)(id, Response::default());
            return;
        };
        let (on_answer, running) = (Arc::clone(&self.on_answer), Arc::clone(&self.running));
        // Held until the request is in the list, so that it cannot be over before that.
        let mut list = lock(&self.running);
        let task = runtime.spawn(async move {
            let response = work.await;
            if lock(&running).remove(&id).is_some() {
                tokio::task::spawn_blocking(move || on_answer(id, response));
            }
        });
        list.insert(id, task.abort_handle());
    }
}

impl Drop for Http {
    fn drop(&mut self) {
        self.close();
    }
}

fn new_client(proxy: Option<ProxyScript>) -> Option<reqwest::Client> {
    let mut builder = reqwest::Client::builder()
        .user_agent(NAME)
        .redirect(Policy::custom(|attempt| {
            let left_tls = attempt.url().scheme() != "https"
                && attempt.previous().last().map(Url::scheme) == Some("https");
            if left_tls || attempt.previous().len() > MOST_REDIRECTS {
                attempt.stop()
            } else {
                attempt.follow()
            }
        }))
        .pool_max_idle_per_host(4)
        .pool_idle_timeout(Duration::from_secs(60));
    if let Some(proxy) = proxy {
        builder = builder.proxy(reqwest::Proxy::custom(move |url| proxy(url)));
    }
    builder.build().ok()
}

/// `None` when there was no whole answer.
async fn fetch(client: &reqwest::Client, request: Request) -> Option<Response> {
    let patience = request.timeout_ms.map(Duration::from_millis);
    let answer = fetch_all(client, request);
    match patience {
        Some(patience) => tokio::time::timeout(patience, answer).await.ok()?,
        None => answer.await,
    }
}

async fn fetch_all(client: &reqwest::Client, request: Request) -> Option<Response> {
    let mut asked = match request.content_type {
        Some(content_type) => client
            .post(&request.url)
            .header(CONTENT_TYPE, content_type)
            .body(request.body),
        None => client.get(&request.url),
    };
    let mut headers = HeaderMap::new();
    for (name, value) in &request.headers {
        // A header that cannot be sent is left out.
        if let (Ok(name), Ok(value)) = (
            HeaderName::from_bytes(name.as_bytes()),
            HeaderValue::from_str(value),
        ) {
            if name == USER_AGENT {
                headers.insert(name, value);
            } else {
                headers.append(name, value);
            }
        }
    }
    asked = asked.headers(headers);
    let mut asked = asked.build().ok()?;
    if let Some(method) = request.method {
        *asked.method_mut() = method.parse().ok()?;
    }
    let mut answer = tokio::time::timeout(HEADERS_PATIENCE, client.execute(asked))
        .await
        .ok()?
        .ok()?;

    let media_type = answer
        .headers()
        .get(CONTENT_TYPE)
        .and_then(|value| value.to_str().ok())
        .and_then(|value| value.split(';').next())
        .map_or_else(String::new, |value| value.trim().to_owned());
    let (status, url) = (answer.status().as_u16(), answer.url().to_string());
    let mut body = Vec::new();
    if is_wanted(&media_type, &request.only_types) {
        let limit = request.max_bytes.unwrap_or(usize::MAX);
        let reading = async {
            while body.len() < limit {
                let Some(chunk) = answer.chunk().await.ok()? else {
                    break;
                };
                body.extend_from_slice(&chunk[..chunk.len().min(limit - body.len())]);
            }
            Some(())
        };
        tokio::time::timeout(BODY_PATIENCE, reading).await.ok()??;
    }
    Some(Response {
        status,
        body,
        url,
        media_type,
    })
}

fn is_wanted(media_type: &str, only_types: &[String]) -> bool {
    let media_type = media_type.to_ascii_lowercase();
    only_types.is_empty()
        || only_types
            .iter()
            .any(|wanted| media_type.contains(&wanted.to_ascii_lowercase()))
}
