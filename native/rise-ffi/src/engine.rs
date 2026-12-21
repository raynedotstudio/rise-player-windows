//! The playback engine (libmpv, loaded at runtime). Today this is a thin pass-through so shells
//! do not each need their own libmpv binding; it grows into the shared player session as the
//! transport logic moves out of the platform view models.

use std::collections::BTreeMap;
use std::ffi::c_char;
use std::path::Path;

use rise_mpv::{Mpv, MpvError};

use crate::abi::{
    guard, handle_arg, json_arg, str_arg, write_out, FfiError, RiseBuffer, RiseStatus,
};

/// A playback engine. Opaque to callers. Every call is thread-safe.
#[derive(Debug)]
pub struct RiseEngine(Mpv);

impl From<MpvError> for FfiError {
    fn from(error: MpvError) -> Self {
        let status = match error {
            MpvError::Load(_) => RiseStatus::NotFound,
            MpvError::InvalidString => RiseStatus::InvalidArgument,
            MpvError::Api(_) => RiseStatus::Engine,
        };
        Self::new(status, error.to_string())
    }
}

/// Loads libmpv from `library_path`, creates and initialises a player, and writes the handle to
/// `out`. `options_json` is optional: a JSON object of mpv options that must be set before
/// initialisation, e.g. `{"vo": "gpu", "idle": "yes"}`. Fails with `NotFound` when libmpv cannot
/// be loaded. Release the engine with `rise_engine_close`.
///
/// # Safety
/// `library_path` must be a valid string argument, `options_json` null or valid; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_engine_open(
    library_path: *const c_char,
    options_json: *const c_char,
    out: *mut *mut RiseEngine,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let library = unsafe { str_arg(library_path, "library_path") }?;
        let options: BTreeMap<String, String> = if options_json.is_null() {
            BTreeMap::new()
        } else {
            // SAFETY: caller contract.
            unsafe { json_arg(options_json, "options_json") }?
        };
        let pairs: Vec<(&str, &str)> = options
            .iter()
            .map(|(k, v)| (k.as_str(), v.as_str()))
            .collect();
        let engine = Box::new(RiseEngine(Mpv::new(Path::new(library), &pairs)?));
        // SAFETY: caller contract.
        unsafe { write_out(out, Box::into_raw(engine), "out") }
    })
}

/// Stops playback and destroys the engine. Null is ignored.
///
/// # Safety
/// `engine` must be null or a handle from `rise_engine_open` that is not in use and not used again.
#[no_mangle]
pub unsafe extern "C" fn rise_engine_close(engine: *mut RiseEngine) {
    if !engine.is_null() {
        // SAFETY: the caller hands back ownership of a pointer from Box::into_raw.
        drop(unsafe { Box::from_raw(engine) });
    }
}

/// Runs an mpv command given as a JSON array of strings, e.g. `["loadfile", "a.mp3", "replace"]`.
///
/// # Safety
/// `engine` must be a live handle; `args_json` a valid string argument.
#[no_mangle]
pub unsafe extern "C" fn rise_engine_command(
    engine: *const RiseEngine,
    args_json: *const c_char,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (engine, args) = unsafe {
            (
                handle_arg(engine, "engine")?,
                json_arg::<Vec<String>>(args_json, "args_json")?,
            )
        };
        if args.is_empty() {
            return Err(FfiError::invalid("a command needs at least a name"));
        }
        let args: Vec<&str> = args.iter().map(String::as_str).collect();
        Ok(engine.0.command(&args)?)
    })
}

/// Sets an mpv property from its string form, e.g. `("pause", "yes")`.
///
/// # Safety
/// `engine` must be a live handle; `name` and `value` valid string arguments.
#[no_mangle]
pub unsafe extern "C" fn rise_engine_set_property(
    engine: *const RiseEngine,
    name: *const c_char,
    value: *const c_char,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (engine, name, value) = unsafe {
            (
                handle_arg(engine, "engine")?,
                str_arg(name, "name")?,
                str_arg(value, "value")?,
            )
        };
        Ok(engine.0.set_property(name, value)?)
    })
}

/// Writes an mpv property's string form to `out`. Fails with `NotFound` when the property is
/// unavailable right now (e.g. `duration` with nothing loaded).
///
/// # Safety
/// `engine` must be a live handle; `name` a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_engine_get_property(
    engine: *const RiseEngine,
    name: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (engine, name) = unsafe { (handle_arg(engine, "engine")?, str_arg(name, "name")?) };
        let value = engine.0.get_property(name)?.ok_or_else(|| {
            FfiError::new(RiseStatus::NotFound, format!("`{name}` is unavailable"))
        })?;
        // SAFETY: caller contract.
        unsafe { write_out(out, RiseBuffer::from_string(value), "out") }
    })
}

/// Waits up to `timeout_seconds` for the next engine event and writes its `mpv_event_id` (0 when
/// the wait timed out) and `mpv_error` code. Call it from one event thread; concurrent waits are
/// serialised.
///
/// # Safety
/// `engine` must be a live handle; both out pointers writable.
#[no_mangle]
pub unsafe extern "C" fn rise_engine_wait_event(
    engine: *const RiseEngine,
    timeout_seconds: f64,
    out_event_id: *mut i32,
    out_error: *mut i32,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let engine = unsafe { handle_arg(engine, "engine") }?;
        let event = engine.0.wait_event(timeout_seconds);
        // SAFETY: caller contract.
        unsafe {
            write_out(out_event_id, event.id, "out_event_id")?;
            write_out(out_error, event.error, "out_error")
        }
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ffi::CString;

    #[test]
    fn a_missing_libmpv_is_reported_as_not_found() {
        let library = CString::new("definitely-not-libmpv-2.dll").expect("path");
        let mut engine = std::ptr::null_mut();
        // SAFETY: valid arguments; nothing is created on failure.
        let status = unsafe { rise_engine_open(library.as_ptr(), std::ptr::null(), &mut engine) };
        assert_eq!(status, RiseStatus::NotFound);
        assert!(engine.is_null());
    }
}
