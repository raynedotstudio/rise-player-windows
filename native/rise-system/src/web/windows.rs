//! `WebView2`. Its objects belong to one thread, which the views get to themselves, so that the
//! app's window never waits for them.

use std::cell::Cell;
use std::collections::HashMap;
use std::ffi::OsStr;
use std::fmt;
use std::os::windows::ffi::OsStrExt;
use std::path::{Path, PathBuf};
use std::rc::Rc;
use std::sync::mpsc::{channel, Receiver, Sender};
use std::sync::{Mutex, PoisonError};
use std::thread;
use std::time::{Duration, Instant};

use rise_core::streaming::client::Order;
use rise_core::streaming::model::Provider;
use webview2_com::Microsoft::Web::WebView2::Win32::{
    CreateCoreWebView2EnvironmentWithOptions, ICoreWebView2, ICoreWebView2Controller,
    ICoreWebView2Environment, ICoreWebView2Environment8, ICoreWebView2EnvironmentOptions,
    ICoreWebView2NavigationCompletedEventArgs, ICoreWebView2NavigationCompletedEventArgs2,
    ICoreWebView2ProcessFailedEventArgs, ICoreWebView2WebMessageReceivedEventArgs,
    ICoreWebView2_19, COREWEBVIEW2_MEMORY_USAGE_TARGET_LEVEL_LOW,
    COREWEBVIEW2_MEMORY_USAGE_TARGET_LEVEL_NORMAL,
    COREWEBVIEW2_PROCESS_FAILED_KIND_BROWSER_PROCESS_EXITED,
    COREWEBVIEW2_PROCESS_FAILED_KIND_RENDER_PROCESS_EXITED, COREWEBVIEW2_WEB_ERROR_STATUS,
    COREWEBVIEW2_WEB_ERROR_STATUS_OPERATION_CANCELED, COREWEBVIEW2_WEB_RESOURCE_CONTEXT_FONT,
    COREWEBVIEW2_WEB_RESOURCE_CONTEXT_IMAGE,
};
use webview2_com::{
    take_pwstr, AddScriptToExecuteOnDocumentCreatedCompletedHandler,
    CoreWebView2EnvironmentOptions, CreateCoreWebView2ControllerCompletedHandler,
    CreateCoreWebView2EnvironmentCompletedHandler, ExecuteScriptCompletedHandler,
    NavigationCompletedEventHandler, NewWindowRequestedEventHandler, ProcessFailedEventHandler,
    ProcessInfosChangedEventHandler, WebMessageReceivedEventHandler,
    WebResourceRequestedEventHandler,
};
use windows::core::{w, Interface, PCWSTR, PWSTR};
use windows::Win32::Foundation::{BOOL, LPARAM, WPARAM};
use windows::Win32::System::Com::{CoInitializeEx, COINIT_APARTMENTTHREADED};
use windows::Win32::System::Threading::GetCurrentThreadId;
use windows::Win32::UI::WindowsAndMessaging::{
    DispatchMessageW, GetMessageW, KillTimer, PeekMessageW, PostThreadMessageW, SetTimer,
    HWND_MESSAGE, MSG, PM_NOREMOVE, WM_APP,
};

use super::{Done, Happened, Listener};

/// Songs start from the app, not from a click in the page, and the media keys stay with the app.
/// The services' scripts run for as long as songs play, so a small footprint matters more than how
/// fast they are: they are not compiled, and the browser runs as few processes as it can. Nobody
/// sees a page but to sign in, so there is no graphics process either.
pub const ARGUMENTS: &str = "--autoplay-policy=no-user-gesture-required \
\"--js-flags=--optimize-for-size --lite-mode\" --disable-extensions --in-process-gpu --disable-gpu \
--renderer-process-limit=1 --disable-breakpad --disable-sync \
--disable-features=HardwareMediaKeyHandling,SpareRendererForSitePerProcess,AudioServiceOutOfProcess \
--enable-features=NetworkServiceInProcess2";

/// Starting a page or a song leaves a lot behind that is not needed again. It is tidied up once
/// things have settled.
const SETTLED_AFTER: Duration = Duration::from_secs(5);

static PROCESSES: Mutex<Vec<u32>> = Mutex::new(Vec::new());

pub fn processes() -> Vec<u32> {
    PROCESSES
        .lock()
        .unwrap_or_else(PoisonError::into_inner)
        .clone()
}

type Tried<T> = Result<T, String>;

struct Job {
    provider: Provider,
    order: Order,
    done: Done,
}

/// The thread of the views, started with the first order.
struct Worker {
    jobs: Sender<Job>,
    thread: u32,
}

impl Drop for Worker {
    fn drop(&mut self) {
        // The thread ends once it finds that there will be no more jobs.
        let (nothing, _) = channel();
        self.jobs = nothing;
        wake(self.thread);
    }
}

pub struct Views {
    folder: PathBuf,
    listener: Listener,
    worker: Mutex<Option<Worker>>,
}

impl fmt::Debug for Views {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.debug_struct("Views").finish_non_exhaustive()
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
                Some(worker) => {
                    let sent = worker.jobs.send(job);
                    wake(worker.thread);
                    sent.err().map(|unsent| unsent.0)
                }
                None => Some(job),
            }
        };
        if let Some(job) = refused {
            // Without a thread nothing is open, so there is nothing to close or to run a script in.
            (job.done)(if is_start {
                Err("The web views could not be started.".into())
            } else {
                Ok(())
            });
        }
    }
}

fn wake(thread: u32) {
    // SAFETY: a message without pointers. One that arrives too late is refused.
    let _ = unsafe { PostThreadMessageW(thread, WM_APP, WPARAM(0), LPARAM(0)) };
}

fn start(folder: PathBuf, listener: Listener) -> Option<Worker> {
    let (jobs, received) = channel();
    let (started, thread) = channel();
    thread::Builder::new()
        .name("rise-web".into())
        .spawn(move || {
            let mut message = MSG::default();
            // SAFETY: called on this thread, which gets its message queue here, before anyone
            // posts to it.
            let thread = unsafe {
                let _ = CoInitializeEx(None, COINIT_APARTMENTTHREADED);
                let _ = PeekMessageW(&mut message, None, WM_APP, WM_APP, PM_NOREMOVE);
                GetCurrentThreadId()
            };
            if started.send(thread).is_ok() {
                run(&received, &folder, &listener);
            }
        })
        .ok()?;
    Some(Worker {
        jobs,
        thread: thread.recv().ok()?,
    })
}

/// Carries out the jobs in turn, and runs the callbacks of the views in between.
fn run(jobs: &Receiver<Job>, folder: &Path, listener: &Listener) {
    use std::sync::mpsc::TryRecvError;

    let mut open = Open {
        environment: None,
        views: HashMap::new(),
        listener: listener.clone(),
        folder: folder.to_owned(),
    };
    let mut timer = 0;
    loop {
        // Waiting for a view to open handles messages too, so a wake can be gone. That is why the
        // jobs are looked at each time.
        loop {
            match jobs.try_recv() {
                Ok(job) => open.carry_out(job),
                Err(TryRecvError::Empty) => break,
                Err(TryRecvError::Disconnected) => return,
            }
        }
        let settling = open.tidy(Instant::now());
        // SAFETY: a timer of this thread, without a callback.
        unsafe {
            if settling && timer == 0 {
                timer = SetTimer(None, 0, 1_000, None);
            } else if !settling && timer != 0 {
                let _ = KillTimer(None, timer);
                timer = 0;
            }
        }
        let mut message = MSG::default();
        // SAFETY: `message` is writable, and what is dispatched came from the system.
        unsafe {
            if GetMessageW(&mut message, None, 0, 0).0 <= 0 {
                return;
            }
            DispatchMessageW(&message);
        }
    }
}

struct Open {
    /// Kept between views, as making it again takes a while.
    environment: Option<ICoreWebView2Environment>,
    views: HashMap<Provider, View>,
    listener: Listener,
    folder: PathBuf,
}

impl Open {
    fn carry_out(&mut self, job: Job) {
        let Job {
            provider,
            order,
            done,
        } = job;
        match order {
            Order::Start { url, script } => {
                // A start that failed part-way leaves nothing behind.
                self.views.remove(&provider);
                let opened = self.open(provider, &url, &script);
                let opened = opened.map(|view| {
                    self.views.insert(provider, view);
                });
                done(opened);
            }
            Order::Go { url } => done(self.with(provider, |view| view.go(&url))),
            Order::Run {
                script,
                starts_item,
            } => match self.views.get(&provider) {
                Some(view) => {
                    if starts_item {
                        view.settles_at.set(Some(Instant::now() + SETTLED_AFTER));
                    }
                    view.run(&script, done);
                }
                None => done(Ok(())),
            },
            Order::Close => {
                self.views.remove(&provider);
                done(Ok(()));
            }
        }
    }

    fn with(&self, provider: Provider, act: impl FnOnce(&View) -> Tried<()>) -> Tried<()> {
        self.views.get(&provider).map_or(Ok(()), act)
    }

    fn open(&mut self, provider: Provider, url: &str, script: &str) -> Tried<View> {
        let environment = self.environment()?;
        let made = View::open(&environment, provider, &self.listener);
        let view = made.or_else(|_| {
            // The browser may have ended since its last view was closed. A new one is started.
            self.environment = None;
            View::open(&self.environment()?, provider, &self.listener)
        })?;
        view.add_script(script)?;
        view.go(url)?;
        Ok(view)
    }

    fn environment(&mut self) -> Tried<ICoreWebView2Environment> {
        if let Some(environment) = &self.environment {
            return Ok(environment.clone());
        }
        std::fs::create_dir_all(&self.folder).map_err(|error| error.to_string())?;
        let folder = wide(&self.folder);
        let options = CoreWebView2EnvironmentOptions::default();
        // SAFETY: nobody else has the options yet.
        unsafe { options.set_additional_browser_arguments(ARGUMENTS.into()) };
        let options: ICoreWebView2EnvironmentOptions = options.into();
        let (made, environment) = channel();
        CreateCoreWebView2EnvironmentCompletedHandler::wait_for_async_operation(
            Box::new(move |handler| {
                // SAFETY: the strings end in a zero and outlive the call.
                unsafe {
                    CreateCoreWebView2EnvironmentWithOptions(
                        PCWSTR::null(),
                        PCWSTR(folder.as_ptr()),
                        &options,
                        &handler,
                    )
                }
                .map_err(Into::into)
            }),
            Box::new(move |result, environment| {
                result?;
                let _ = made.send(environment);
                Ok(())
            }),
        )
        .map_err(|error| in_words(&error))?;
        let environment = environment.try_recv().ok().flatten();
        let environment = environment.ok_or("The browser could not be started.")?;
        follow_processes(&environment);
        self.environment = Some(environment.clone());
        Ok(environment)
    }

    /// Has the views that have settled give memory back. True while there are others.
    fn tidy(&self, now: Instant) -> bool {
        let mut is_settling = false;
        for view in self.views.values() {
            match view.settles_at.get() {
                Some(at) if at <= now => {
                    view.settles_at.set(None);
                    view.give_memory_back();
                }
                Some(_) => is_settling = true,
                None => {}
            }
        }
        is_settling
    }
}

struct View {
    controller: ICoreWebView2Controller,
    page: ICoreWebView2,
    /// When the memory that starting something took can be given back.
    settles_at: Rc<Cell<Option<Instant>>>,
}

impl Drop for View {
    fn drop(&mut self) {
        // SAFETY: on the thread of the view. Closing it also ends its callbacks.
        let _ = unsafe { self.controller.Close() };
    }
}

impl View {
    fn open(
        environment: &ICoreWebView2Environment,
        provider: Provider,
        listener: &Listener,
    ) -> Tried<Self> {
        let (made, controller) = channel();
        let maker = environment.clone();
        CreateCoreWebView2ControllerCompletedHandler::wait_for_async_operation(
            Box::new(move |handler| {
                // SAFETY: a window for messages only is allowed as the parent of a view that is
                // never seen.
                unsafe { maker.CreateCoreWebView2Controller(HWND_MESSAGE, &handler) }
                    .map_err(Into::into)
            }),
            Box::new(move |result, controller| {
                result?;
                let _ = made.send(controller);
                Ok(())
            }),
        )
        .map_err(|error| in_words(&error))?;
        let controller = controller.try_recv().ok().flatten();
        let controller = controller.ok_or("The web view could not be opened.")?;
        // SAFETY: on the thread of the view, as is all below.
        let page = unsafe { controller.CoreWebView2() }.map_err(|error| error.message())?;
        let view = Self {
            controller,
            page,
            settles_at: Rc::new(Cell::new(None)),
        };
        view.set_up(environment, provider, listener)
            .map_err(|error| error.message())?;
        Ok(view)
    }

    fn set_up(
        &self,
        environment: &ICoreWebView2Environment,
        provider: Provider,
        listener: &Listener,
    ) -> windows::core::Result<()> {
        let page = &self.page;
        let mut token = Default::default();
        let (loaded, settles_at) = (listener.clone(), self.settles_at.clone());
        let (failed, said) = (listener.clone(), listener.clone());
        let environment = environment.clone();
        // SAFETY: on the thread of the view, with handlers it keeps until it is closed.
        unsafe {
            let settings = page.Settings()?;
            settings.SetAreDevToolsEnabled(false)?;
            settings.SetAreDefaultContextMenusEnabled(false)?;
            settings.SetIsStatusBarEnabled(false)?;

            page.add_NavigationCompleted(
                &NavigationCompletedEventHandler::create(Box::new(move |page, args| {
                    settles_at.set(Some(Instant::now() + SETTLED_AFTER));
                    if let (Some(page), Some(args)) = (page, args) {
                        if let Some(happened) = navigated(&page, &args)? {
                            loaded(provider, happened);
                        }
                    }
                    Ok(())
                })),
                &mut token,
            )?;
            page.add_ProcessFailed(
                &ProcessFailedEventHandler::create(Box::new(move |_, args| {
                    if let Some(args) = args {
                        process_failed(provider, &args, &failed)?;
                    }
                    Ok(())
                })),
                &mut token,
            )?;
            page.add_WebMessageReceived(
                &WebMessageReceivedEventHandler::create(Box::new(move |_, args| {
                    if let Some(happened) = args.and_then(|args| message(&args)) {
                        said(provider, happened);
                    }
                    Ok(())
                })),
                &mut token,
            )?;
            page.add_NewWindowRequested(
                &NewWindowRequestedEventHandler::create(Box::new(|_, args| {
                    args.map_or(Ok(()), |args| args.SetHandled(true))
                })),
                &mut token,
            )?;

            // Pictures and fonts would be downloaded and decoded only to be hidden.
            for kind in [
                COREWEBVIEW2_WEB_RESOURCE_CONTEXT_IMAGE,
                COREWEBVIEW2_WEB_RESOURCE_CONTEXT_FONT,
            ] {
                page.AddWebResourceRequestedFilter(w!("*"), kind)?;
            }
            page.add_WebResourceRequested(
                &WebResourceRequestedEventHandler::create(Box::new(move |_, args| {
                    let nothing = environment.CreateWebResourceResponse(
                        None,
                        204,
                        w!("No Content"),
                        w!(""),
                    )?;
                    args.map_or(Ok(()), |args| args.SetResponse(&nothing))
                })),
                &mut token,
            )
        }
    }

    /// Has a script run in every page before the page's own.
    fn add_script(&self, script: &str) -> Tried<()> {
        let (page, script) = (self.page.clone(), wide(script));
        AddScriptToExecuteOnDocumentCreatedCompletedHandler::wait_for_async_operation(
            Box::new(move |handler| {
                // SAFETY: on the thread of the view; the string outlives the call.
                unsafe {
                    page.AddScriptToExecuteOnDocumentCreated(PCWSTR(script.as_ptr()), &handler)
                }
                .map_err(Into::into)
            }),
            Box::new(|result, _| result),
        )
        .map_err(|error| in_words(&error))
    }

    fn go(&self, url: &str) -> Tried<()> {
        let url = wide(url);
        // SAFETY: on the thread of the view; the string outlives the call.
        unsafe { self.page.Navigate(PCWSTR(url.as_ptr())) }.map_err(|error| error.message())
    }

    fn run(&self, script: &str, done: Done) {
        let script = wide(script);
        // Shared, as `done` is needed here too when the script cannot be run at all.
        let done = Rc::new(Cell::new(Some(done)));
        let once = Rc::clone(&done);
        let tell = move |result: windows::core::Result<()>| {
            if let Some(done) = once.take() {
                done(result.map_err(|error| error.message()));
            }
            Ok(())
        };
        let handler =
            ExecuteScriptCompletedHandler::create(Box::new(move |result, _| tell(result)));
        // SAFETY: on the thread of the view; the string outlives the call.
        let asked = unsafe { self.page.ExecuteScript(PCWSTR(script.as_ptr()), &handler) };
        if let Err(error) = asked {
            if let Some(done) = done.take() {
                done(Err(error.message()));
            }
        }
    }

    /// The browser gives memory back when its target is lowered.
    fn give_memory_back(&self) {
        let Ok(page) = self.page.cast::<ICoreWebView2_19>() else {
            return;
        };
        // SAFETY: on the thread of the view. A view that was closed meanwhile refuses.
        unsafe {
            let _ = page.SetMemoryUsageTargetLevel(COREWEBVIEW2_MEMORY_USAGE_TARGET_LEVEL_NORMAL);
            let _ = page.SetMemoryUsageTargetLevel(COREWEBVIEW2_MEMORY_USAGE_TARGET_LEVEL_LOW);
        }
    }
}

fn navigated(
    page: &ICoreWebView2,
    args: &ICoreWebView2NavigationCompletedEventArgs,
) -> windows::core::Result<Option<Happened>> {
    let mut is_success = BOOL::default();
    let mut error = COREWEBVIEW2_WEB_ERROR_STATUS::default();
    let mut status = 0;
    // SAFETY: on the thread of the view, with places to write to.
    unsafe {
        args.IsSuccess(&mut is_success)?;
        args.WebErrorStatus(&mut error)?;
        if let Ok(args) = args.cast::<ICoreWebView2NavigationCompletedEventArgs2>() {
            args.HttpStatusCode(&mut status)?;
        }
    }
    // An error status still comes with a page of the service; without any status there is none.
    if is_success.as_bool() || status != 0 {
        // SAFETY: as above.
        let url = text(|url| unsafe { page.Source(url) });
        return Ok(Some(Happened::Loaded { url }));
    }
    // One that is cancelled has made way for another.
    let is_cancelled = error == COREWEBVIEW2_WEB_ERROR_STATUS_OPERATION_CANCELED;
    Ok((!is_cancelled).then(|| Happened::Lost {
        why: format!("Its page could not be loaded (error {}).", error.0),
    }))
}

/// The browser starts its smaller helpers again by itself. Without the page's own process there is
/// nothing left.
fn process_failed(
    provider: Provider,
    args: &ICoreWebView2ProcessFailedEventArgs,
    listener: &Listener,
) -> windows::core::Result<()> {
    let mut kind = COREWEBVIEW2_PROCESS_FAILED_KIND_BROWSER_PROCESS_EXITED;
    // SAFETY: on the thread of the view, with a place to write to.
    unsafe { args.ProcessFailedKind(&mut kind) }?;
    listener(
        provider,
        Happened::Noted {
            line: format!("A browser process failed, of kind {}.", kind.0),
        },
    );
    if kind == COREWEBVIEW2_PROCESS_FAILED_KIND_BROWSER_PROCESS_EXITED
        || kind == COREWEBVIEW2_PROCESS_FAILED_KIND_RENDER_PROCESS_EXITED
    {
        let why = "The browser closed unexpectedly.".into();
        listener(provider, Happened::Lost { why });
    }
    Ok(())
}

fn message(args: &ICoreWebView2WebMessageReceivedEventArgs) -> Option<Happened> {
    // SAFETY: on the thread of the view.
    let (source, json) = unsafe {
        (
            text(|source| args.Source(source)),
            text(|json| args.WebMessageAsJson(json)),
        )
    };
    let message = serde_json::from_str(&json).ok()?;
    Some(Happened::Said { source, message })
}

/// Keeps the list of the browser's processes, which only this thread may ask for.
fn follow_processes(environment: &ICoreWebView2Environment) {
    let Ok(environment) = environment.cast::<ICoreWebView2Environment8>() else {
        return;
    };
    list_processes(&environment);
    let mut token = Default::default();
    let handler = ProcessInfosChangedEventHandler::create(Box::new(|environment, _| {
        if let Some(environment) = environment.and_then(|e| e.cast().ok()) {
            list_processes(&environment);
        }
        Ok(())
    }));
    // SAFETY: on the thread of the environment, which keeps the handler.
    let _ = unsafe { environment.add_ProcessInfosChanged(&handler, &mut token) };
}

fn list_processes(environment: &ICoreWebView2Environment8) {
    let list = || -> windows::core::Result<Vec<u32>> {
        // SAFETY: on the thread of the environment, with places to write to.
        unsafe {
            let infos = environment.GetProcessInfos()?;
            let mut count = 0;
            infos.Count(&mut count)?;
            (0..count)
                .map(|at| {
                    let mut id = 0;
                    infos.GetValueAtIndex(at)?.ProcessId(&mut id)?;
                    Ok(id.unsigned_abs())
                })
                .collect()
        }
    };
    *PROCESSES.lock().unwrap_or_else(PoisonError::into_inner) = list().unwrap_or_default();
}

/// A string that is asked for by a place to put it.
fn text(ask: impl FnOnce(*mut PWSTR) -> windows::core::Result<()>) -> String {
    let mut text = PWSTR::null();
    match ask(&mut text) {
        Ok(()) => take_pwstr(text),
        Err(_) => String::new(),
    }
}

fn wide(text: impl AsRef<OsStr>) -> Vec<u16> {
    text.as_ref().encode_wide().chain([0]).collect()
}

fn in_words(error: &webview2_com::Error) -> String {
    match error {
        webview2_com::Error::WindowsError(error) => error.message(),
        other => other.to_string(),
    }
}

#[cfg(test)]
mod tests {
    use std::sync::Arc;

    use serde_json::json;

    use super::*;

    const WAIT: Duration = Duration::from_secs(60);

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
        let started = order(Order::Start {
            url: "about:blank".into(),
            script: "window.answer = 42;".into(),
        });
        if let Err(why) = started {
            // A computer without the WebView2 runtime.
            eprintln!("skipped: {why}");
            return;
        }
        assert_eq!(
            order(run("chrome.webview.postMessage({ answer: window.answer })")),
            Ok(())
        );
        let said = loop {
            match events.recv_timeout(WAIT).expect("a message") {
                (of, Happened::Said { message, .. }) => break (of, message),
                (_, Happened::Lost { why }) => panic!("{why}"),
                _ => {}
            }
        };
        assert_eq!(said, (provider, json!({ "answer": 42 })));
        assert!(!processes().is_empty());
        assert_eq!(order(Order::Close), Ok(()));
        drop(views);
        // The browser takes a moment to let go of it, in which case it stays with the other
        // temporary files.
        let _ = std::fs::remove_dir_all(folder);
    }
}
