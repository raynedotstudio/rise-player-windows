//! Native extensions, for a shell that has a message system of its own. What an extension asks comes to
//! one callback, on any thread.

use std::ffi::{c_char, c_void, CString};
use std::path::Path;
use std::sync::Arc;

use rise_core::extensions::menu;
use rise_core::CoreError;
use rise_system::extension::{Asked, NativeExtension};

use crate::abi::{guard, handle_arg, opt_str_arg, str_arg, write_out, FfiError, RiseStatus};

/// An extension that was loaded. It is never released. May be used from any thread.
#[derive(Debug)]
pub struct RiseNativeExtension(Arc<NativeExtension>);

/// What an extension asks.
#[repr(i32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RiseExtensionAsked {
    /// An event for the player, with a `name` and perhaps `json`.
    Raise = 0,
    /// To be told of the event `name`.
    Subscribe = 1,
    /// It handles the request `name`.
    Handle = 2,
    /// The service `name`, to be answered with `rise_native_extension_reply` and the same `token`.
    Request = 3,
    /// `json` is `{title, command, glyph, shortcut: {key, ctrl, shift}}`; the last two can be null.
    AddMenuItem = 4,
    /// The answer to `rise_native_extension_invoke` with the same `token`.
    Complete = 5,
}

/// `name` and `json` can be null, and are only there during the call.
pub type RiseExtensionCallback = unsafe extern "C" fn(
    context: *mut c_void,
    asked: RiseExtensionAsked,
    name: *const c_char,
    json: *const c_char,
    token: u64,
);

struct Listener(RiseExtensionCallback, *mut c_void);

// SAFETY: The caller of `rise_native_extension_load` promises that both can be used on any thread.
unsafe impl Send for Listener {}
// SAFETY: As above.
unsafe impl Sync for Listener {}

impl Listener {
    fn tell(&self, asked: Asked) {
        use RiseExtensionAsked as Kind;
        let (kind, name, json, token) = match asked {
            Asked::Raise { name, payload } => (Kind::Raise, Some(name), payload, 0),
            Asked::Subscribe { name } => (Kind::Subscribe, Some(name), None, 0),
            Asked::Handle { name } => (Kind::Handle, Some(name), None, 0),
            Asked::Request {
                name,
                payload,
                token,
            } => (Kind::Request, Some(name), payload, token),
            Asked::AddMenuItem { item } => {
                let item = menu::item_of(&item).and_then(|i| serde_json::to_string(&i).ok());
                if item.is_none() {
                    return;
                }
                (Kind::AddMenuItem, None, item, 0)
            }
            Asked::Complete { token, result } => (Kind::Complete, None, result, token),
        };
        let text = |text: Option<String>| text.and_then(|text| CString::new(text).ok());
        let (name, json) = (text(name), text(json));
        let pointer =
            |text: &Option<CString>| text.as_ref().map_or(std::ptr::null(), |t| t.as_ptr());
        // SAFETY: The caller's promise. The texts outlive the call.
        unsafe { (self.0)(self.1, kind, pointer(&name), pointer(&json), token) };
    }
}

/// Loads the extension at `path`. It does nothing before `rise_native_extension_start`.
///
/// # Safety
/// The texts must be valid string arguments and `out` writable. `callback` and `context` must stay
/// usable, from any thread, for as long as the program runs.
#[no_mangle]
pub unsafe extern "C" fn rise_native_extension_load(
    path: *const c_char,
    data_folder: *const c_char,
    callback: RiseExtensionCallback,
    context: *mut c_void,
    out: *mut *mut RiseNativeExtension,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (path, folder) =
            unsafe { (str_arg(path, "path")?, str_arg(data_folder, "data_folder")?) };
        let listener = Listener(callback, context);
        let tell = move |asked| listener.tell(asked);
        let extension = NativeExtension::load(Path::new(path), Path::new(folder), tell)
            .map_err(CoreError::Refused)?;
        let extension = Box::new(RiseNativeExtension(extension));
        // SAFETY: caller contract.
        unsafe { write_out(out, Box::into_raw(extension), "out") }
    })
}

/// Creates the extension, which then says what it handles. Fails when it does not want to start.
///
/// # Safety
/// `extension` must be from `rise_native_extension_load`.
#[no_mangle]
pub unsafe extern "C" fn rise_native_extension_start(
    extension: *const RiseNativeExtension,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        if unsafe { handle_arg(extension, "extension") }?.0.start() {
            return Ok(());
        }
        let why = "The extension refused to start.".to_owned();
        Err(FfiError::from(CoreError::Refused(why)))
    })
}

/// Asks the extension something it handles. The callback gets the answer, with the same `token`.
///
/// # Safety
/// As `rise_native_extension_start`; `name` a valid string argument, and `json` one or null.
#[no_mangle]
pub unsafe extern "C" fn rise_native_extension_invoke(
    extension: *const RiseNativeExtension,
    name: *const c_char,
    json: *const c_char,
    token: u64,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (extension, name, json) = unsafe {
            (
                handle_arg(extension, "extension")?,
                str_arg(name, "name")?,
                opt_str_arg(json, "json")?,
            )
        };
        if extension.0.invoke(name, json, token) {
            return Ok(());
        }
        Err(FfiError::invalid("the extension has not started"))
    })
}

/// Tells the extension of an event it subscribed to.
///
/// # Safety
/// As `rise_native_extension_invoke`.
#[no_mangle]
pub unsafe extern "C" fn rise_native_extension_deliver(
    extension: *const RiseNativeExtension,
    name: *const c_char,
    json: *const c_char,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        unsafe {
            let extension = handle_arg(extension, "extension")?;
            extension
                .0
                .deliver(str_arg(name, "name")?, opt_str_arg(json, "json")?);
        }
        Ok(())
    })
}

/// Answers a service that the extension requested.
///
/// # Safety
/// As `rise_native_extension_invoke`.
#[no_mangle]
pub unsafe extern "C" fn rise_native_extension_reply(
    extension: *const RiseNativeExtension,
    token: u64,
    json: *const c_char,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        unsafe {
            let extension = handle_arg(extension, "extension")?;
            extension.0.reply(token, opt_str_arg(json, "json")?);
        }
        Ok(())
    })
}
