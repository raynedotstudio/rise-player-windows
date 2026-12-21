//! # rise-mpv
//!
//! A small, safe wrapper over the parts of the libmpv client API the player core needs, loaded at
//! runtime so the app ships (and can update) its own libmpv build without link-time coupling.
//!
//! This crate is not wired into the Windows app yet: `MpvPlaybackService` still drives libmpv
//! from C#. It is the landing zone for moving the playback engine into the shared core; see
//! `docs/rust-core-architecture.md`.

pub mod values;

use std::ffi::{c_char, c_int, c_void, CStr, CString};
use std::fmt;
use std::path::Path;
use std::ptr::NonNull;

use libloading::Library;

/// An error from loading libmpv or from an mpv API call.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum MpvError {
    /// The library could not be loaded or lacks a required symbol.
    Load(String),
    /// A string argument contained an interior NUL byte.
    InvalidString,
    /// libmpv returned this (negative) `mpv_error` code.
    Api(i32),
}

impl fmt::Display for MpvError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::Load(detail) => write!(f, "could not load libmpv: {detail}"),
            Self::InvalidString => f.write_str("argument contains a NUL byte"),
            Self::Api(code) => write!(f, "libmpv error {code}"),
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

/// The libmpv entry points we call, resolved once at load time.
struct Api {
    create: unsafe extern "C" fn() -> *mut RawHandle,
    initialize: unsafe extern "C" fn(*mut RawHandle) -> c_int,
    terminate_destroy: unsafe extern "C" fn(*mut RawHandle),
    set_option_string: unsafe extern "C" fn(*mut RawHandle, *const c_char, *const c_char) -> c_int,
    command: unsafe extern "C" fn(*mut RawHandle, *const *const c_char) -> c_int,
    set_property_string:
        unsafe extern "C" fn(*mut RawHandle, *const c_char, *const c_char) -> c_int,
    get_property_string: unsafe extern "C" fn(*mut RawHandle, *const c_char) -> *mut c_char,
    free: unsafe extern "C" fn(*mut c_void),
    wait_event: unsafe extern "C" fn(*mut RawHandle, f64) -> *mut RawEvent,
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
            get_property_string: symbol!("mpv_get_property_string"),
            free: symbol!("mpv_free"),
            wait_event: symbol!("mpv_wait_event"),
            _library: library,
        })
    }
}

/// An event from [`Mpv::wait_event`]. Event payloads are not decoded yet.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Event {
    /// The `mpv_event_id` (0 is `MPV_EVENT_NONE`, i.e. the wait timed out).
    pub id: i32,
    /// The `mpv_error` for request replies (0 on success).
    pub error: i32,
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
    pub fn new(library: &Path, options: &[(&str, &str)]) -> Result<Self, MpvError> {
        let api = Api::load(library)?;
        // SAFETY: `create` has no preconditions; it returns null on allocation failure.
        let handle = NonNull::new(unsafe { (api.create)() }).ok_or(MpvError::Api(-1))?;
        // From here `Drop` owns the handle, so every early return below destroys it.
        let mpv = Self {
            handle,
            api,
            wait_lock: std::sync::Mutex::new(()),
        };
        for (name, value) in options {
            let (name, value) = (c_string(name)?, c_string(value)?);
            // SAFETY: valid handle; both strings are NUL-terminated and outlive the call.
            check(unsafe {
                (mpv.api.set_option_string)(mpv.handle.as_ptr(), name.as_ptr(), value.as_ptr())
            })?;
        }
        // SAFETY: valid, not yet initialised handle.
        check(unsafe { (mpv.api.initialize)(mpv.handle.as_ptr()) })?;
        Ok(mpv)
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
        check(unsafe { (self.api.command)(self.handle.as_ptr(), argv.as_ptr()) })
    }

    pub fn set_property(&self, name: &str, value: &str) -> Result<(), MpvError> {
        let (name, value) = (c_string(name)?, c_string(value)?);
        // SAFETY: valid handle; NUL-terminated strings that outlive the call.
        check(unsafe {
            (self.api.set_property_string)(self.handle.as_ptr(), name.as_ptr(), value.as_ptr())
        })
    }

    /// Reads a property as a string, or `None` when it is unavailable.
    pub fn get_property(&self, name: &str) -> Result<Option<String>, MpvError> {
        let name = c_string(name)?;
        // SAFETY: valid handle; NUL-terminated name.
        let raw = unsafe { (self.api.get_property_string)(self.handle.as_ptr(), name.as_ptr()) };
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

    /// Waits up to `timeout_seconds` (negative waits forever) for the next event.
    pub fn wait_event(&self, timeout_seconds: f64) -> Event {
        let _waiting = self
            .wait_lock
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        // SAFETY: valid handle, and `wait_lock` keeps other threads out of `mpv_wait_event`. The event is owned by mpv and valid until the next wait, and we
        // copy out of it immediately.
        let event = unsafe { &*(self.api.wait_event)(self.handle.as_ptr(), timeout_seconds) };
        Event {
            id: event.event_id,
            error: event.error,
        }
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

fn check(code: c_int) -> Result<(), MpvError> {
    if code < 0 {
        Err(MpvError::Api(code))
    } else {
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_missing_library_is_a_load_error() {
        let error = Mpv::new(Path::new("definitely-not-libmpv-2.dll"), &[]).expect_err("must fail");
        assert!(matches!(error, MpvError::Load(_)));
    }
}
