//! # rise-extension
//!
//! The SDK for native Rise Player extensions. A native extension is a shared library
//! (`.dll`, `.so`, `.dylib`) that every platform's player can load, unlike .NET extensions,
//! which only the Windows player runs. It has no views of its own: it handles named requests,
//! raises events, subscribes to player events, asks the player for services and adds menu items,
//! all with JSON payloads, the same message model as the .NET contract (`IExtensionHost`).
//!
//! The ABI is two C tables ([`RiseExtensionHost`] from the player, [`RiseExtensionApi`] from
//! the extension), described for C and C++ authors in `include/rise_extension.h`. Rust authors
//! implement [`Extension`] and call [`export_extension!`]:
//!
//! ```ignore
//! struct Hello(rise_extension::Host);
//!
//! impl rise_extension::Extension for Hello {
//!     fn create(host: rise_extension::Host) -> Option<Self> {
//!         host.handle("hello.greet");
//!         Some(Self(host))
//!     }
//!
//!     fn invoke(&self, _name: &str, _payload: Option<&str>, reply: rise_extension::Reply) {
//!         reply.send(Some("\"Hello!\""));
//!     }
//! }
//!
//! rise_extension::export_extension!(Hello);
//! ```

use std::ffi::{c_char, c_void, CStr, CString};
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::path::PathBuf;
use std::ptr;
use std::sync::atomic::{AtomicU64, Ordering};

/// The ABI version this SDK speaks. The player refuses an extension with any other version.
pub const RISE_EXTENSION_ABI_VERSION: u32 = 1;

/// The player's side of the ABI, given to `create`. Valid until `destroy` returns. Every function
/// may be called from any thread; string arguments are borrowed for the duration of the call.
#[repr(C)]
#[derive(Debug)]
pub struct RiseExtensionHost {
    /// `RISE_EXTENSION_ABI_VERSION` of the player.
    pub abi_version: u32,
    /// Passed back as the first argument of every function below.
    pub context: *mut c_void,
    /// UTF-8 path of a folder private to this extension, created by the player.
    pub data_folder: *const c_char,
    /// Sends the named event to the player. `payload_json` may be null.
    pub raise: Option<
        unsafe extern "C" fn(
            context: *mut c_void,
            name: *const c_char,
            payload_json: *const c_char,
        ),
    >,
    /// Subscribes to a player event (such as `player.currentMedia`); deliveries arrive through
    /// `RiseExtensionApi::on_event`.
    pub subscribe: Option<unsafe extern "C" fn(context: *mut c_void, name: *const c_char)>,
    /// Declares a request this extension handles; the player then sends it through `invoke`.
    pub handle: Option<unsafe extern "C" fn(context: *mut c_void, name: *const c_char)>,
    /// Asks the player for a service (such as `host.showNotice`). The answer arrives through
    /// `RiseExtensionApi::on_reply` with the same `token`, which the extension chooses.
    pub request: Option<
        unsafe extern "C" fn(
            context: *mut c_void,
            name: *const c_char,
            payload_json: *const c_char,
            token: u64,
        ),
    >,
    /// Adds an entry to the player's Extensions menu: JSON `{"title", "command", "glyph"?,
    /// "shortcut"?: {"key", "ctrl"?, "shift"?}}`. Activating it invokes `command`.
    pub add_menu_item: Option<unsafe extern "C" fn(context: *mut c_void, item_json: *const c_char)>,
    /// Answers an `invoke`. Call exactly once per token; `result_json` may be null.
    pub complete:
        Option<unsafe extern "C" fn(context: *mut c_void, token: u64, result_json: *const c_char)>,
}

/// The extension's side of the ABI, returned by `rise_extension_entry`.
#[repr(C)]
#[derive(Debug)]
pub struct RiseExtensionApi {
    /// `RISE_EXTENSION_ABI_VERSION` the extension was built against.
    pub abi_version: u32,
    /// Creates the extension. Returns null when it cannot start.
    pub create: Option<unsafe extern "C" fn(host: *const RiseExtensionHost) -> *mut c_void>,
    /// A request the extension declared with `handle`. Answer it with `host->complete(token)`,
    /// now or later, from any thread.
    pub invoke: Option<
        unsafe extern "C" fn(
            extension: *mut c_void,
            name: *const c_char,
            payload_json: *const c_char,
            token: u64,
        ),
    >,
    /// A player event the extension subscribed to.
    pub on_event: Option<
        unsafe extern "C" fn(
            extension: *mut c_void,
            name: *const c_char,
            payload_json: *const c_char,
        ),
    >,
    /// The answer to a `host->request`; `result_json` is null when the player has no answer.
    pub on_reply: Option<
        unsafe extern "C" fn(extension: *mut c_void, token: u64, result_json: *const c_char),
    >,
    /// Releases the extension. No other call follows.
    pub destroy: Option<unsafe extern "C" fn(extension: *mut c_void)>,
}

/// A native extension.
pub trait Extension: Send + Sync + Sized + 'static {
    /// Starts the extension: declare handlers, subscribe, add menu items. `None` refuses to load.
    fn create(host: Host) -> Option<Self>;

    /// A request declared with [`Host::handle`]. Answer through `reply`, now or from another
    /// thread later; a reply dropped unanswered sends no result.
    fn invoke(&self, name: &str, payload: Option<&str>, reply: Reply);

    /// A player event subscribed to with [`Host::subscribe`].
    fn on_event(&self, _name: &str, _payload: Option<&str>) {}

    /// The player's answer to [`Host::request`], under the token it returned.
    fn on_reply(&self, _token: u64, _result: Option<&str>) {}
}

/// The player, as seen by an extension. Cheap to copy and usable from any thread.
#[derive(Debug, Clone, Copy)]
pub struct Host {
    raw: *const RiseExtensionHost,
}

// SAFETY: the ABI requires the host table to stay valid until `destroy` and its functions to be
// callable from any thread, so sharing the pointer across threads is sound.
unsafe impl Send for Host {}
// SAFETY: as above; `Host` never mutates the table.
unsafe impl Sync for Host {}

static NEXT_TOKEN: AtomicU64 = AtomicU64::new(1);

impl Host {
    fn table(&self) -> &RiseExtensionHost {
        // SAFETY: `raw` came from `create`, and the player keeps the table alive until `destroy`.
        unsafe { &*self.raw }
    }

    /// Sends the named event to the player.
    pub fn raise(&self, name: &str, payload: Option<&str>) {
        let (Some(f), Some(name)) = (self.table().raise, c_string(name)) else {
            return;
        };
        let payload = payload.and_then(c_string);
        // SAFETY: valid NUL-terminated strings, borrowed for the call, and the host's context.
        unsafe {
            f(
                self.table().context,
                name.as_ptr(),
                opt_ptr(payload.as_ref()),
            );
        };
    }

    /// Subscribes to a player event; deliveries arrive in [`Extension::on_event`].
    pub fn subscribe(&self, name: &str) {
        self.call_with_name(self.table().subscribe, name);
    }

    /// Declares a request this extension handles; it arrives in [`Extension::invoke`].
    pub fn handle(&self, name: &str) {
        self.call_with_name(self.table().handle, name);
    }

    /// Asks the player for a service. Returns the token its answer will carry in
    /// [`Extension::on_reply`], or `None` when the request could not be sent.
    pub fn request(&self, name: &str, payload: Option<&str>) -> Option<u64> {
        let f = self.table().request?;
        let name = c_string(name)?;
        let payload = payload.and_then(c_string);
        let token = NEXT_TOKEN.fetch_add(1, Ordering::Relaxed);
        // SAFETY: valid NUL-terminated strings, borrowed for the call, and the host's context.
        unsafe {
            f(
                self.table().context,
                name.as_ptr(),
                opt_ptr(payload.as_ref()),
                token,
            );
        };
        Some(token)
    }

    /// Adds an entry to the player's Extensions menu; activating it invokes `item.command`.
    pub fn add_menu_item(&self, item: &MenuItem<'_>) {
        let (Some(f), Some(json)) = (self.table().add_menu_item, c_string(&item.to_json())) else {
            return;
        };
        // SAFETY: a valid NUL-terminated string, borrowed for the call, and the host's context.
        unsafe { f(self.table().context, json.as_ptr()) };
    }

    /// A folder private to this extension.
    pub fn data_folder(&self) -> PathBuf {
        let raw = self.table().data_folder;
        if raw.is_null() {
            return PathBuf::new();
        }
        // SAFETY: the player passes a NUL-terminated string that lives as long as the table.
        PathBuf::from(
            unsafe { CStr::from_ptr(raw) }
                .to_string_lossy()
                .into_owned(),
        )
    }

    fn call_with_name(
        &self,
        f: Option<unsafe extern "C" fn(*mut c_void, *const c_char)>,
        name: &str,
    ) {
        let (Some(f), Some(name)) = (f, c_string(name)) else {
            return;
        };
        // SAFETY: a valid NUL-terminated string, borrowed for the call, and the host's context.
        unsafe { f(self.table().context, name.as_ptr()) };
    }

    fn complete(&self, token: u64, result: Option<&str>) {
        let Some(f) = self.table().complete else {
            return;
        };
        let result = result.and_then(c_string);
        // SAFETY: a valid NUL-terminated string (or null), borrowed for the call.
        unsafe { f(self.table().context, token, opt_ptr(result.as_ref())) };
    }
}

/// The answer to one [`Extension::invoke`]. Sending it is optional: a reply dropped unsent
/// answers with no result, so the player never waits forever.
#[derive(Debug)]
pub struct Reply {
    host: Host,
    token: u64,
    sent: bool,
}

impl Reply {
    /// Answers with `result` (JSON), or with no result.
    pub fn send(mut self, result: Option<&str>) {
        self.sent = true;
        self.host.complete(self.token, result);
    }
}

impl Drop for Reply {
    fn drop(&mut self) {
        if !self.sent {
            self.host.complete(self.token, None);
        }
    }
}

/// An Extensions menu entry.
#[derive(Debug, Clone, Copy)]
pub struct MenuItem<'a> {
    pub title: &'a str,
    /// The request invoked when the entry is chosen; declare it with [`Host::handle`].
    pub command: &'a str,
    /// A Segoe Fluent Icons glyph as a hex code point, such as `"E8D6"`.
    pub glyph: Option<&'a str>,
    /// A key name such as `"I"` or `"F1"`, with Ctrl and Shift.
    pub shortcut: Option<(&'a str, bool, bool)>,
}

impl MenuItem<'_> {
    fn to_json(self) -> String {
        let mut json = format!(
            "{{\"title\":{},\"command\":{}",
            json_string(self.title),
            json_string(self.command)
        );
        if let Some(glyph) = self.glyph {
            json.push_str(&format!(",\"glyph\":{}", json_string(glyph)));
        }
        if let Some((key, ctrl, shift)) = self.shortcut {
            json.push_str(&format!(
                ",\"shortcut\":{{\"key\":{},\"ctrl\":{ctrl},\"shift\":{shift}}}",
                json_string(key)
            ));
        }
        json.push('}');
        json
    }
}

/// `text` as a JSON string literal.
pub fn json_string(text: &str) -> String {
    let mut out = String::with_capacity(text.len() + 2);
    out.push('"');
    for c in text.chars() {
        match c {
            '"' => out.push_str("\\\""),
            '\\' => out.push_str("\\\\"),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
            c if u32::from(c) < 0x20 => out.push_str(&format!("\\u{:04x}", u32::from(c))),
            c => out.push(c),
        }
    }
    out.push('"');
    out
}

fn c_string(text: &str) -> Option<CString> {
    CString::new(text).ok()
}

fn opt_ptr(text: Option<&CString>) -> *const c_char {
    text.map_or(ptr::null(), |t| t.as_ptr())
}

/// # Safety
/// `raw` must be null or a NUL-terminated string valid for `'a`.
unsafe fn borrowed<'a>(raw: *const c_char) -> Option<&'a str> {
    if raw.is_null() {
        return None;
    }
    // SAFETY: caller contract.
    unsafe { CStr::from_ptr(raw) }.to_str().ok()
}

/// The `extern "C"` shims behind [`export_extension!`]. Not for direct use.
#[doc(hidden)]
pub mod __export {
    use super::*;

    struct Instance<E> {
        host: Host,
        extension: E,
    }

    /// # Safety
    /// `extension` must come from `create::<E>` and not be destroyed.
    unsafe fn instance<'a, E>(extension: *mut c_void) -> Option<&'a Instance<E>> {
        // SAFETY: caller contract.
        unsafe { extension.cast::<Instance<E>>().as_ref() }
    }

    /// # Safety
    /// `host` must be null or a table valid until `destroy`.
    pub unsafe extern "C" fn create<E: Extension>(host: *const RiseExtensionHost) -> *mut c_void {
        // SAFETY: caller contract.
        let Some(table) = (unsafe { host.as_ref() }) else {
            return ptr::null_mut();
        };
        if table.abi_version != RISE_EXTENSION_ABI_VERSION {
            return ptr::null_mut();
        }
        let host = Host { raw: host };
        catch_unwind(AssertUnwindSafe(|| E::create(host)))
            .ok()
            .flatten()
            .map_or(ptr::null_mut(), |extension| {
                Box::into_raw(Box::new(Instance { host, extension })).cast()
            })
    }

    /// # Safety
    /// `extension` from `create::<E>`; strings null or valid for the call.
    pub unsafe extern "C" fn invoke<E: Extension>(
        extension: *mut c_void,
        name: *const c_char,
        payload: *const c_char,
        token: u64,
    ) {
        // SAFETY: caller contract.
        let Some(instance) = (unsafe { instance::<E>(extension) }) else {
            return;
        };
        let reply = Reply {
            host: instance.host,
            token,
            sent: false,
        };
        // SAFETY: caller contract.
        let (name, payload) = unsafe { (borrowed(name), borrowed(payload)) };
        let Some(name) = name else {
            reply.send(None);
            return;
        };
        // A panic drops the reply during unwinding, which still answers the player.
        let _ = catch_unwind(AssertUnwindSafe(|| {
            instance.extension.invoke(name, payload, reply);
        }));
    }

    /// # Safety
    /// `extension` from `create::<E>`; strings null or valid for the call.
    pub unsafe extern "C" fn on_event<E: Extension>(
        extension: *mut c_void,
        name: *const c_char,
        payload: *const c_char,
    ) {
        // SAFETY: caller contract.
        let (Some(instance), Some(name)) = (unsafe { instance::<E>(extension) }, unsafe {
            borrowed(name)
        }) else {
            return;
        };
        // SAFETY: caller contract.
        let payload = unsafe { borrowed(payload) };
        let _ = catch_unwind(AssertUnwindSafe(|| {
            instance.extension.on_event(name, payload);
        }));
    }

    /// # Safety
    /// `extension` from `create::<E>`; `result` null or valid for the call.
    pub unsafe extern "C" fn on_reply<E: Extension>(
        extension: *mut c_void,
        token: u64,
        result: *const c_char,
    ) {
        // SAFETY: caller contract.
        let Some(instance) = (unsafe { instance::<E>(extension) }) else {
            return;
        };
        // SAFETY: caller contract.
        let result = unsafe { borrowed(result) };
        let _ = catch_unwind(AssertUnwindSafe(|| {
            instance.extension.on_reply(token, result);
        }));
    }

    /// # Safety
    /// `extension` null or from `create::<E>`, not used again.
    pub unsafe extern "C" fn destroy<E: Extension>(extension: *mut c_void) {
        if !extension.is_null() {
            // SAFETY: caller contract: the pointer came from `Box::into_raw` in `create`.
            let instance = unsafe { Box::from_raw(extension.cast::<Instance<E>>()) };
            let _ = catch_unwind(AssertUnwindSafe(|| drop(instance)));
        }
    }

    /// The table `rise_extension_entry` returns for `E`.
    pub const fn api<E: Extension>() -> RiseExtensionApi {
        RiseExtensionApi {
            abi_version: RISE_EXTENSION_ABI_VERSION,
            create: Some(create::<E>),
            invoke: Some(invoke::<E>),
            on_event: Some(on_event::<E>),
            on_reply: Some(on_reply::<E>),
            destroy: Some(destroy::<E>),
        }
    }
}

/// Exports `rise_extension_entry` for an [`Extension`] type. Use once, in a `cdylib` crate.
#[macro_export]
macro_rules! export_extension {
    ($extension:ty) => {
        /// The native extension entry point the player looks up.
        #[no_mangle]
        pub extern "C" fn rise_extension_entry() -> *const $crate::RiseExtensionApi {
            static API: $crate::RiseExtensionApi = $crate::__export::api::<$extension>();
            &API
        }
    };
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn menu_items_and_strings_are_json() {
        let item = MenuItem {
            title: "Say \"hi\"",
            command: "hello.greet",
            glyph: Some("E8D6"),
            shortcut: Some(("H", true, false)),
        };
        assert_eq!(
            item.to_json(),
            r#"{"title":"Say \"hi\"","command":"hello.greet","glyph":"E8D6","shortcut":{"key":"H","ctrl":true,"shift":false}}"#
        );
        assert_eq!(json_string("a\\b\n\u{1}"), r#""a\\b\n\u0001""#);
    }
}
