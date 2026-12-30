//! The visualiser as a whole. It hears what the app plays, whichever player that comes from, and
//! draws it on a surface that the app puts on its page. All of it runs on a thread of its own, and
//! nothing runs while nothing is seen or played.

mod easel;
mod listen;
mod magnetosphere;
mod performer;
#[cfg(unix)]
mod shared;
#[cfg(not(windows))]
#[path = "software.rs"]
mod sys;
#[cfg(windows)]
#[path = "windows.rs"]
mod sys;
mod tint;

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
    /// Which song plays. Only whether it is another one matters.
    pub song: Option<String>,
    pub is_playing: Option<bool>,
    /// Whether it can be seen.
    pub is_shown: Option<bool>,
    /// How the listener wants it. All of it is replaced.
    pub tweaks: Option<Tweaks>,
    /// What lies over it on the page, and has it blurred behind. All of them are replaced.
    pub panels: Option<Vec<Panel>>,
}

/// A panel of the page that lies over the picture, in the page's pixels from its top left.
#[derive(Debug, Clone, Copy, Default, PartialEq, Deserialize)]
#[serde(default)]
pub struct Panel {
    pub x: f32,
    pub y: f32,
    pub width: f32,
    pub height: f32,
    /// How round its corners are.
    pub radius: f32,
    /// How much of the blur is there, from 0 to 1.
    pub strength: f32,
}

/// What the listener changes about an effect or a preset, in percent. What does not apply to it is
/// passed over.
#[derive(Debug, Clone, Copy, PartialEq, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Tweaks {
    /// How strongly it follows the sound.
    pub sensitivity: f32,
    pub speed: f32,
    /// How bright it is, up to 100.
    pub brightness: f32,
    /// How fast pictures of `MilkDrop` grow, or shrink below 0.
    pub zoom: f32,
    /// How fast they turn, to the other side below 0.
    pub turn: f32,
    pub warp: f32,
    /// How many pixels presets of AVS have.
    pub detail: f32,
    /// Which of its styles Magnetosphere has. Without one, it changes with each song.
    pub style: Option<u32>,
}

impl Default for Tweaks {
    fn default() -> Self {
        Self {
            sensitivity: 100.0,
            speed: 100.0,
            brightness: 100.0,
            zoom: 0.0,
            turn: 0.0,
            warp: 100.0,
            detail: 100.0,
            style: None,
        }
    }
}

/// What to draw a single picture of.
#[derive(Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Subject {
    pub effect: String,
    /// The file of the preset, when the effect is `Custom`.
    pub preset: String,
    /// As in [`Tweaks`].
    pub style: Option<u32>,
    pub palette: Vec<u32>,
}

/// A picture without gaps between its rows, from the top down, in pixels of `0xAARRGGBB`.
#[derive(Debug)]
pub struct Picture {
    pub width: u32,
    pub height: u32,
    pub pixels: Vec<u32>,
}

/// Draws an effect or a preset to made-up music for a few seconds, and gives a picture of it. It
/// takes a moment, and shows nothing.
pub fn picture(subject: &Subject) -> Result<Picture, String> {
    std::thread::scope(|scope| {
        let drawing = scope.spawn(|| performer::picture(subject));
        let failed = |_| Err("The picture could not be drawn.".to_owned());
        drawing.join().unwrap_or_else(failed)
    })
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
                move || performer::perform(stage, &desk)
            })
            .map_err(|error| error.to_string())?;
        Ok(Self {
            desk,
            surface,
            thread: Some(thread),
        })
    }

    /// What the page shows: on Windows an `IDXGISwapChain1`, which stays the visualiser's. Null on
    /// other systems, which show what [`Self::read`] has.
    pub fn surface(&self) -> *mut c_void {
        self.surface.address()
    }

    /// Shows the newest picture to `take`, on systems without a [`Self::surface`]. The page is filled
    /// with it, and its colours are already as dark as they are clear. None before the first.
    pub fn read<T>(&self, take: impl FnOnce(&Picture) -> T) -> Option<T> {
        self.surface.read(take)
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
