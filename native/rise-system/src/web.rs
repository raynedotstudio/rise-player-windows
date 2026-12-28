//! The web views that the streaming services' own players run in, out of sight. The browser
//! streams and decrypts the sound with the system's licensed DRM module. What is done in them is
//! decided in `rise-core`; this only opens the views and passes on what their pages say.

use std::path::Path;
use std::sync::Arc;

use rise_core::streaming::client::Order;
use rise_core::streaming::model::Provider;
use serde_json::Value;

#[cfg(target_os = "macos")]
#[path = "web/macos.rs"]
mod sys;
#[cfg(not(any(windows, target_os = "macos")))]
#[path = "web/none.rs"]
mod sys;
#[cfg(windows)]
#[path = "web/windows.rs"]
mod sys;

/// Whether the services' players can run here. Linux's system web view has no DRM module.
pub const IS_SUPPORTED: bool = cfg!(any(windows, target_os = "macos"));

/// What happened in a view.
#[derive(Debug, Clone, PartialEq)]
pub enum Happened {
    /// A page has loaded, and the view is at `url`.
    Loaded { url: String },
    /// The page broke down or could not be loaded.
    Lost { why: String },
    /// The page at `source` posted `message`.
    Said { source: String, message: Value },
    /// Something for the log.
    Noted { line: String },
}

/// Told what happens, on the thread of the views, which it must not hold up.
pub type Listener = Arc<dyn Fn(Provider, Happened) + Send + Sync>;
/// Told that an order is done, or why it is not.
pub type Done = Box<dyn FnOnce(Result<(), String>) + Send>;

/// The views of the services' players, one for each.
#[derive(Debug)]
pub struct Browser(sys::Views);

impl Browser {
    /// `folder` is where the browser keeps its cookies, with which the listener is signed in. No
    /// view is opened until it is ordered.
    pub fn new(folder: &Path, listener: Listener) -> Self {
        Self(sys::Views::new(folder.to_owned(), listener))
    }

    /// Has an order carried out later, on another thread, after those given before it.
    pub fn order(&self, provider: Provider, order: Order, done: Done) {
        self.0.order(provider, order, done);
    }
}

/// What a browser that shares the folder of [`Browser::new`] has to be started with. `WebView2`
/// refuses a second one with other arguments.
pub fn arguments() -> &'static str {
    sys::ARGUMENTS
}

/// The browser's processes that memory can be taken back from.
#[cfg(windows)]
pub(crate) fn processes() -> Vec<u32> {
    sys::processes()
}
