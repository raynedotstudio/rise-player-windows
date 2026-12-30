//! The installed Chrome, Edge or Chromium, out of sight. Linux's own web view has no DRM module, and
//! these browsers bring one. It is told what to do through a pipe, so nothing else can reach it, and
//! it ends by itself when the app does. Its folder is the app's own, not that of the listener's
//! browser.

use std::collections::{HashMap, VecDeque};
use std::ffi::OsStr;
use std::fmt;
use std::io::{BufRead, BufReader, Write};
use std::path::{Path, PathBuf};
use std::process::{Child, ChildStdin, Command, Stdio};
use std::sync::mpsc::{channel, Receiver, RecvTimeoutError, Sender};
use std::sync::{Mutex, PoisonError};
use std::thread;
use std::time::{Duration, Instant};

use rise_core::streaming::client::Order;
use rise_core::streaming::model::Provider;
use serde_json::{json, Value};

use super::{Done, Happened, Listener};

/// As on Windows: songs start from the app, not from a click in the page, the media keys stay with
/// the app, and the browser runs as few processes as it can. There is a space only between two of
/// them, never in one.
pub const ARGUMENTS: &str = "--autoplay-policy=no-user-gesture-required \
--js-flags=--expose-gc --mse-audio-buffer-size-limit-mb=2 \
--disable-extensions --in-process-gpu --disable-gpu \
--renderer-process-limit=1 --disk-cache-size=67108864 --disable-breakpad --disable-sync \
--disable-features=HardwareMediaKeyHandling,SpareRendererForSitePerProcess,AudioServiceOutOfProcess \
--enable-features=NetworkServiceInProcess2 --no-first-run --no-default-browser-check";

/// Those that always have the DRM module come first.
const BROWSERS: [&str; 6] = [
    "google-chrome-stable",
    "google-chrome",
    "microsoft-edge-stable",
    "microsoft-edge",
    "chromium",
    "chromium-browser",
];
/// The browser reads its orders at 3 and answers at 4.
const CONNECT: &str = "exec \"$0\" \"$@\" 3<&0 4>&1 </dev/null >/dev/null 2>&1";
const PATIENCE: Duration = Duration::from_secs(30);
/// For writing down the cookies.
const PATIENCE_AT_THE_END: Duration = Duration::from_secs(5);
/// What the page calls to say something. The script below hides it.
const TELL: &str = "__riseTell";
/// The services' scripts know Windows' web view, so the page looks like one to them.
const LIKE_A_WEB_VIEW: &str = "(() => {
    const tell = window.__riseTell;
    delete window.__riseTell;
    if (!tell) return;
    if (!window.chrome) window.chrome = {};
    window.chrome.webview = { postMessage: (message) => tell(JSON.stringify(message)) };
})();";
const CLOSED: &str = "The browser closed unexpectedly.";

type Tried<T> = Result<T, String>;

struct Job {
    provider: Provider,
    order: Order,
    done: Done,
}

enum Event {
    Job(Job),
    /// What a browser wrote, and which one.
    Wrote(u64, Value),
    /// This browser is gone.
    Ended(u64),
    /// The app wants nothing more.
    Over,
}

pub struct Views {
    folder: PathBuf,
    listener: Listener,
    /// Leads to the thread of the browser, which starts with the first order.
    worker: Mutex<Option<Sender<Event>>>,
}

impl fmt::Debug for Views {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.debug_struct("Views").finish_non_exhaustive()
    }
}

impl Drop for Views {
    fn drop(&mut self) {
        let worker = self.worker.get_mut();
        if let Some(worker) = worker.unwrap_or_else(PoisonError::into_inner).take() {
            let _ = worker.send(Event::Over);
        }
    }
}

impl Views {
    pub fn new(folder: PathBuf, listener: Listener) -> Self {
        Self {
            folder,
            listener,
            worker: Mutex::default(),
        }
    }

    pub fn order(&self, provider: Provider, order: Order, done: Done) {
        let is_start = matches!(order, Order::Start { .. });
        let job = Job {
            provider,
            order,
            done,
        };
        // `done` may order something else, so it is not called while the worker is held.
        let refused = {
            let mut worker = self.worker.lock().unwrap_or_else(PoisonError::into_inner);
            if worker.is_none() && is_start {
                *worker = start(self.folder.clone(), self.listener.clone());
            }
            match worker.as_ref() {
                Some(worker) => match worker.send(Event::Job(job)) {
                    Err(unsent) => match unsent.0 {
                        Event::Job(job) => Some(job),
                        _ => None,
                    },
                    Ok(()) => None,
                },
                None => Some(job),
            }
        };
        if let Some(job) = refused {
            // Without a thread nothing is open, so there is nothing to close or to run a script in.
            (job.done)(if is_start {
                Err("The browser could not be started.".into())
            } else {
                Ok(())
            });
        }
    }
}

fn start(folder: PathBuf, listener: Listener) -> Option<Sender<Event>> {
    let (events, received) = channel();
    let to_itself = events.clone();
    thread::Builder::new()
        .name("rise-web".into())
        .spawn(move || {
            let mut open = Open {
                browser: None,
                views: HashMap::new(),
                running: HashMap::new(),
                later: VecDeque::new(),
                started: 0,
                events: received,
                to_itself,
                listener,
                folder,
            };
            open.run();
        })
        .ok()?;
    Some(events)
}

/// A page, and what is known of it.
struct View {
    /// The browser's name for the page.
    target: String,
    /// Its name for the connection to it.
    session: String,
    /// Frames of other sites have connections of their own.
    frames: Vec<String>,
    url: String,
    /// Nothing is told of the empty page that it begins with.
    is_sent: bool,
    is_lost: bool,
    /// Which site each of the page's worlds belongs to. The browser says so, not the page.
    origins: HashMap<(String, i64), String>,
}

struct Open {
    browser: Option<Browser>,
    views: HashMap<Provider, View>,
    /// The scripts that have not answered yet.
    running: HashMap<u64, (Provider, Done)>,
    /// What came while an answer was waited for.
    later: VecDeque<Job>,
    started: u64,
    events: Receiver<Event>,
    to_itself: Sender<Event>,
    listener: Listener,
    folder: PathBuf,
}

impl Open {
    fn run(&mut self) {
        loop {
            if let Some(job) = self.later.pop_front() {
                self.carry_out(job);
                continue;
            }
            match self.events.recv() {
                Ok(Event::Job(job)) => self.carry_out(job),
                Ok(Event::Wrote(browser, message)) => self.heard(browser, &message),
                Ok(Event::Ended(browser)) => self.ended(browser),
                Ok(Event::Over) | Err(_) => break,
            }
        }
        self.end_browser();
    }

    fn carry_out(&mut self, job: Job) {
        let Job {
            provider,
            order,
            done,
        } = job;
        match order {
            Order::Start { url, script } => {
                self.close(provider);
                let opened = self.open(provider, &url, &script);
                if opened.is_err() {
                    // A start that failed part-way leaves nothing behind.
                    self.close(provider);
                    self.rest();
                }
                done(opened);
            }
            Order::Go { url } => done(self.go(provider, &url)),
            Order::Run { script, .. } => self.evaluate(provider, &script, done),
            Order::Close => {
                self.close(provider);
                done(Ok(()));
                self.rest();
            }
        }
    }

    fn open(&mut self, provider: Provider, url: &str, script: &str) -> Tried<()> {
        self.start_browser()?;
        let made = self.ask("", "Target.createTarget", json!({ "url": "about:blank" }))?;
        let target = text(&made["targetId"]);
        self.views.insert(
            provider,
            View {
                target: target.clone(),
                session: String::new(),
                frames: Vec::new(),
                url: String::new(),
                is_sent: false,
                is_lost: false,
                origins: HashMap::new(),
            },
        );
        let to = json!({ "targetId": target, "flatten": true });
        let session = text(&self.ask("", "Target.attachToTarget", to)?["sessionId"]);
        if let Some(view) = self.views.get_mut(&provider) {
            view.session.clone_from(&session);
        }
        for (method, parameters) in set_up(script, self.user_agent()) {
            self.ask(&session, method, parameters)?;
        }
        self.go(provider, url)
    }

    fn user_agent(&self) -> &str {
        let browser = self.browser.as_ref();
        browser.map_or("", |browser| &browser.user_agent)
    }

    /// The page tells later whether it could be loaded.
    fn go(&mut self, provider: Provider, url: &str) -> Tried<()> {
        let Some(view) = self.views.get_mut(&provider) else {
            return Ok(());
        };
        view.is_sent = true;
        view.is_lost = false;
        let session = view.session.clone();
        self.tell(&session, "Page.navigate", &json!({ "url": url }))
            .map(|_| ())
    }

    fn evaluate(&mut self, provider: Provider, script: &str, done: Done) {
        let Some(view) = self.views.get(&provider) else {
            return done(Ok(()));
        };
        let session = view.session.clone();
        let what = json!({ "expression": script });
        match self.tell(&session, "Runtime.evaluate", &what) {
            Ok(number) => {
                self.running.insert(number, (provider, done));
            }
            Err(why) => done(Err(why)),
        }
    }

    fn close(&mut self, provider: Provider) {
        let Some(view) = self.views.remove(&provider) else {
            return;
        };
        let _ = self.tell(
            "",
            "Target.closeTarget",
            &json!({ "targetId": view.target }),
        );
        self.forget_running(Some(provider));
    }

    /// Scripts of a page that is gone never answer.
    fn forget_running(&mut self, of: Option<Provider>) {
        let is_gone = |provider: Provider| of.is_none_or(|of| of == provider);
        let numbers: Vec<u64> = self
            .running
            .iter()
            .filter(|(_, (provider, _))| is_gone(*provider))
            .map(|(number, _)| *number)
            .collect();
        for number in numbers {
            if let Some((_, done)) = self.running.remove(&number) {
                done(Err("The page was closed.".into()));
            }
        }
    }

    /// Without a view the browser would only take memory.
    fn rest(&mut self) {
        if self.views.is_empty() {
            self.end_browser();
        }
    }

    fn end_browser(&mut self) {
        if self.browser.is_some() {
            let _ = self.tell("", "Browser.close", &json!({}));
        }
        self.browser = None;
        self.views.clear();
        self.forget_running(None);
    }

    fn start_browser(&mut self) -> Tried<()> {
        if self.browser.is_some() {
            return Ok(());
        }
        let program = installed().ok_or("Chrome, Edge or Chromium has to be installed.")?;
        self.started += 1;
        let browser = Browser::start(&program, &self.folder, self.started, self.to_itself.clone())?;
        self.browser = Some(browser);
        let known = self.ask("", "Browser.getVersion", json!({}));
        let known = known.and_then(|about| {
            // Pages that open others, or that break down, are told of.
            self.ask("", "Target.setDiscoverTargets", json!({ "discover": true }))?;
            Ok(about)
        });
        match known {
            Ok(about) => {
                if let Some(browser) = &mut self.browser {
                    // The services turn away a browser that says it has no window.
                    let agent = text(&about["userAgent"]);
                    browser.user_agent = agent.replace("HeadlessChrome", "Chrome");
                }
                Ok(())
            }
            Err(why) => {
                self.browser = None;
                Err(format!("The browser could not be started: {why}"))
            }
        }
    }

    fn tell(&mut self, session: &str, method: &str, parameters: &Value) -> Tried<u64> {
        let browser = self.browser.as_mut().ok_or(CLOSED)?;
        browser.tell(session, method, parameters)
    }

    /// Asks the browser, and handles all else that it says until the answer is there.
    fn ask(&mut self, session: &str, method: &str, parameters: Value) -> Tried<Value> {
        let number = self.tell(session, method, &parameters)?;
        let end = Instant::now() + PATIENCE;
        loop {
            let left = end.saturating_duration_since(Instant::now());
            match self.events.recv_timeout(left) {
                Ok(Event::Wrote(browser, message)) => {
                    if browser == self.started && message["id"].as_u64() == Some(number) {
                        return answer(message);
                    }
                    self.heard(browser, &message);
                }
                Ok(Event::Job(job)) => self.later.push_back(job),
                Ok(Event::Ended(browser)) => {
                    self.ended(browser);
                    if self.browser.is_none() {
                        return Err(CLOSED.into());
                    }
                }
                Ok(Event::Over) => {
                    // The loop finds it again once this is done.
                    let _ = self.to_itself.send(Event::Over);
                    return Err("The app is closing.".into());
                }
                Err(RecvTimeoutError::Timeout | RecvTimeoutError::Disconnected) => {
                    return Err("The browser does not answer.".into());
                }
            }
        }
    }

    fn ended(&mut self, browser: u64) {
        // One that was let go of has ended as it should.
        if self.browser.is_none() || browser != self.started {
            return;
        }
        self.browser = None;
        self.forget_running(None);
        for (provider, _) in std::mem::take(&mut self.views) {
            let why = CLOSED.into();
            (self.listener)(provider, Happened::Lost { why });
        }
    }

    fn heard(&mut self, browser: u64, message: &Value) {
        if self.browser.is_none() || browser != self.started {
            return;
        }
        if let Some(number) = message["id"].as_u64() {
            if let Some((_, done)) = self.running.remove(&number) {
                done(ran(message));
            }
            return;
        }
        let about = &message["params"];
        let session = message["sessionId"].as_str().unwrap_or_default();
        match message["method"].as_str().unwrap_or_default() {
            "Target.targetCreated" => {
                // Nobody would see a new window.
                let target = &about["targetInfo"];
                let opener = target["openerId"].as_str().unwrap_or_default();
                if self.views.values().any(|view| view.target == opener) {
                    let _ = self.tell(
                        "",
                        "Target.closeTarget",
                        &json!({ "targetId": target["targetId"] }),
                    );
                }
            }
            "Target.targetCrashed" => {
                let target = about["targetId"].as_str().unwrap_or_default();
                let ours = self
                    .views
                    .iter_mut()
                    .find(|(_, view)| view.target == target);
                if let Some((provider, view)) = ours {
                    view.is_lost = true;
                    let provider = *provider;
                    self.forget_running(Some(provider));
                    let line = format!("The page's process failed: {}.", text(&about["status"]));
                    (self.listener)(provider, Happened::Noted { line });
                    let why = CLOSED.into();
                    (self.listener)(provider, Happened::Lost { why });
                }
            }
            "Target.attachedToTarget" if !session.is_empty() => self.attached(session, about),
            "Fetch.requestPaused" => {
                let nothing = json!({ "requestId": about["requestId"], "responseCode": 204 });
                let _ = self.tell(session, "Fetch.fulfillRequest", &nothing);
            }
            method => {
                let ours = self.views.iter_mut().find(|(_, view)| {
                    view.session == session || view.frames.iter().any(|frame| frame == session)
                });
                if let Some((provider, view)) = ours {
                    if let Some(happened) = view.heard(session, method, about) {
                        (self.listener)(*provider, happened);
                    }
                }
            }
        }
    }

    /// A frame of another site waits until it is let go. It gets no pictures either.
    fn attached(&mut self, parent: &str, about: &Value) {
        let session = text(&about["sessionId"]);
        let ours = self
            .views
            .values_mut()
            .find(|view| view.session == parent || view.frames.iter().any(|frame| frame == parent));
        if let Some(view) = ours {
            view.frames.push(session.clone());
        }
        if about["targetInfo"]["type"] == "iframe" {
            let _ = self.tell(&session, "Fetch.enable", &pictures());
            let _ = self.tell(&session, "Target.setAutoAttach", &frames_too());
        }
        let _ = self.tell(&session, "Runtime.runIfWaitingForDebugger", &json!({}));
    }
}

impl View {
    fn heard(&mut self, session: &str, method: &str, about: &Value) -> Option<Happened> {
        let is_page = session == self.session;
        match method {
            "Runtime.executionContextCreated" => {
                let world = &about["context"];
                let key = (session.to_owned(), world["id"].as_i64()?);
                self.origins.insert(key, text(&world["origin"]));
            }
            "Runtime.executionContextDestroyed" => {
                let key = (session.to_owned(), about["executionContextId"].as_i64()?);
                self.origins.remove(&key);
            }
            "Runtime.executionContextsCleared" => {
                self.origins.retain(|(of, _), _| of != session);
            }
            "Target.detachedFromTarget" => {
                let gone = text(&about["sessionId"]);
                self.frames.retain(|frame| *frame != gone);
                self.origins.retain(|(of, _), _| *of != gone);
            }
            "Runtime.bindingCalled" if about["name"] == TELL => {
                let key = (session.to_owned(), about["executionContextId"].as_i64()?);
                let source = self.origins.get(&key)?.clone();
                let message = serde_json::from_str(about["payload"].as_str()?).ok()?;
                return Some(Happened::Said { source, message });
            }
            "Page.frameNavigated" if is_page && about["frame"]["parentId"].is_null() => {
                let frame = &about["frame"];
                self.url = text(&frame["url"]);
                let failed = frame["unreachableUrl"].as_str();
                self.is_lost = failed.is_some_and(|url| !url.is_empty());
                if self.is_lost {
                    let why = "Its page could not be loaded.".into();
                    return Some(Happened::Lost { why });
                }
            }
            // Its last part can be changed by the page without loading anything.
            "Page.navigatedWithinDocument" if is_page && about["frameId"] == self.target => {
                self.url = text(&about["url"]);
            }
            "Page.loadEventFired" if is_page && self.is_sent && !self.is_lost => {
                let url = self.url.clone();
                return (!url.is_empty()).then_some(Happened::Loaded { url });
            }
            _ => {}
        }
        None
    }
}

/// What a page is told before it goes anywhere.
fn set_up(script: &str, user_agent: &str) -> Vec<(&'static str, Value)> {
    let scripts = format!("{LIKE_A_WEB_VIEW}\n{script}");
    vec![
        ("Page.enable", json!({})),
        ("Runtime.enable", json!({})),
        ("Runtime.addBinding", json!({ "name": TELL })),
        (
            "Page.addScriptToEvaluateOnNewDocument",
            json!({ "source": scripts, "runImmediately": true }),
        ),
        (
            "Network.setUserAgentOverride",
            json!({ "userAgent": user_agent }),
        ),
        ("Fetch.enable", pictures()),
        ("Target.setAutoAttach", frames_too()),
    ]
}

/// Pictures and fonts would be downloaded and decoded only to be hidden.
fn pictures() -> Value {
    json!({ "patterns": [{ "resourceType": "Image" }, { "resourceType": "Font" }] })
}

fn frames_too() -> Value {
    json!({ "autoAttach": true, "waitForDebuggerOnStart": true, "flatten": true })
}

fn answer(mut message: Value) -> Tried<Value> {
    match message["error"]["message"].as_str() {
        Some(why) => Err(why.to_owned()),
        None => Ok(message["result"].take()),
    }
}

/// What came of a script.
fn ran(message: &Value) -> Tried<()> {
    if let Some(why) = message["error"]["message"].as_str() {
        return Err(why.to_owned());
    }
    let problem = &message["result"]["exceptionDetails"];
    if problem.is_null() {
        return Ok(());
    }
    let why = problem["exception"]["description"].as_str();
    Err(why.or(problem["text"].as_str()).unwrap_or("").to_owned())
}

fn text(value: &Value) -> String {
    value.as_str().unwrap_or_default().to_owned()
}

fn installed() -> Option<PathBuf> {
    first_of(&BROWSERS, &std::env::var_os("PATH")?)
}

fn first_of(names: &[&str], path: &OsStr) -> Option<PathBuf> {
    let in_folders = |name: &&str| {
        let mut places = std::env::split_paths(path).map(|folder| folder.join(name));
        places.find(|program| program.is_file())
    };
    names.iter().find_map(in_folders)
}

struct Browser {
    process: Child,
    /// None once it is to end.
    orders: Option<ChildStdin>,
    last_number: u64,
    user_agent: String,
}

impl Browser {
    fn start(program: &Path, folder: &Path, number: u64, to: Sender<Event>) -> Tried<Self> {
        use std::os::unix::fs::DirBuilderExt;
        // The listener is signed in with what is in there.
        let mut maker = std::fs::DirBuilder::new();
        let made = maker.recursive(true).mode(0o700).create(folder);
        made.map_err(|error| error.to_string())?;
        let mut its_folder = std::ffi::OsString::from("--user-data-dir=");
        its_folder.push(folder);
        let mut process = Command::new("/bin/sh")
            .args(["-c", CONNECT])
            .arg(program)
            .args(["--headless=new", "--remote-debugging-pipe"])
            .arg(its_folder)
            .args(ARGUMENTS.split_whitespace())
            .arg("about:blank")
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::null())
            .spawn()
            .map_err(|error| error.to_string())?;
        let answers = process.stdout.take();
        let browser = Self {
            orders: process.stdin.take(),
            process,
            last_number: 0,
            user_agent: String::new(),
        };
        let answers = answers.ok_or(CLOSED)?;
        thread::Builder::new()
            .name("rise-web-answers".into())
            .spawn(move || {
                read(BufReader::new(answers), |message| {
                    to.send(Event::Wrote(number, message)).is_ok()
                });
                let _ = to.send(Event::Ended(number));
            })
            .map_err(|error| error.to_string())?;
        Ok(browser)
    }

    fn tell(&mut self, session: &str, method: &str, parameters: &Value) -> Tried<u64> {
        self.last_number += 1;
        let mut order = json!({ "id": self.last_number, "method": method, "params": parameters });
        if !session.is_empty() {
            order["sessionId"] = session.into();
        }
        let mut order = order.to_string().into_bytes();
        order.push(0);
        let orders = self.orders.as_mut().ok_or(CLOSED)?;
        orders.write_all(&order).map_err(|_| CLOSED)?;
        Ok(self.last_number)
    }
}

impl Drop for Browser {
    fn drop(&mut self) {
        // It ends without anyone to take orders from. The folder is free for the next one after.
        self.orders = None;
        let end = Instant::now() + PATIENCE_AT_THE_END;
        while Instant::now() < end {
            if !matches!(self.process.try_wait(), Ok(None)) {
                return;
            }
            thread::sleep(Duration::from_millis(20));
        }
        let _ = self.process.kill();
        let _ = self.process.wait();
    }
}

/// Reads messages, each of which ends in a zero, for as long as they are wanted.
fn read(mut from: impl BufRead, mut to: impl FnMut(Value) -> bool) {
    let mut bytes = Vec::new();
    while matches!(from.read_until(0, &mut bytes), Ok(1..)) {
        if bytes.last() == Some(&0) {
            bytes.pop();
        }
        if let Ok(message) = serde_json::from_slice(&bytes) {
            if !to(message) {
                return;
            }
        }
        bytes.clear();
    }
}

#[cfg(test)]
mod tests {
    use std::sync::Arc;

    use super::*;

    const WAIT: Duration = Duration::from_secs(60);

    fn view() -> View {
        View {
            target: "page".into(),
            session: "s".into(),
            frames: vec!["f".into()],
            url: String::new(),
            is_sent: true,
            is_lost: false,
            origins: HashMap::new(),
        }
    }

    #[test]
    fn messages_end_in_a_zero() {
        let mut messages = Vec::new();
        read(&b"{\"id\":1}\0nonsense\0{\"id\":2}\0{\"id"[..], |message| {
            messages.push(message);
            true
        });
        assert_eq!(messages, [json!({ "id": 1 }), json!({ "id": 2 })]);
    }

    #[test]
    fn a_page_is_loaded_or_lost() {
        let mut view = view();
        let frame = json!({ "frame": { "id": "page", "url": "https://a.example/" } });
        assert_eq!(view.heard("s", "Page.frameNavigated", &frame), None);
        let within = json!({ "frameId": "page", "url": "https://a.example/#b" });
        assert_eq!(
            view.heard("s", "Page.navigatedWithinDocument", &within),
            None
        );
        // A frame in it says the same of itself.
        assert_eq!(view.heard("f", "Page.loadEventFired", &json!({})), None);
        let url = "https://a.example/#b".to_owned();
        assert_eq!(
            view.heard("s", "Page.loadEventFired", &json!({})),
            Some(Happened::Loaded { url })
        );
        let frame = json!({ "frame": {
            "id": "page", "url": "chrome-error://chromewebdata/", "unreachableUrl": "https://b.example/"
        } });
        let lost = view.heard("s", "Page.frameNavigated", &frame);
        assert!(matches!(lost, Some(Happened::Lost { .. })));
        assert_eq!(view.heard("s", "Page.loadEventFired", &json!({})), None);
    }

    #[test]
    fn the_browser_says_who_speaks() {
        let mut view = view();
        let call = json!({ "name": TELL, "payload": "{\"a\":1}", "executionContextId": 3 });
        assert_eq!(view.heard("s", "Runtime.bindingCalled", &call), None);
        let world = json!({ "context": { "id": 3, "origin": "https://a.example" } });
        view.heard("s", "Runtime.executionContextCreated", &world);
        let said = Happened::Said {
            source: "https://a.example".into(),
            message: json!({ "a": 1 }),
        };
        assert_eq!(view.heard("s", "Runtime.bindingCalled", &call), Some(said));
        assert_eq!(view.heard("f", "Runtime.bindingCalled", &call), None);
        view.heard("s", "Runtime.executionContextsCleared", &json!({}));
        assert_eq!(view.heard("s", "Runtime.bindingCalled", &call), None);
    }

    #[test]
    fn a_script_that_fails_says_why() {
        assert_eq!(ran(&json!({ "id": 1, "result": { "result": {} } })), Ok(()));
        let thrown = json!({ "result": { "exceptionDetails": {
            "text": "Uncaught", "exception": { "description": "Error: no" }
        } } });
        assert_eq!(ran(&thrown), Err("Error: no".into()));
        let refused = json!({ "error": { "message": "No session" } });
        assert_eq!(ran(&refused), Err("No session".into()));
        assert_eq!(answer(refused), Err("No session".into()));
    }

    #[test]
    fn the_first_browser_there_is_gets_used() {
        let folder = std::env::temp_dir().join(format!("rise-browsers-{}", std::process::id()));
        std::fs::create_dir_all(&folder).expect("make");
        for name in ["chromium", "microsoft-edge"] {
            std::fs::write(folder.join(name), b"").expect("write");
        }
        let found = first_of(&BROWSERS, folder.as_os_str());
        assert_eq!(found, Some(folder.join("microsoft-edge")));
        let _ = std::fs::remove_dir_all(&folder);
        assert_eq!(first_of(&BROWSERS, folder.as_os_str()), None);
    }

    #[test]
    fn a_view_opens_runs_scripts_and_closes() {
        let folder = std::env::temp_dir().join(format!("rise-web-{}", std::process::id()));
        let (happened, events) = channel();
        let happened = Mutex::new(happened);
        let listener: Listener = Arc::new(move |provider, what| {
            let _ = happened.lock().map(|to| to.send((provider, what)));
        });
        let views = Views::new(folder.clone(), listener);
        let provider = Provider::Spotify;
        let order = |order| {
            let (done, result) = channel();
            let done = Box::new(move |result| drop(done.send(result)));
            views.order(provider, order, done);
            result.recv_timeout(WAIT).expect("an answer")
        };
        let run = |script: &str| Order::Run {
            script: script.into(),
            starts_item: true,
        };
        assert_eq!(order(run("1")), Ok(()), "without a view");
        // A page of its own, as an empty one has no site to speak for.
        let server = std::net::TcpListener::bind("127.0.0.1:0").expect("a port");
        let url = format!("http://{}/", server.local_addr().expect("an address"));
        thread::spawn(move || {
            for visitor in server.incoming().flatten() {
                let mut visitor = visitor;
                let mut line = String::new();
                let _ = BufReader::new(&visitor).read_line(&mut line);
                let page = "<img src=/a.png><script>window.seen = window.answer</script>";
                let _ = write!(
                    visitor,
                    "HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{page}",
                    page.len()
                );
            }
        });
        let begin = || Order::Start {
            url: url.clone(),
            script: "window.answer = 42;".into(),
        };
        if let Err(why) = order(begin()) {
            assert!(installed().is_none(), "{why}");
            eprintln!("skipped: {why}");
            return;
        }
        let next = || loop {
            match events.recv_timeout(WAIT).expect("an event") {
                (_, Happened::Noted { .. }) => {}
                (_, happened) => break happened,
            }
        };
        assert_eq!(next(), Happened::Loaded { url: url.clone() });
        let say = "chrome.webview.postMessage({ seen: window.seen, gc: typeof window.gc, \
                   hidden: typeof window.__riseTell, headless: navigator.userAgent.includes('Headless') })";
        assert_eq!(order(run(say)), Ok(()));
        let message =
            json!({ "seen": 42, "gc": "function", "hidden": "undefined", "headless": false });
        let source = url.trim_end_matches('/').to_owned();
        assert_eq!(next(), Happened::Said { source, message });
        assert!(order(run("throw new Error('no')")).is_err());
        // Nothing listens there.
        let nowhere = "http://127.0.0.1:1/".to_owned();
        assert_eq!(order(Order::Go { url: nowhere }), Ok(()));
        assert!(matches!(next(), Happened::Lost { .. }));
        assert_eq!(order(Order::Close), Ok(()));
        // The folder can be used again right after.
        assert_eq!(order(begin()), Ok(()));
        assert_eq!(next(), Happened::Loaded { url: url.clone() });
        drop(views);
        let _ = std::fs::remove_dir_all(folder);
    }
}
