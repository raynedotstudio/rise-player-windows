//! Persistent settings.
//!
//! A `RiseSettings` is one settings file. Values cross as JSON: reads apply each key's default
//! and rules, writes are validated and saved atomically. Thread-safe.

use std::collections::BTreeMap;
use std::ffi::c_char;
use std::path::Path;
use std::sync::Mutex;

use rise_core::settings::{Opened, Store};
use serde_json::Value;

use crate::abi::{
    guard, handle_arg, json_arg, json_buffer, lock, opt_str_arg, str_arg, write_out, FfiResult,
    RiseBuffer, RiseStatus,
};

/// An open settings file. Opaque to callers.
#[derive(Debug)]
pub struct RiseSettings(Mutex<Store>);

/// How a settings file came to be open.
#[repr(i32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RiseSettingsOpened {
    /// The file was read.
    Existing = 0,
    /// There was no file yet: import settings from an earlier store with `rise_settings_import`.
    New = 1,
    /// The file was damaged; it was set aside as `<name>.json.bad` and the store starts empty.
    Recovered = 2,
}

/// # Safety
/// `settings` must be null or a live handle.
unsafe fn with_store<T>(
    settings: *const RiseSettings,
    f: impl FnOnce(&mut Store) -> FfiResult<T>,
) -> FfiResult<T> {
    // SAFETY: forwarded caller contract.
    let settings = unsafe { handle_arg(settings, "settings") }?;
    f(&mut lock(&settings.0))
}

/// Opens (creating its folder if needed) the settings file at `path`. Release it with
/// `rise_settings_close`.
///
/// # Safety
/// `path` must be a valid string argument; both out pointers writable.
#[no_mangle]
pub unsafe extern "C" fn rise_settings_open(
    path: *const c_char,
    out: *mut *mut RiseSettings,
    out_opened: *mut RiseSettingsOpened,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let path = Path::new(unsafe { str_arg(path, "path") }?);
        let (store, opened) = Store::open(path)?;
        let opened = match opened {
            Opened::Existing => RiseSettingsOpened::Existing,
            Opened::New => RiseSettingsOpened::New,
            Opened::Recovered => RiseSettingsOpened::Recovered,
        };
        // SAFETY: caller contract.
        unsafe {
            write_out(out_opened, opened, "out_opened")?;
            write_out(
                out,
                Box::into_raw(Box::new(RiseSettings(Mutex::new(store)))),
                "out",
            )
        }
    })
}

/// Releases a settings handle. Null is ignored.
///
/// # Safety
/// `settings` must be null or a live handle, not used again afterwards.
#[no_mangle]
pub unsafe extern "C" fn rise_settings_close(settings: *mut RiseSettings) {
    if !settings.is_null() {
        // SAFETY: caller contract: the handle came from `rise_settings_open`.
        drop(unsafe { Box::from_raw(settings) });
    }
}

/// Writes the value of `key` as JSON: its default when nothing usable is stored, and `null` for
/// an unknown key that was never set.
///
/// # Safety
/// `settings` must be a live handle; `key` a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_settings_get(
    settings: *const RiseSettings,
    key: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let key = unsafe { str_arg(key, "key") }?;
        // SAFETY: caller contract.
        let value = unsafe { with_store(settings, |s| Ok(s.get(key))) }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, json_buffer(&value)?, "out") }
    })
}

/// Stores `value_json` under `key` after applying the key's rules (clamping, rounding). Fails with
/// `InvalidArgument` when the value has the wrong shape for the key.
///
/// # Safety
/// `settings` must be a live handle; `key` and `value_json` valid string arguments.
#[no_mangle]
pub unsafe extern "C" fn rise_settings_set(
    settings: *const RiseSettings,
    key: *const c_char,
    value_json: *const c_char,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (key, value) = unsafe {
            (
                str_arg(key, "key")?,
                json_arg::<Value>(value_json, "value_json")?,
            )
        };
        // SAFETY: caller contract.
        unsafe { with_store(settings, |s| Ok(s.set(key, &value)?)) }
    })
}

/// Forgets `key`, so it reads as its default.
///
/// # Safety
/// `settings` must be a live handle; `key` a valid string argument.
#[no_mangle]
pub unsafe extern "C" fn rise_settings_remove(
    settings: *const RiseSettings,
    key: *const c_char,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let key = unsafe { str_arg(key, "key") }?;
        // SAFETY: caller contract.
        unsafe { with_store(settings, |s| Ok(s.remove(key)?)) }
    })
}

/// Adds (`add` true) or removes the text values of `items_json` (a JSON array) in a list setting,
/// comparing without regard to case.
///
/// # Safety
/// `settings` must be a live handle; `key` and `items_json` valid string arguments.
#[no_mangle]
pub unsafe extern "C" fn rise_settings_list_change(
    settings: *const RiseSettings,
    key: *const c_char,
    items_json: *const c_char,
    add: bool,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (key, items) = unsafe {
            (
                str_arg(key, "key")?,
                json_arg::<Vec<String>>(items_json, "items_json")?,
            )
        };
        // SAFETY: caller contract.
        unsafe {
            with_store(settings, |s| {
                if add {
                    s.list_add(key, &items)?;
                } else {
                    s.list_remove(key, &items)?;
                }
                Ok(())
            })
        }
    })
}

/// Copies settings from an earlier store (`values_json`, a JSON object of key to value) for keys
/// not already set, skipping values that do not fit. Writes how many keys were imported.
///
/// # Safety
/// `settings` must be a live handle; `values_json` a valid string argument; `out_count` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_settings_import(
    settings: *const RiseSettings,
    values_json: *const c_char,
    out_count: *mut usize,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let values = unsafe { json_arg::<BTreeMap<String, Value>>(values_json, "values_json") }?;
        // SAFETY: caller contract.
        let count = unsafe { with_store(settings, |s| Ok(s.import(&values)?)) }?;
        // SAFETY: caller contract.
        unsafe { write_out(out_count, count, "out_count") }
    })
}

/// Writes the stored resume position for `path` (compared without regard to case). `out_has` is
/// false when there is none.
///
/// # Safety
/// `settings` must be a live handle; `path` a valid string argument; both out pointers writable.
#[no_mangle]
pub unsafe extern "C" fn rise_settings_resume_get(
    settings: *const RiseSettings,
    path: *const c_char,
    out_has: *mut bool,
    out_ms: *mut i64,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let path = unsafe { str_arg(path, "path") }?;
        // SAFETY: caller contract.
        let stored = unsafe { with_store(settings, |s| Ok(s.resume_get(path))) }?;
        // SAFETY: caller contract.
        unsafe {
            write_out(out_has, stored.is_some(), "out_has")?;
            write_out(out_ms, stored.unwrap_or_default(), "out_ms")
        }
    })
}

/// Applies a playback tick to `path`'s resume position: positions near the start or end are
/// forgotten, small moves are not written, and only the newest 200 files are kept. Writes
/// whether anything changed.
///
/// # Safety
/// `settings` must be a live handle; `path` a valid string argument; `out_changed` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_settings_resume_update(
    settings: *const RiseSettings,
    path: *const c_char,
    position_ms: i64,
    duration_ms: i64,
    out_changed: *mut bool,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let path = unsafe { str_arg(path, "path") }?;
        // SAFETY: caller contract.
        let changed = unsafe {
            with_store(settings, |s| {
                Ok(s.resume_update(path, position_ms, duration_ms)?)
            })
        }?;
        // SAFETY: caller contract.
        unsafe { write_out(out_changed, changed, "out_changed") }
    })
}

/// Forgets `path`'s resume position, or every position when `path` is null.
///
/// # Safety
/// `settings` must be a live handle; `path` null or a valid string argument.
#[no_mangle]
pub unsafe extern "C" fn rise_settings_resume_clear(
    settings: *const RiseSettings,
    path: *const c_char,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let path = unsafe { opt_str_arg(path, "path") }?;
        // SAFETY: caller contract.
        unsafe { with_store(settings, |s| Ok(s.resume_clear(path)?)) }
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ffi::CString;

    #[test]
    fn settings_round_trip_through_the_abi() {
        let dir = std::env::temp_dir().join(format!("rise-ffi-settings-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        let path =
            CString::new(dir.join("settings.json").to_string_lossy().as_ref()).expect("path");
        let key = CString::new("Player.Volume").expect("key");
        let mut settings = std::ptr::null_mut();
        let mut opened = RiseSettingsOpened::Existing;
        // SAFETY: valid pointers throughout; the handle is closed at the end.
        unsafe {
            assert_eq!(
                rise_settings_open(path.as_ptr(), &mut settings, &mut opened),
                RiseStatus::Ok
            );
            assert_eq!(opened, RiseSettingsOpened::New);
            let value = CString::new("250").expect("json");
            assert_eq!(
                rise_settings_set(settings, key.as_ptr(), value.as_ptr()),
                RiseStatus::Ok
            );
            let bad = CString::new("\"loud\"").expect("json");
            assert_eq!(
                rise_settings_set(settings, key.as_ptr(), bad.as_ptr()),
                RiseStatus::InvalidArgument
            );
            let mut buffer = RiseBuffer::empty();
            assert_eq!(
                rise_settings_get(settings, key.as_ptr(), &mut buffer),
                RiseStatus::Ok
            );
            let text = String::from_utf8_lossy(std::slice::from_raw_parts(buffer.data, buffer.len))
                .into_owned();
            crate::abi::rise_buffer_free(buffer);
            assert_eq!(text, "100");

            let media = CString::new("C:\\film.mkv").expect("path");
            let (mut changed, mut has, mut ms) = (false, false, 0);
            assert_eq!(
                rise_settings_resume_update(
                    settings,
                    media.as_ptr(),
                    60_000,
                    3_600_000,
                    &mut changed
                ),
                RiseStatus::Ok
            );
            assert!(changed);
            assert_eq!(
                rise_settings_resume_get(settings, media.as_ptr(), &mut has, &mut ms),
                RiseStatus::Ok
            );
            assert!(has && ms == 60_000);
            assert_eq!(
                rise_settings_resume_clear(settings, std::ptr::null()),
                RiseStatus::Ok
            );
            rise_settings_close(settings);
        }
        let _ = std::fs::remove_dir_all(dir);
    }
}
