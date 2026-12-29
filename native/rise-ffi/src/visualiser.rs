//! The visualiser, which draws on a surface of its own that the page shows.

use std::ffi::{c_char, c_void};

use rise_core::CoreError;
use rise_visual::{Changes, Size, Visual};

use crate::abi::{guard, handle_arg, json_arg, write_out, RiseStatus};

/// A visualiser. Opaque to callers.
#[derive(Debug)]
pub struct RiseVisual {
    visual: Visual,
}

/// Makes a visualiser, to be released with `rise_visual_close`. It takes a moment, so not on the
/// thread of the page. `out_surface` is what the page is to show: on Windows an `IDXGISwapChain1`,
/// which is only borrowed and has to be off the page before the visualiser is released.
///
/// # Safety
/// `out` and `out_surface` must be writable.
#[no_mangle]
pub unsafe extern "C" fn rise_visual_open(
    out: *mut *mut RiseVisual,
    out_surface: *mut *mut c_void,
) -> RiseStatus {
    guard(|| {
        let visual = Visual::open().map_err(CoreError::Refused)?;
        // SAFETY: caller contract.
        unsafe {
            write_out(out_surface, visual.surface(), "out_surface")?;
            write_out(out, Box::into_raw(Box::new(RiseVisual { visual })), "out")
        }
    })
}

/// Releases a visualiser, after waiting for the frame it is drawing. Null is ignored.
///
/// # Safety
/// `visual` must be null or a handle from `rise_visual_open` that no other call is using and that is
/// not used again.
#[no_mangle]
pub unsafe extern "C" fn rise_visual_close(visual: *mut RiseVisual) {
    if !visual.is_null() {
        // SAFETY: the caller hands back ownership of a pointer from Box::into_raw.
        drop(unsafe { Box::from_raw(visual) });
    }
}

/// Changes what it draws. `changes_json` may have `effect`, `transparentBackground`, `usePalette`,
/// `palette` (a list of `0xRRGGBB`), `preset` (a path, or empty for none), `reload`, `isPlaying` and
/// `isShown`. It is done for the next frame.
///
/// # Safety
/// `visual` must be a live handle and `changes_json` a valid string.
#[no_mangle]
pub unsafe extern "C" fn rise_visual_change(
    visual: *const RiseVisual,
    changes_json: *const c_char,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (visual, changes) = unsafe {
            (
                handle_arg(visual, "visual")?,
                json_arg::<Changes>(changes_json, "changes_json")?,
            )
        };
        visual.visual.change(changes);
        Ok(())
    })
}

/// Tells it how large it is on the page, and how many of the screen's pixels are in one of the page's.
///
/// # Safety
/// `visual` must be a live handle.
#[no_mangle]
pub unsafe extern "C" fn rise_visual_resize(
    visual: *const RiseVisual,
    width: f32,
    height: f32,
    scale: f32,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let visual = unsafe { handle_arg(visual, "visual")? };
        visual.visual.resize(Size {
            width,
            height,
            scale,
        });
        Ok(())
    })
}

/// How many frames have been shown.
///
/// # Safety
/// `visual` must be null or a live handle.
#[no_mangle]
pub unsafe extern "C" fn rise_visual_frames(visual: *const RiseVisual) -> u64 {
    // SAFETY: caller contract.
    unsafe { visual.as_ref() }.map_or(0, |visual| visual.visual.frames())
}
