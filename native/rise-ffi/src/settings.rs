//! Persistent settings.
//!
//! A `RiseSettings` is one settings file. Values cross as JSON: reads apply each key's default
//! and rules, writes are validated and saved atomically. Thread-safe.

use std::collections::BTreeMap;
use std::ffi::c_char;
use std::path::Path;
use std::sync::Mutex;

use rise_core::playback::taste::{NamedSong, Suggestions};
use rise_core::playback::{RecentItem, ResumeStart};
use rise_core::settings::shortcuts::Shortcuts;
use rise_core::settings::{searches, views, Opened, Store};
use serde_json::Value;

use crate::abi::{
    guard, handle_arg, json_arg, json_buffer, lock, opt_str_arg, str_arg, write_out, FfiError,
    FfiResult, RiseBuffer, RiseStatus,
};
use crate::call::Args;

/// An open settings file. Opaque to callers.
#[derive(Debug)]
pub struct RiseSettings(pub(crate) Mutex<Store>);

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

/// How a freshly opened file returns to where it was left.
#[repr(i32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RiseResumeStart {
    /// Start from the beginning.
    FromStart = 0,
    /// Seek to the position once the file reports itself seekable.
    Seek = 1,
    /// Offer the position to the user.
    Offer = 2,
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

/// Writes how `path` returns to where it was left, now that it is open, with the position to seek to
/// or offer (0 for `FromStart`).
///
/// # Safety
/// `settings` must be a live handle; `path` a valid string argument; both out pointers writable.
#[no_mangle]
pub unsafe extern "C" fn rise_settings_resume_start(
    settings: *const RiseSettings,
    path: *const c_char,
    out_kind: *mut RiseResumeStart,
    out_ms: *mut i64,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let path = unsafe { str_arg(path, "path") }?;
        // SAFETY: caller contract.
        let start = unsafe { with_store(settings, |s| Ok(s.resume_start(path))) }?;
        let (kind, ms) = match start {
            ResumeStart::FromStart => (RiseResumeStart::FromStart, 0),
            ResumeStart::Seek(ms) => (RiseResumeStart::Seek, ms),
            ResumeStart::Offer(ms) => (RiseResumeStart::Offer, ms),
        };
        // SAFETY: caller contract.
        unsafe {
            write_out(out_kind, kind, "out_kind")?;
            write_out(out_ms, ms, "out_ms")
        }
    })
}

/// Applies a playback tick to `path`'s resume position: positions near the start or end are
/// forgotten, small moves are not written, and only the newest 200 files are kept. Streams and discs
/// are ignored, and so is everything while the listener does not want positions kept. Writes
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

/// Writes what was played lately as a JSON array of `{path, title, artist, album, isVideo}`, newest
/// first. It is empty while the listener does not want it shown.
///
/// # Safety
/// `settings` must be a live handle; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_settings_recent(
    settings: *const RiseSettings,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let list = unsafe { with_store(settings, |s| Ok(s.recent())) }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, json_buffer(&list)?, "out") }
    })
}

/// Gives something that was played lately the details of `item_json` (as for
/// `rise_settings_recent_record`), without moving it. Ignored for anything not in the list.
///
/// # Safety
/// `settings` must be a live handle; `item_json` a valid string argument.
#[no_mangle]
pub unsafe extern "C" fn rise_settings_recent_update(
    settings: *const RiseSettings,
    item_json: *const c_char,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let item = unsafe { json_arg::<RecentItem>(item_json, "item_json") }?;
        // SAFETY: caller contract.
        unsafe { with_store(settings, |s| Ok(s.recent_update(item)?)) }
    })
}

/// Puts `item_json` (`{path, title, artist?, album?, isVideo?}`) first among what was played
/// lately. A blank title becomes the file's name. Streams and discs are ignored, and so is
/// everything while the listener does not want it kept.
///
/// # Safety
/// `settings` must be a live handle; `item_json` a valid string argument.
#[no_mangle]
pub unsafe extern "C" fn rise_settings_recent_record(
    settings: *const RiseSettings,
    item_json: *const c_char,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let item = unsafe { json_arg::<RecentItem>(item_json, "item_json") }?;
        // SAFETY: caller contract.
        unsafe { with_store(settings, |s| Ok(s.recent_record(item)?)) }
    })
}

/// Forgets that `path` was played, or everything that was when it is null.
///
/// # Safety
/// `settings` must be a live handle; `path` null or a valid string argument.
#[no_mangle]
pub unsafe extern "C" fn rise_settings_recent_clear(
    settings: *const RiseSettings,
    path: *const c_char,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let path = unsafe { opt_str_arg(path, "path") }?;
        // SAFETY: caller contract.
        unsafe { with_store(settings, |s| Ok(s.recent_clear(path)?)) }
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
            let (mut changed, mut kind, mut ms) = (false, RiseResumeStart::FromStart, 0);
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
                rise_settings_resume_start(settings, media.as_ptr(), &mut kind, &mut ms),
                RiseStatus::Ok
            );
            assert_eq!((kind, ms), (RiseResumeStart::Offer, 60_000));
            assert_eq!(
                rise_settings_resume_clear(settings, std::ptr::null()),
                RiseStatus::Ok
            );
            let item = CString::new(r#"{"path":"C:\\film.mkv","title":""}"#).expect("json");
            assert_eq!(
                rise_settings_recent_record(settings, item.as_ptr()),
                RiseStatus::Ok
            );
            let mut recent = RiseBuffer::empty();
            assert_eq!(rise_settings_recent(settings, &mut recent), RiseStatus::Ok);
            let items: Value =
                serde_json::from_slice(std::slice::from_raw_parts(recent.data, recent.len))
                    .expect("json");
            crate::abi::rise_buffer_free(recent);
            assert_eq!(items[0]["title"], "film");
            assert_eq!(items[0]["isVideo"], false);
            assert_eq!(
                rise_settings_recent_clear(settings, media.as_ptr()),
                RiseStatus::Ok
            );
            rise_settings_close(settings);
        }
        let _ = std::fs::remove_dir_all(dir);
    }
}

/// Answers for what the settings hold in a form of its own: calls the function named `method` with
/// the members of the JSON object `args`, and writes its result as JSON.
///
/// # Safety
/// `settings` must be a live handle; `method` and `args` valid string arguments; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_settings_call(
    settings: *const RiseSettings,
    method: *const c_char,
    args: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (settings, method, a) = unsafe {
            (
                handle_arg(settings, "settings")?,
                str_arg(method, "method")?,
                Args(json_arg(args, "args")?),
            )
        };
        let suggestions = Suggestions::new(&settings.0);
        let shortcuts = Shortcuts::new(&settings.0);
        let text = |name: &str| a.get::<String>(name);
        let songs = || a.get::<Vec<NamedSong>>("songs");
        let answer = match method {
            // Which songs may be suggested: `normally`, `less` or `never`. Null when they differ.
            "suggestions.saidOf" => json_buffer(&suggestions.said_of(&songs()?)),
            "suggestions.set" => json_buffer(&suggestions.set(&songs()?, a.get("suggest")?)?),
            "suggestions.count" => json_buffer(&suggestions.count()),
            "suggestions.clear" => json_buffer(&suggestions.clear()?),
            // For `similar` and `recommend`. The songs are the favourites.
            "suggestions.taste" => json_buffer(&suggestions.taste(&songs()?)),
            // Every action with its keys: `[{id, group, keys, isChanged}]`.
            "shortcuts.all" => json_buffer(&shortcuts.all()),
            // Whether a key can be given to an action, and which has it now: `{isUsable, owner}`.
            "shortcuts.useOf" => json_buffer(&shortcuts.use_of(&text("key")?)),
            "shortcuts.give" => {
                let instead_of = a.get::<Option<String>>("insteadOf")?;
                let (id, key) = (text("id")?, text("key")?);
                json_buffer(&shortcuts.give(&id, &key, instead_of.as_deref())?)
            }
            "shortcuts.take" => json_buffer(&shortcuts.take(&text("id")?, &text("key")?)?),
            "shortcuts.undo" => json_buffer(&shortcuts.undo()?),
            "shortcuts.isCustom" => json_buffer(&shortcuts.is_custom()),
            "shortcuts.useCustom" => json_buffer(&shortcuts.use_custom(a.get("isCustom")?)?),
            "shortcuts.resetAll" => json_buffer(&shortcuts.reset_all()?),
            "shortcuts.reset" => json_buffer(&shortcuts.reset(&text("id")?)?),
            // What was searched for lately, newest first. Without a `search`, all are forgotten.
            "searches.recent" => json_buffer(&searches::recent(&settings.0)),
            "searches.record" => json_buffer(&searches::record(&settings.0, &text("search")?)?),
            "searches.forget" => {
                let search = a.get::<Option<String>>("search")?;
                json_buffer(&searches::forget(&settings.0, search.as_deref())?)
            }
            // How a page of the library was last shown; null when that is not known.
            "views.chosen" => json_buffer(&views::chosen(&settings.0, &text("name")?)),
            "views.choose" => json_buffer(&views::choose(
                &settings.0,
                &text("name")?,
                &text("value")?,
            )?),
            _ => Err(FfiError::invalid(format!(
                "settings have no method `{method}`"
            ))),
        }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, answer, "out") }
    })
}

#[cfg(test)]
mod name_tests {
    use std::fmt::Write as _;
    use std::path::Path;

    use rise_core::settings::spec;

    /// The Windows app's own names for the settings. To write them again after a change, run the
    /// tests with `RISE_UPDATE_NAMES` set.
    #[test]
    fn the_names_the_windows_app_has_are_these() {
        let file = Path::new(env!("CARGO_MANIFEST_DIR"))
            .join("../../libraries/Rise.Library/Native/SettingKey.g.cs");
        let mut names = String::from(
            "// <auto-generated>From native/rise-core/src/settings/spec.rs, by a test in native/rise-ffi/src/settings.rs.</auto-generated>\n\
             namespace Rise.Library.Native;\n\n\
             /// <summary>The name of every known setting.</summary>\n\
             public static class SettingKey\n{\n",
        );
        for key in spec::keys() {
            let name = key.replace('.', "");
            writeln!(names, "    public const string {name} = \"{key}\";").expect("text");
        }
        names.push_str("}\n");
        if std::env::var_os("RISE_UPDATE_NAMES").is_some() {
            std::fs::write(&file, &names).expect("written");
        }
        let now = std::fs::read_to_string(&file).expect("the names");
        assert_eq!(now.replace("\r\n", "\n"), names);
    }
}
