//! The C ABI of Rise's shared core, built as `rise_core.dll` / `librise_core.{so,dylib}`.
//!
//! This crate is deliberately thin: every function validates its arguments, calls into
//! `rise-core`, and converts the result. No product logic lives here. See [`abi`] for the
//! conventions (status codes, buffers, JSON records, handles) every export follows; the C header
//! `include/rise_core.h` is generated from this crate by `build.rs`.

mod abi;
mod beat;
mod call;
mod client;
mod convert;
mod desktop;
mod devices;
mod extensions;
mod firmware;
#[cfg(windows)]
mod heap;
mod hub;
mod imaging;
mod library;
mod lyrics;
mod media;
mod native_extension;
mod playback;
mod player;
mod playlists;
mod screen;
mod settings;
mod streaming;
mod system;
mod video_loop;
mod visualiser;
mod web_player;

pub use abi::{RiseBuffer, RiseStatus};
pub use media::RiseMediaAction;

#[cfg(windows)]
#[global_allocator]
static HEAP: heap::OwnHeap = heap::OwnHeap::new();

/// Bumped whenever an export is removed or changes meaning; adding exports does not bump it.
/// Shells compare it with the value they were built against and refuse to start on a mismatch.
pub const RISE_ABI_VERSION: u32 = 5;

/// The ABI version this library implements (see `RISE_ABI_VERSION`).
#[no_mangle]
pub extern "C" fn rise_abi_version() -> u32 {
    RISE_ABI_VERSION
}
