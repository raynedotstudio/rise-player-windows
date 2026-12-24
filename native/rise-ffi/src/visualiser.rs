//! The visualiser, which is asked for one frame at a time.

use std::ffi::c_char;
use std::sync::Mutex;

use rise_core::visualiser::{Changes, Frequencies, Visualiser, FRAME_BYTES};

use crate::abi::{
    bytes_arg, bytes_mut_arg, guard, handle_arg, json_arg, lock, str_arg, write_out, RiseStatus,
};

/// A visualiser. Opaque to callers.
#[derive(Debug)]
pub struct RiseVisualiser {
    visualiser: Mutex<Visualiser>,
}

/// Makes a visualiser, to be released with `rise_visualiser_close`.
///
/// # Safety
/// `out` must be writable.
#[no_mangle]
pub unsafe extern "C" fn rise_visualiser_open(out: *mut *mut RiseVisualiser) -> RiseStatus {
    guard(|| {
        let visualiser = Box::new(RiseVisualiser {
            visualiser: Mutex::default(),
        });
        // SAFETY: caller contract.
        unsafe { write_out(out, Box::into_raw(visualiser), "out") }
    })
}

/// Releases a visualiser. Null is ignored.
///
/// # Safety
/// `visualiser` must be null or a handle from `rise_visualiser_open` that no other call is using
/// and that is not used again.
#[no_mangle]
pub unsafe extern "C" fn rise_visualiser_close(visualiser: *mut RiseVisualiser) {
    if !visualiser.is_null() {
        // SAFETY: the caller hands back ownership of a pointer from Box::into_raw.
        drop(unsafe { Box::from_raw(visualiser) });
    }
}

/// Changes how it draws. `changes_json` may have `transparentBackground`, `usePalette`, `palette`
/// (a list of `0xRRGGBB`), `preset` (a path, or empty for none) and `reload`.
///
/// # Safety
/// `visualiser` must be a live handle and `changes_json` a valid string.
#[no_mangle]
pub unsafe extern "C" fn rise_visualiser_change(
    visualiser: *const RiseVisualiser,
    changes_json: *const c_char,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (visualiser, changes) = unsafe {
            (
                handle_arg(visualiser, "visualiser")?,
                json_arg::<Changes>(changes_json, "changes_json")?,
            )
        };
        lock(&visualiser.visualiser).change(changes);
        Ok(())
    })
}

/// Draws the next frame of `effect` into `output`: 640 by 360 pixels, tightly packed BGRA.
/// `frequencies` is a BGRA picture of the frequencies, with `stride` bytes to a row. Writes how many
/// bytes were drawn, 0 when the effect is not one the visualiser draws or `output` is too small.
///
/// # Safety
/// `visualiser` must be a live handle, `effect` a valid string, `frequencies` valid for
/// `frequencies_len` bytes, `output` for `output_len`, and `out_drawn` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_visualiser_draw(
    visualiser: *const RiseVisualiser,
    effect: *const c_char,
    frequencies: *const u8,
    frequencies_len: usize,
    width: usize,
    height: usize,
    stride: usize,
    output: *mut u8,
    output_len: usize,
    out_drawn: *mut usize,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (visualiser, effect, pixels, output) = unsafe {
            (
                handle_arg(visualiser, "visualiser")?,
                str_arg(effect, "effect")?,
                bytes_arg(frequencies, frequencies_len, "frequencies")?,
                bytes_mut_arg(output, output_len, "output")?,
            )
        };
        let frequencies = Frequencies {
            pixels,
            width,
            height,
            stride,
        };
        let is_drawn = lock(&visualiser.visualiser).draw(effect, &frequencies, output);
        let drawn = if is_drawn { FRAME_BYTES } else { 0 };
        // SAFETY: caller contract.
        unsafe { write_out(out_drawn, drawn, "out_drawn") }
    })
}
