//! The visualiser as a whole. It hears what the app plays, whichever player that comes from, and
//! draws it on a surface that the app puts on its page. All of it runs on a thread of its own, and
//! nothing runs while nothing is seen or played.

mod listen;
#[cfg(not(windows))]
#[path = "none.rs"]
mod sys;
#[cfg(windows)]
#[path = "windows.rs"]
mod sys;

use std::ffi::c_void;
use std::sync::{Arc, Condvar, Mutex, MutexGuard, PoisonError};
use std::thread::JoinHandle;

use serde::Deserialize;

/// What to change. What is absent stays.
#[derive(Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Changes {
    /// Which effect to draw. `Custom` is the imported preset.
    pub effect: Option<String>,
    /// Leaves the background clear, so that what is behind it shows.
    pub transparent_background: Option<bool>,
    /// Draws in the palette rather than in the colours of the effect.
    pub use_palette: Option<bool>,
    /// The colours as `0xRRGGBB`.
    pub palette: Option<Vec<u32>>,
    /// The file of the imported preset. None when empty.
    pub preset: Option<String>,
    /// Reads the preset again, for when its file has changed.
    pub reload: bool,
    /// How many milliseconds it takes to come back once something plays.
    pub fade_in: Option<u32>,
    /// How many milliseconds it takes to fade away once nothing plays.
    pub fade_out: Option<u32>,
    /// Which song plays. Only whether it is another one matters.
    pub song: Option<String>,
    pub is_playing: Option<bool>,
    /// Whether it can be seen.
    pub is_shown: Option<bool>,
}

/// The size of the surface on the page.
#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct Size {
    pub width: f32,
    pub height: f32,
    /// How many of the screen's pixels are in one of the page's.
    pub scale: f32,
}

#[derive(Debug, Default)]
struct Orders {
    changes: Vec<Changes>,
    size: Option<Size>,
    is_over: bool,
}

#[derive(Debug, Default)]
struct Desk {
    orders: Mutex<Orders>,
    has_orders: Condvar,
    frames: std::sync::atomic::AtomicU64,
}

impl Desk {
    fn orders(&self) -> MutexGuard<'_, Orders> {
        self.orders.lock().unwrap_or_else(PoisonError::into_inner)
    }
}

/// The visualiser, for as long as it lives.
#[derive(Debug)]
pub struct Visual {
    desk: Arc<Desk>,
    surface: sys::Surface,
    thread: Option<JoinHandle<()>>,
}

impl Visual {
    /// Gets ready to draw, which takes a moment. Nothing is drawn before it is told to be shown.
    pub fn open() -> Result<Self, String> {
        let surface = sys::Surface::open()?;
        let desk = Arc::new(Desk::default());
        let stage = surface.stage();
        let thread = std::thread::Builder::new()
            .name("Rise visualiser".into())
            .spawn({
                let desk = Arc::clone(&desk);
                move || sys::perform(stage, &desk)
            })
            .map_err(|error| error.to_string())?;
        Ok(Self {
            desk,
            surface,
            thread: Some(thread),
        })
    }

    /// What the page shows: on Windows an `IDXGISwapChain1`, which stays the visualiser's.
    pub fn surface(&self) -> *mut c_void {
        self.surface.address()
    }

    pub fn change(&self, changes: Changes) {
        self.desk.orders().changes.push(changes);
        self.desk.has_orders.notify_one();
    }

    pub fn resize(&self, size: Size) {
        self.desk.orders().size = Some(size);
        self.desk.has_orders.notify_one();
    }

    /// How many pictures have been shown.
    pub fn frames(&self) -> u64 {
        self.desk.frames.load(std::sync::atomic::Ordering::Relaxed)
    }
}

impl Drop for Visual {
    fn drop(&mut self) {
        self.desk.orders().is_over = true;
        self.desk.has_orders.notify_one();
        if let Some(thread) = self.thread.take() {
            let _ = thread.join();
        }
    }
}
