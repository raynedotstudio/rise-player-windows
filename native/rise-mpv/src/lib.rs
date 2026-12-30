//! # rise-mpv
//!
//! A small, safe wrapper over the parts of the libmpv client API the player core needs, loaded at
//! runtime so the app ships (and can update) its own libmpv build without link-time coupling.
//!
//! [`Player`] is the playback engine built on it: loading, gapless and crossfaded changes of song,
//! smart volume and what is known about the open file. A shell adds the picture, by making a render
//! context on [`Mpv::raw_handle`].

mod controls;
mod convert;
mod covers;
mod disc;
pub mod inspect;
mod meter;
mod opening;
mod place;
mod player;
mod render;
mod rip;
mod screen;
pub mod still;
mod stream;
pub mod values;
mod video_loop;

pub use controls::{Chosen, Fit, TrackUse, VideoLook};
pub use convert::{stop_converting, Conversion, ConversionJob, ConvertError, ConvertRequest};
pub use disc::{Disc, Title};
pub use meter::LoudnessMeter;
pub use opening::{Asked, Found, Opened};
pub use player::{
    AudioDevice, Direct, Event as PlayerEvent, Features, Held, Kind, LoadError, LoadRequest,
    Loaded, Metadata, NextSong, Player, QualityLimit, Readings, Settings, State, Track, TrackKind,
};
pub use rip::{Rip, RipTrack};
pub use screen::{Failed, Screen};
pub use stream::use_sound_font;
pub use video_loop::{use_library, VideoLoop};

use std::ffi::{c_char, c_int, c_void, CStr, CString};
use std::fmt;
use std::path::Path;
use std::ptr::NonNull;

use libloading::Library;

/// Called once a file has been opened, before anything is made to decode it.
const OPENED_HOOK: &CStr = c"on_preloaded";

/// An error from loading libmpv or from an mpv API call.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum MpvError {
    /// The library could not be loaded or lacks a required symbol.
    Load(String),
    /// A string argument contained an interior NUL byte.
    InvalidString,
    /// libmpv returned this (negative) `mpv_error` code, which it describes so.
    Api(i32, String),
}

impl fmt::Display for MpvError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::Load(detail) => write!(f, "could not load libmpv: {detail}"),
            Self::InvalidString => f.write_str("argument contains a NUL byte"),
            Self::Api(code, text) => write!(f, "{text} (mpv error {code})"),
        }
    }
}

impl std::error::Error for MpvError {}

#[repr(C)]
struct RawHandle {
    _private: [u8; 0],
}

#[repr(C)]
struct RawEvent {
    event_id: c_int,
    error: c_int,
    reply_userdata: u64,
    data: *mut c_void,
}

#[repr(C)]
struct RawHook {
    name: *const c_char,
    id: u64,
}

#[repr(C)]
struct RawEndFile {
    reason: c_int,
    error: c_int,
    entry: i64,
}

const EVENT_SHUTDOWN: c_int = 1;
const EVENT_START_FILE: c_int = 6;
const EVENT_END_FILE: c_int = 7;
const EVENT_HOOK: c_int = 25;
const EVENT_FILE_LOADED: c_int = 8;
const EVENT_VIDEO_RECONFIG: c_int = 17;
const END_REASON_EOF: c_int = 0;
const END_REASON_ERROR: c_int = 4;
const FORMAT_STRING: c_int = 1;
const PROPERTY_UNAVAILABLE: c_int = -10;

/// The libmpv entry points we call, resolved once at load time.
struct Api {
    create: unsafe extern "C" fn() -> *mut RawHandle,
    initialize: unsafe extern "C" fn(*mut RawHandle) -> c_int,
    terminate_destroy: unsafe extern "C" fn(*mut RawHandle),
    set_option_string: unsafe extern "C" fn(*mut RawHandle, *const c_char, *const c_char) -> c_int,
    command: unsafe extern "C" fn(*mut RawHandle, *const *const c_char) -> c_int,
    set_property_string:
        unsafe extern "C" fn(*mut RawHandle, *const c_char, *const c_char) -> c_int,
    get_property:
        unsafe extern "C" fn(*mut RawHandle, *const c_char, c_int, *mut *mut c_char) -> c_int,
    free: unsafe extern "C" fn(*mut c_void),
    wait_event: unsafe extern "C" fn(*mut RawHandle, f64) -> *mut RawEvent,
    wakeup: unsafe extern "C" fn(*mut RawHandle),
    error_string: unsafe extern "C" fn(c_int) -> *const c_char,
    command_string: unsafe extern "C" fn(*mut RawHandle, *const c_char) -> c_int,
    hook_add: unsafe extern "C" fn(*mut RawHandle, u64, *const c_char, c_int) -> c_int,
    hook_continue: unsafe extern "C" fn(*mut RawHandle, u64) -> c_int,
    stream_cb_add_ro:
        unsafe extern "C" fn(*mut RawHandle, *const c_char, *mut c_void, stream::Open) -> c_int,
    // Keeps the code the pointers above point into loaded. Must be dropped last (field order).
    _library: Library,
}

impl Api {
    fn load(path: &Path) -> Result<Self, MpvError> {
        let load_error = |e: libloading::Error| MpvError::Load(e.to_string());
        // SAFETY: loading libmpv runs its initialisers, which have no preconditions on us.
        let library = unsafe { Library::new(path) }.map_err(load_error)?;
        macro_rules! symbol {
            ($name:literal) => {
                // SAFETY: the symbol is libmpv's, and the declared type matches its C prototype
                // in <mpv/client.h>. The pointer stays valid while `_library` is alive.
                *unsafe { library.get(concat!($name, "\0").as_bytes()) }.map_err(load_error)?
            };
        }
        Ok(Self {
            create: symbol!("mpv_create"),
            initialize: symbol!("mpv_initialize"),
            terminate_destroy: symbol!("mpv_terminate_destroy"),
            set_option_string: symbol!("mpv_set_option_string"),
            command: symbol!("mpv_command"),
            set_property_string: symbol!("mpv_set_property_string"),
            get_property: symbol!("mpv_get_property"),
            free: symbol!("mpv_free"),
            wait_event: symbol!("mpv_wait_event"),
            wakeup: symbol!("mpv_wakeup"),
            error_string: symbol!("mpv_error_string"),
            command_string: symbol!("mpv_command_string"),
            hook_add: symbol!("mpv_hook_add"),
            hook_continue: symbol!("mpv_hook_continue"),
            stream_cb_add_ro: symbol!("mpv_stream_cb_add_ro"),
            _library: library,
        })
    }
}

/// An event from [`Mpv::wait_event`].
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Event {
    /// The wait timed out or was woken, or something happened that the player has no use for.
    Other,
    Shutdown,
    /// The playlist entry with this id is being opened. Ids only ever go up.
    Started(i64),
    /// The entry started last is open.
    FileLoaded,
    VideoReconfig,
    /// A file is open, and waits for [`Mpv::go_on`] with this number before it is decoded.
    Opened(u64),
    /// The entry played to its end.
    Ended(i64),
    /// The entry could not be opened, or broke off.
    Broken(i64, MpvError),
}

/// An initialised mpv player instance.
pub struct Mpv {
    handle: NonNull<RawHandle>,
    api: Api,
    /// libmpv allows only one thread at a time in `mpv_wait_event`.
    wait_lock: std::sync::Mutex<()>,
}

impl fmt::Debug for Mpv {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.debug_struct("Mpv")
            .field("handle", &self.handle)
            .finish_non_exhaustive()
    }
}

// SAFETY: the libmpv client API is thread-safe for a single handle (client.h: "all functions are
// thread-safe"), so the handle may move between threads.
unsafe impl Send for Mpv {}

// SAFETY: as above, every call may be made concurrently on one handle, except `mpv_wait_event`,
// which `wait_event` serialises behind `wait_lock`.
unsafe impl Sync for Mpv {}

impl Mpv {
    /// Loads libmpv from `library`, creates a player, applies `options` (which must be set before
    /// initialisation, e.g. `vo=null` or encoding options) and initialises it.
    ///
    /// Options in `optional` may be unknown to this build of libmpv.
    pub fn new(
        library: &Path,
        options: &[(&str, &str)],
        optional: &[(&str, &str)],
    ) -> Result<Self, MpvError> {
        let api = Api::load(library)?;
        // SAFETY: `create` has no preconditions; it returns null on allocation failure.
        let handle = NonNull::new(unsafe { (api.create)() })
            .ok_or_else(|| MpvError::Api(-1, "no memory for a player".to_owned()))?;
        // From here `Drop` owns the handle, so every early return below destroys it.
        let mpv = Self {
            handle,
            api,
            wait_lock: std::sync::Mutex::new(()),
        };
        for (name, value) in options {
            mpv.set_option(name, value)?;
        }
        for (name, value) in optional {
            let _ = mpv.set_option(name, value);
        }
        // SAFETY: valid, not yet initialised handle.
        mpv.check(unsafe { (mpv.api.initialize)(mpv.handle.as_ptr()) })?;
        for (scheme, open) in stream::SCHEMES {
            mpv.protocol(scheme, std::ptr::null_mut(), open)?;
        }
        Ok(mpv)
    }

    /// The `mpv_handle*`, for the part of libmpv only a shell can drive, rendering. It must not be destroyed, nor used after this player is dropped.
    pub fn raw_handle(&self) -> *mut c_void {
        self.handle.as_ptr().cast()
    }

    /// Has mpv open addresses of a scheme with a function of ours, which is given `data`. That must
    /// live as long as this player.
    fn protocol(
        &self,
        scheme: &CStr,
        data: *mut c_void,
        open: stream::Open,
    ) -> Result<(), MpvError> {
        // SAFETY: valid handle and terminated name; the function lives as long as the program.
        self.check(unsafe {
            (self.api.stream_cb_add_ro)(self.handle.as_ptr(), scheme.as_ptr(), data, open)
        })
    }

    fn set_option(&self, name: &str, value: &str) -> Result<(), MpvError> {
        let (name, value) = (c_string(name)?, c_string(value)?);
        // SAFETY: valid handle; both strings are NUL-terminated and outlive the call.
        self.check(unsafe {
            (self.api.set_option_string)(self.handle.as_ptr(), name.as_ptr(), value.as_ptr())
        })
    }

    /// Runs commands written as in mpv's `input.conf`, e.g. `"cycle mute; seek 5"`.
    pub fn command_line(&self, line: &str) -> Result<(), MpvError> {
        let line = c_string(line)?;
        // SAFETY: valid handle; NUL-terminated string that outlives the call.
        self.check(unsafe { (self.api.command_string)(self.handle.as_ptr(), line.as_ptr()) })
    }

    /// Runs an mpv command, e.g. `["loadfile", path]`.
    pub fn command(&self, args: &[&str]) -> Result<(), MpvError> {
        let owned = args
            .iter()
            .map(|a| c_string(a))
            .collect::<Result<Vec<_>, _>>()?;
        let mut argv: Vec<*const c_char> = owned.iter().map(|a| a.as_ptr()).collect();
        argv.push(std::ptr::null());
        // SAFETY: valid handle; `argv` is a NULL-terminated array of strings that outlive the call.
        self.check(unsafe { (self.api.command)(self.handle.as_ptr(), argv.as_ptr()) })
    }

    pub fn set_property(&self, name: &str, value: &str) -> Result<(), MpvError> {
        let (name, value) = (c_string(name)?, c_string(value)?);
        // SAFETY: valid handle; NUL-terminated strings that outlive the call.
        self.check(unsafe {
            (self.api.set_property_string)(self.handle.as_ptr(), name.as_ptr(), value.as_ptr())
        })
    }

    /// Reads a property as a string, or `None` when it is unavailable right now.
    pub fn get_property(&self, name: &str) -> Result<Option<String>, MpvError> {
        let name = c_string(name)?;
        let mut raw: *mut c_char = std::ptr::null_mut();
        // SAFETY: valid handle; NUL-terminated name; for this format mpv writes one string pointer.
        let code = unsafe {
            (self.api.get_property)(self.handle.as_ptr(), name.as_ptr(), FORMAT_STRING, &mut raw)
        };
        if code == PROPERTY_UNAVAILABLE {
            return Ok(None);
        }
        self.check(code)?;
        if raw.is_null() {
            return Ok(None);
        }
        // SAFETY: mpv returned a NUL-terminated string we own until we pass it to `mpv_free`.
        let value = unsafe { CStr::from_ptr(raw) }
            .to_string_lossy()
            .into_owned();
        // SAFETY: `raw` came from mpv and is freed exactly once.
        unsafe { (self.api.free)(raw.cast()) };
        Ok(Some(value))
    }

    /// A property's string form, or an empty one when it cannot be read.
    pub fn text(&self, name: &str) -> String {
        self.get_property(name).ok().flatten().unwrap_or_default()
    }

    /// A property as a number, or `None` when it is not a finite one.
    pub fn number(&self, name: &str) -> Option<f64> {
        values::parse_finite(&self.text(name))
    }

    pub fn is_set(&self, name: &str) -> bool {
        matches!(self.text(name).as_str(), "yes" | "true" | "1")
    }

    /// Waits up to `timeout_seconds` (negative waits forever) for the next event.
    pub fn wait_event(&self, timeout_seconds: f64) -> Event {
        let _waiting = self
            .wait_lock
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        // SAFETY: valid handle, and `wait_lock` keeps other threads out of `mpv_wait_event`. The
        // event is owned by mpv and valid until the next wait, and we copy out of it here.
        let event = unsafe { &*(self.api.wait_event)(self.handle.as_ptr(), timeout_seconds) };
        match event.event_id {
            EVENT_SHUTDOWN => Event::Shutdown,
            EVENT_FILE_LOADED => Event::FileLoaded,
            EVENT_VIDEO_RECONFIG => Event::VideoReconfig,
            EVENT_HOOK if !event.data.is_null() => {
                // SAFETY: the data of this event is an `mpv_event_hook`.
                Event::Opened(unsafe { &*event.data.cast::<RawHook>() }.id)
            }
            EVENT_START_FILE if !event.data.is_null() => {
                // SAFETY: the data of this event is an `mpv_event_start_file`: one entry id.
                Event::Started(unsafe { *event.data.cast::<i64>() })
            }
            EVENT_END_FILE if !event.data.is_null() => {
                // SAFETY: the data of this event is an `mpv_event_end_file`, which starts so.
                let end = unsafe { &*event.data.cast::<RawEndFile>() };
                match end.reason {
                    END_REASON_EOF => Event::Ended(end.entry),
                    END_REASON_ERROR => Event::Broken(end.entry, self.error(end.error)),
                    _ => Event::Other,
                }
            }
            _ => Event::Other,
        }
    }

    /// Has every file wait between being opened and being decoded (see [`Event::Opened`]).
    pub fn wait_before_decoding(&self) -> Result<(), MpvError> {
        let add = self.api.hook_add;
        // SAFETY: valid handle and string, which mpv copies.
        self.check(unsafe { add(self.handle.as_ptr(), 0, OPENED_HOOK.as_ptr(), 0) })
    }

    /// Lets a file that waits go on.
    pub fn go_on(&self, opened: u64) {
        // SAFETY: valid handle. A number that is not waiting is refused.
        unsafe { (self.api.hook_continue)(self.handle.as_ptr(), opened) };
    }

    /// Makes a [`Mpv::wait_event`] in progress on another thread return now.
    pub fn wake(&self) {
        // SAFETY: valid handle; may be called from any thread at any time.
        unsafe { (self.api.wakeup)(self.handle.as_ptr()) };
    }

    fn check(&self, code: c_int) -> Result<(), MpvError> {
        if code < 0 {
            Err(self.error(code))
        } else {
            Ok(())
        }
    }

    fn error(&self, code: c_int) -> MpvError {
        // SAFETY: gives a static NUL-terminated string for any code.
        let text = unsafe { CStr::from_ptr((self.api.error_string)(code)) };
        MpvError::Api(code, text.to_string_lossy().into_owned())
    }
}

impl Drop for Mpv {
    fn drop(&mut self) {
        // SAFETY: the handle is valid and destroyed exactly once; `api` (and with it the library)
        // is dropped only after this returns.
        unsafe { (self.api.terminate_destroy)(self.handle.as_ptr()) };
    }
}

fn c_string(value: &str) -> Result<CString, MpvError> {
    CString::new(value).map_err(|_| MpvError::InvalidString)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_missing_library_is_a_load_error() {
        let error =
            Mpv::new(Path::new("definitely-not-libmpv-2.dll"), &[], &[]).expect_err("must fail");
        assert!(matches!(error, MpvError::Load(_)));
    }
}
