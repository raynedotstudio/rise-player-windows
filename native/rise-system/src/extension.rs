//! Runs a native extension: a library that exports `rise_extension_entry`, as `rise-extension`
//! describes it. This is the player's side of those tables. What passes through is JSON as text.

use std::ffi::{c_char, c_void, CStr, CString};
use std::fmt;
use std::path::Path;
use std::sync::{Arc, OnceLock};

use libloading::Library;
use rise_extension::{RiseExtensionApi, RiseExtensionHost, RISE_EXTENSION_ABI_VERSION};

const ENTRY: &[u8] = b"rise_extension_entry\0";

type Entry = unsafe extern "C" fn() -> *const RiseExtensionApi;

/// What an extension asks of the player. It can come on any thread.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Asked {
    Raise {
        name: String,
        payload: Option<String>,
    },
    Subscribe {
        name: String,
    },
    Handle {
        name: String,
    },
    /// To be answered with [`NativeExtension::reply`] and the same `token`.
    Request {
        name: String,
        payload: Option<String>,
        token: u64,
    },
    AddMenuItem {
        item: String,
    },
    /// The answer to what [`NativeExtension::invoke`] gave the same `token`.
    Complete {
        token: u64,
        result: Option<String>,
    },
}

type Listener = Box<dyn Fn(Asked) + Send + Sync>;

/// An extension that was loaded. Its code stays in memory for as long as the app runs, as threads of
/// its own can be anywhere in it.
pub struct NativeExtension {
    api: &'static RiseExtensionApi,
    host: Box<RiseExtensionHost>,
    /// What the context of `host` points at.
    _listener: Box<Listener>,
    instance: OnceLock<Instance>,
    _data_folder: CString,
}

struct Instance(*mut c_void);

// SAFETY: The tables say that every function can be called on any thread. The pointers in here are only
// passed on, and what they are of lives as long as the extension.
unsafe impl Send for NativeExtension {}
// SAFETY: As above.
unsafe impl Sync for NativeExtension {}

impl fmt::Debug for NativeExtension {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.debug_struct("NativeExtension").finish_non_exhaustive()
    }
}

impl NativeExtension {
    /// Loads the library at `path`. Nothing of the extension runs before [`Self::start`], but for what
    /// the system does with any library.
    pub fn load(
        path: &Path,
        data_folder: &Path,
        listener: impl Fn(Asked) + Send + Sync + 'static,
    ) -> Result<Arc<Self>, String> {
        // SAFETY: The listener chose to install it; its package was checked.
        let library = unsafe { Library::new(path) }.map_err(|error| error.to_string())?;
        // SAFETY: This is the type the entry point has in `rise_extension.h`.
        let entry = unsafe { library.get::<Entry>(ENTRY) }.map(|entry| *entry);
        let entry = entry.map_err(|_| "The extension has no entry point.".to_owned())?;
        std::mem::forget(library);
        // SAFETY: As above. The table it gives is a constant of the library, which stays.
        let api = unsafe { entry().as_ref() };
        Self::with(api, data_folder, listener)
    }

    fn with(
        api: Option<&'static RiseExtensionApi>,
        data_folder: &Path,
        listener: impl Fn(Asked) + Send + Sync + 'static,
    ) -> Result<Arc<Self>, String> {
        let version = api.map_or(0, |api| api.abi_version);
        let api = api.filter(|_| version == RISE_EXTENSION_ABI_VERSION);
        let api = api.ok_or_else(|| {
            format!(
                "The extension was built for native extension ABI {version}; this app supports \
                 {RISE_EXTENSION_ABI_VERSION}."
            )
        })?;
        let is_whole = api.create.is_some()
            && api.invoke.is_some()
            && api.on_event.is_some()
            && api.on_reply.is_some()
            && api.destroy.is_some();
        if !is_whole {
            return Err("The extension's entry table is incomplete.".to_owned());
        }
        let data_folder = CString::new(data_folder.to_string_lossy().as_bytes())
            .map_err(|_| "The extension's folder has no usable name.".to_owned())?;
        // Boxed twice, so that a thin pointer to it can be the context.
        let listener: Box<Listener> = Box::new(Box::new(listener));
        let host = Box::new(RiseExtensionHost {
            abi_version: RISE_EXTENSION_ABI_VERSION,
            context: std::ptr::from_ref::<Listener>(&listener).cast_mut().cast(),
            data_folder: data_folder.as_ptr(),
            raise: Some(on_raise),
            subscribe: Some(on_subscribe),
            handle: Some(on_handle),
            request: Some(on_request),
            add_menu_item: Some(on_add_menu_item),
            complete: Some(on_complete),
        });
        Ok(Arc::new(Self {
            api,
            host,
            _listener: listener,
            instance: OnceLock::new(),
            _data_folder: data_folder,
        }))
    }

    /// Creates the extension, which then says what it handles. False when it does not want to start.
    pub fn start(self: &Arc<Self>) -> bool {
        let Some(create) = self.api.create.filter(|_| self.instance.get().is_none()) else {
            return false;
        };
        // SAFETY: The table lives as long as the extension, which is kept below.
        let instance = unsafe { create(&*self.host) };
        // Its threads may use the table from now on, also after a refusal.
        std::mem::forget(Arc::clone(self));
        !instance.is_null() && self.instance.set(Instance(instance)).is_ok()
    }

    /// Asks the extension something that it said it handles. The answer comes to the listener with the
    /// same `token`, perhaps before this returns. False when the extension could not be asked.
    pub fn invoke(&self, name: &str, payload: Option<&str>, token: u64) -> bool {
        let (Some(instance), Some(invoke)) = (self.instance.get(), self.api.invoke) else {
            return false;
        };
        let (Ok(name), payload) = (CString::new(name), text(payload)) else {
            return false;
        };
        // SAFETY: The instance is the extension's own, and the texts outlive the call.
        unsafe { invoke(instance.0, name.as_ptr(), pointer(payload.as_ref()), token) };
        true
    }

    /// Tells the extension of an event that it subscribed to.
    pub fn deliver(&self, name: &str, payload: Option<&str>) {
        let (Some(instance), Some(on_event)) = (self.instance.get(), self.api.on_event) else {
            return;
        };
        if let Ok(name) = CString::new(name) {
            let payload = text(payload);
            // SAFETY: As in `invoke`.
            unsafe { on_event(instance.0, name.as_ptr(), pointer(payload.as_ref())) };
        }
    }

    /// Answers what the extension requested.
    pub fn reply(&self, token: u64, result: Option<&str>) {
        if let (Some(instance), Some(on_reply)) = (self.instance.get(), self.api.on_reply) {
            let result = text(result);
            // SAFETY: As in `invoke`.
            unsafe { on_reply(instance.0, token, pointer(result.as_ref())) };
        }
    }
}

/// JSON has no zeros in it.
fn text(json: Option<&str>) -> Option<CString> {
    json.and_then(|json| CString::new(json).ok())
}

fn pointer(text: Option<&CString>) -> *const c_char {
    text.map_or(std::ptr::null(), |text| text.as_ptr())
}

/// # Safety
/// `text` must be null or a text that lives through the call.
unsafe fn read(text: *const c_char) -> Option<String> {
    // SAFETY: caller contract.
    (!text.is_null()).then(|| {
        unsafe { CStr::from_ptr(text) }
            .to_string_lossy()
            .into_owned()
    })
}

/// # Safety
/// `context` must be null or the one of the host's table.
unsafe fn tell(context: *mut c_void, asked: Asked) {
    // SAFETY: caller contract.
    if let Some(listener) = unsafe { context.cast::<Listener>().as_ref() } {
        // A panic must not go on into the extension's code.
        let _ = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| listener(asked)));
    }
}

unsafe extern "C" fn on_raise(context: *mut c_void, name: *const c_char, payload: *const c_char) {
    // SAFETY: The table's contract.
    unsafe {
        let name = read(name).unwrap_or_default();
        let payload = read(payload);
        tell(context, Asked::Raise { name, payload });
    }
}

unsafe extern "C" fn on_subscribe(context: *mut c_void, name: *const c_char) {
    // SAFETY: The table's contract.
    unsafe {
        let name = read(name).unwrap_or_default();
        tell(context, Asked::Subscribe { name });
    }
}

unsafe extern "C" fn on_handle(context: *mut c_void, name: *const c_char) {
    // SAFETY: The table's contract.
    unsafe {
        let name = read(name).unwrap_or_default();
        tell(context, Asked::Handle { name });
    }
}

unsafe extern "C" fn on_request(
    context: *mut c_void,
    name: *const c_char,
    payload: *const c_char,
    token: u64,
) {
    // SAFETY: The table's contract.
    unsafe {
        let asked = Asked::Request {
            name: read(name).unwrap_or_default(),
            payload: read(payload),
            token,
        };
        tell(context, asked);
    }
}

unsafe extern "C" fn on_add_menu_item(context: *mut c_void, item: *const c_char) {
    // SAFETY: The table's contract.
    unsafe {
        if let Some(item) = read(item) {
            tell(context, Asked::AddMenuItem { item });
        }
    }
}

unsafe extern "C" fn on_complete(context: *mut c_void, token: u64, result: *const c_char) {
    // SAFETY: The table's contract.
    unsafe {
        let result = read(result);
        tell(context, Asked::Complete { token, result });
    }
}

#[cfg(test)]
mod tests {
    use std::ptr;
    use std::sync::Mutex;

    use super::*;

    /// An extension that handles one request, by giving back what it was sent, and one event, by
    /// raising another.
    struct Echo(rise_extension::Host);

    impl rise_extension::Extension for Echo {
        fn create(host: rise_extension::Host) -> Option<Self> {
            host.handle("echo.say");
            host.subscribe("player.changed");
            host.request("host.name", None);
            Some(Self(host))
        }

        fn invoke(&self, name: &str, payload: Option<&str>, reply: rise_extension::Reply) {
            if name == "echo.say" {
                reply.send(payload);
            }
        }

        fn on_event(&self, _name: &str, payload: Option<&str>) {
            self.0.raise("echo.heard", payload);
        }

        fn on_reply(&self, _token: u64, result: Option<&str>) {
            self.0.raise("echo.named", result);
        }
    }

    mod library {
        rise_extension::export_extension!(super::Echo);

        pub fn table() -> *const rise_extension::RiseExtensionApi {
            rise_extension_entry()
        }
    }

    fn text(text: &str) -> String {
        text.to_owned()
    }

    #[test]
    fn an_extension_and_the_player_talk() {
        let heard = Arc::new(Mutex::new(Vec::new()));
        let own = Arc::clone(&heard);
        let take = || std::mem::take(&mut *heard.lock().expect("lock"));
        // SAFETY: The table is a constant.
        let api = unsafe { library::table().as_ref() };
        let listener = move |asked| own.lock().expect("lock").push(asked);
        let extension = NativeExtension::with(api, Path::new("data"), listener).expect("loaded");
        assert!(!extension.invoke("echo.say", None, 1), "it has not started");

        assert!(extension.start() && !extension.start());
        let said = take();
        let (name, payload) = (text("host.name"), None);
        let Some(Asked::Request { token, .. }) = said.last().cloned() else {
            panic!("it asks for a name: {said:?}");
        };
        let expected = [
            Asked::Handle {
                name: text("echo.say"),
            },
            Asked::Subscribe {
                name: text("player.changed"),
            },
            Asked::Request {
                name,
                payload,
                token,
            },
        ];
        assert_eq!(said, expected);

        assert!(extension.invoke("echo.say", Some("\"é\""), 7));
        assert!(extension.invoke("other", None, 8));
        let answers = [(7, Some(text("\"é\""))), (8, None)];
        assert_eq!(
            take(),
            answers.map(|(token, result)| Asked::Complete { token, result })
        );
        extension.deliver("player.changed", Some("{}"));
        extension.reply(token, Some("\"Rise\""));
        let raised = [("echo.heard", "{}"), ("echo.named", "\"Rise\"")];
        assert_eq!(
            take(),
            raised.map(|(name, payload)| Asked::Raise {
                name: text(name),
                payload: Some(text(payload)),
            })
        );
    }

    #[test]
    fn what_is_no_extension_for_this_player_is_refused() {
        let load = |api: Option<RiseExtensionApi>| {
            let api = api.map(|api| &*Box::leak(Box::new(api)));
            NativeExtension::with(api, Path::new("data"), |_| ()).expect_err("refused")
        };
        let empty = |abi_version| RiseExtensionApi {
            abi_version,
            create: None,
            invoke: None,
            on_event: None,
            on_reply: None,
            destroy: None,
        };
        assert!(load(None).contains("ABI 0"));
        assert!(load(Some(empty(9))).contains("ABI 9"));
        assert!(load(Some(empty(RISE_EXTENSION_ABI_VERSION))).contains("incomplete"));
        assert!(NativeExtension::load(Path::new("no such file"), Path::new(""), |_| ()).is_err());
        // SAFETY: Null is what a listener that is not there looks like.
        unsafe { on_raise(ptr::null_mut(), ptr::null(), ptr::null()) };
    }
}
