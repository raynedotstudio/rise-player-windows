//! The player's part in the desktop, by the names in [`call`], and one listener for what happens
//! there by itself.

use std::collections::HashMap;
use std::ffi::{c_char, c_void, CString};
use std::path::Path;
use std::sync::atomic::{AtomicU32, Ordering};
use std::sync::{Mutex, OnceLock, RwLock};

use rise_core::media::formats;
use rise_desktop::casting::{self, Look, Seen};
use rise_desktop::keys::{Command, Keys};
use rise_desktop::place::{self, Access, Point};
use rise_desktop::{calendar, clipboard, equaliser, file_menu, idle, memory, shell, taskbar};
use serde::Serialize;
use serde_json::Value;

use crate::abi::{guard, json_buffer, lock, FfiError, FfiResult, RiseBuffer, RiseStatus};
use crate::call::Args;

/// Told what happens on the desktop, on any thread: `event` is a JSON object, valid during the
/// call, whose `event` is `key`, `button`, `casting`, `placeAccess` or `placeAnswer`.
pub type RiseDesktopEvents = extern "C" fn(context: *mut c_void, event: *const c_char);

#[derive(Clone, Copy)]
struct Listener {
    call: RiseDesktopEvents,
    context: *mut c_void,
}

// SAFETY: the context is only handed back to the caller, who agreed to be called on any thread.
unsafe impl Send for Listener {}
// SAFETY: as above.
unsafe impl Sync for Listener {}

static LISTENER: RwLock<Option<Listener>> = RwLock::new(None);

#[derive(Serialize)]
#[serde(tag = "event", rename_all = "camelCase")]
enum Happened<'a> {
    Key {
        command: Command,
    },
    /// Of a window on the taskbar.
    Button {
        command: Command,
        window: isize,
    },
    Casting {
        look: u32,
        seen: &'a Seen,
    },
    PlaceAccess,
    PlaceAnswer {
        access: Access,
    },
}

fn tell(what: &Happened<'_>) {
    let listener = *LISTENER
        .read()
        .unwrap_or_else(std::sync::PoisonError::into_inner);
    let Some(listener) = listener else { return };
    // JSON holds no NUL, so this always succeeds.
    if let Ok(text) = CString::new(serde_json::to_string(what).unwrap_or_default()) {
        (listener.call)(listener.context, text.as_ptr());
    }
}

/// Has `events` told what happens on the desktop from now on, in place of the one before.
///
/// # Safety
/// `events` must be callable with `context` on any thread for as long as the library is loaded.
#[no_mangle]
pub unsafe extern "C" fn rise_desktop_listen(
    events: RiseDesktopEvents,
    context: *mut c_void,
) -> RiseStatus {
    guard(|| {
        *LISTENER
            .write()
            .unwrap_or_else(std::sync::PoisonError::into_inner) = Some(Listener {
            call: events,
            context,
        });
        Ok(())
    })
}

static KEYS: Mutex<Option<Keys>> = Mutex::new(None);

fn looks() -> &'static Mutex<HashMap<u32, Look>> {
    static LOOKS: OnceLock<Mutex<HashMap<u32, Look>>> = OnceLock::new();
    LOOKS.get_or_init(Mutex::default)
}

fn failed(problem: impl ToString) -> FfiError {
    FfiError::new(RiseStatus::Io, problem.to_string())
}

fn keys(run: impl FnOnce(&Keys) -> Result<(), String>) -> FfiResult<RiseBuffer> {
    if let Some(keys) = &*lock(&KEYS) {
        run(keys).map_err(failed)?;
    }
    nothing()
}

fn nothing() -> FfiResult<RiseBuffer> {
    json_buffer(&Value::Null)
}

/// Runs a method whose name begins with `desktop.`. The names in quotes are its arguments.
pub(crate) fn call(method: &str, a: &Args, body: &[u8]) -> FfiResult<RiseBuffer> {
    match method {
        // The media keys. The body is the cover.
        "desktop.keys.open" => {
            // The one before goes first, as two would be shown at a time.
            lock(&KEYS).take();
            let keys = Keys::open(Box::new(|command| tell(&Happened::Key { command })));
            *lock(&KEYS) = Some(keys.map_err(failed)?);
            nothing()
        }
        "desktop.keys.show" => {
            let state = a.get("state")?;
            keys(|keys| keys.show(state))
        }
        "desktop.keys.describe" => {
            let song = a.get("song")?;
            keys(|keys| keys.describe(&song, body))
        }
        "desktop.keys.close" => {
            lock(&KEYS).take();
            nothing()
        }

        // The buttons of a window on the taskbar. These have to be called on the thread of the window.
        "desktop.taskbar.open" => {
            let window = a.get("window")?;
            let pressed = Box::new(move |command| tell(&Happened::Button { command, window }));
            taskbar::open(window, a.get("labels")?, pressed).map_err(failed)?;
            nothing()
        }
        "desktop.taskbar.show" => {
            taskbar::show(a.get("window")?, a.get("playing")?);
            nothing()
        }
        "desktop.taskbar.close" => {
            taskbar::close(a.get("window")?);
            nothing()
        }

        // The menu of files and discs in the file manager.
        "desktop.fileMenu.register" => {
            let menu = a.get("menu")?;
            file_menu::register(&menu, formats::MEDIA_EXTENSIONS).map_err(failed)?;
            nothing()
        }
        "desktop.fileMenu.registerDiscs" => {
            file_menu::register_discs(a.text("program")?).map_err(failed)?;
            nothing()
        }
        // Returns once the file manager has asked nothing for a while.
        "desktop.fileMenu.serve" => {
            file_menu::serve(a.get("menu")?, formats::is_media_file).map_err(failed)?;
            nothing()
        }

        // The separate equaliser app. `folder` is where the player is.
        "desktop.equaliser.isThere" => {
            json_buffer(&equaliser::is_there(Path::new(a.text("folder")?)))
        }
        "desktop.equaliser.open" => {
            equaliser::open(Path::new(a.text("folder")?)).map_err(failed)?;
            nothing()
        }

        // Other devices to play on.
        "desktop.casting.look" => {
            static NUMBER: AtomicU32 = AtomicU32::new(1);
            let number = NUMBER.fetch_add(1, Ordering::Relaxed);
            let seen = Box::new(move |seen: &Seen| {
                tell(&Happened::Casting { look: number, seen });
            });
            let look = Look::start(seen).map_err(failed)?;
            lock(looks()).insert(number, look);
            json_buffer(&number)
        }
        "desktop.casting.stopLooking" => {
            // Let go of before it is dropped, which may wait for one that is telling.
            let look = lock(looks()).remove(&a.get("look")?);
            drop(look);
            nothing()
        }
        "desktop.casting.can" => json_buffer(&casting::can_cast(a.text("path")?)),
        "desktop.casting.cast" => {
            json_buffer(&casting::cast(a.text("device")?, a.text("path")?).err())
        }
        "desktop.casting.stop" => json_buffer(&casting::stop()),

        // Where the computer is.
        "desktop.place.watch" => {
            place::watch(|| tell(&Happened::PlaceAccess)).map_err(failed)?;
            nothing()
        }
        "desktop.place.access" => json_buffer(&place::access().map_err(failed)?),
        "desktop.place.ask" => {
            place::ask(|access| tell(&Happened::PlaceAnswer { access })).map_err(failed)?;
            nothing()
        }
        "desktop.place.here" => json_buffer(&place::area_of(place::here().map_err(failed)?)),
        "desktop.place.areaOf" => json_buffer(&place::area_of(Point {
            latitude: a.get("latitude")?,
            longitude: a.get("longitude")?,
        })),
        "desktop.place.cities" => json_buffer(place::CITIES),
        "desktop.place.countryOfClock" => json_buffer(&place::country_of_clock()),
        "desktop.place.countryFirst" => json_buffer(&place::country_first(
            &a.get::<Vec<_>>("zones")?,
            a.text("country")?,
        )),
        "desktop.calendar.file" => {
            json_buffer(&calendar::file_of(&a.get("occasion")?, a.get("now")?))
        }

        // The file manager, and other apps.
        "desktop.clipboard.text" => done(clipboard::copy_text(a.text("text")?)),
        "desktop.clipboard.picture" => done(clipboard::copy_picture(path(a)?)),
        // What of some files can be shared, and what to call it: `{files, title}`.
        "desktop.shell.toShare" => json_buffer(&shell::to_share(
            &a.get::<Vec<_>>("paths")?,
            a.text("title")?,
        )),
        // Starts a program with an option and a file.
        "desktop.shell.start" => {
            let (program, path) = (Path::new(a.text("program")?), Path::new(a.text("path")?));
            shell::start_program(program, &[a.text("option")?.as_ref(), path.as_os_str()])
                .map_err(failed)?;
            nothing()
        }
        "desktop.shell.reveal" => done(shell::reveal(path(a)?)),
        "desktop.shell.openFolder" => done(shell::open_folder(path(a)?)),
        "desktop.shell.open" => done(shell::open(path(a)?)),
        "desktop.shell.openLink" => json_buffer(&shell::open_link(a.text("address")?)),
        "desktop.shell.canOpenLink" => json_buffer(&shell::can_open_link(a.text("address")?)),
        "desktop.shell.openWith" => done(shell::open_with(path(a)?)),
        "desktop.shell.properties" => done(shell::properties(path(a)?, a.get("window")?)),
        "desktop.shell.defaultApp" => json_buffer(&shell::default_app(path(a)?)),

        // Whether the computer is being used, and memory that is not needed any more.
        "desktop.use" => json_buffer(&idle::now()),
        "desktop.memory.giveBackHeaps" => {
            memory::give_back_heaps();
            nothing()
        }
        "desktop.memory.giveBackPages" => {
            memory::give_back_pages();
            nothing()
        }
        _ => Err(FfiError::invalid(format!("there is no method `{method}`"))),
    }
}

fn path<'a>(args: &'a Args) -> FfiResult<&'a Path> {
    args.text("path").map(Path::new)
}

fn done(result: std::io::Result<()>) -> FfiResult<RiseBuffer> {
    result.map_err(failed)?;
    nothing()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn events_are_told_as_json() {
        static HEARD: Mutex<Vec<String>> = Mutex::new(Vec::new());
        extern "C" fn hear(_: *mut c_void, event: *const c_char) {
            // SAFETY: It is text that ends, and lasts for the call.
            let text = unsafe { std::ffi::CStr::from_ptr(event) };
            lock(&HEARD).push(text.to_string_lossy().into_owned());
        }
        // SAFETY: It can be called from anywhere, and takes no context.
        assert_eq!(
            unsafe { rise_desktop_listen(hear, std::ptr::null_mut()) },
            RiseStatus::Ok
        );
        tell(&Happened::Key {
            command: Command::Next,
        });
        tell(&Happened::Casting {
            look: 3,
            seen: &Seen::default(),
        });
        tell(&Happened::PlaceAnswer {
            access: Access::NotAllowed,
        });
        assert_eq!(
            *lock(&HEARD),
            [
                r#"{"event":"key","command":"next"}"#,
                r#"{"event":"casting","look":3,"seen":{"devices":[],"isLooking":false}}"#,
                r#"{"event":"placeAnswer","access":"notAllowed"}"#,
            ]
        );
    }
}
