//! The visualiser, which draws on a surface of its own that the page shows.

use std::ffi::{c_char, c_void};

use std::path::PathBuf;
use std::sync::OnceLock;

use rise_core::pictures::jpeg;
use rise_core::streaming::client::{Client, Failure};
use rise_core::tasks::{aside, Slots};
use rise_core::visualiser::shelf::{Shelf, Shown, Sitter};
use rise_core::CoreError;
use rise_visual::{Changes, Size, Subject, Visual};

use crate::abi::{guard, handle_arg, json_arg, write_out, RiseBuffer, RiseStatus};

/// A visualiser. Opaque to callers.
#[derive(Debug)]
pub struct RiseVisual {
    visual: Visual,
}

/// Makes a visualiser, to be released with `rise_visual_close`. It takes a moment, so not on the
/// thread of the page. `out_surface` is what the page is to show: on Windows an `IDXGISwapChain1`,
/// which is only borrowed and has to be off the page before the visualiser is released. It is null
/// on other systems, where the page shows what `rise_visual_read` gives.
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
/// `palette` (a list of `0xRRGGBB`), `preset` (a path, or empty for none), `reload`, `isPlaying`,
/// `isShown`, `tweaks` and `panels`. It is done for the next frame.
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

/// Copies the newest picture, on systems where `rise_visual_open` gives no surface. `pixels` gets rows
/// of premultiplied BGRA from the top down, and has room for `capacity` of them. The page is filled
/// with it. Without enough room only its size is given, which is 0 before the first picture.
///
/// # Safety
/// `visual` must be a live handle, `pixels` null or writable for `capacity` pixels, and the others
/// writable.
#[no_mangle]
pub unsafe extern "C" fn rise_visual_read(
    visual: *const RiseVisual,
    pixels: *mut u32,
    capacity: usize,
    out_width: *mut u32,
    out_height: *mut u32,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let visual = unsafe { handle_arg(visual, "visual")? };
        let size = visual.visual.read(|picture| {
            let count = picture.pixels.len();
            if !pixels.is_null() && count <= capacity {
                // SAFETY: caller contract, and there is room.
                unsafe { pixels.copy_from_nonoverlapping(picture.pixels.as_ptr(), count) };
            }
            (picture.width, picture.height)
        });
        let (width, height) = size.unwrap_or_default();
        // SAFETY: caller contract.
        unsafe {
            write_out(out_width, width, "out_width")?;
            write_out(out_height, height, "out_height")
        }
    })
}

/// The file of a picture of a visualiser, which is drawn if it has not been. `None` when its preset
/// could not be downloaded.
pub(crate) async fn picture_file(
    client: &Client,
    shelf: Shelf,
    shown: Shown,
) -> Result<Option<PathBuf>, Failure> {
    // A few at a time, as each mostly waits for its shaders. The graphics card is also busy with the
    // visualiser that plays.
    static DRAWING: OnceLock<Slots> = OnceLock::new();
    if let Some(kept) = shelf.kept_picture(&shown) {
        return Ok(Some(kept));
    }
    if let Shown::Online { url, file_name } = &shown {
        client.preset_file(&shelf, url, file_name).await;
    }
    let Some(sitter) = shelf.sitter(&shown) else {
        return Ok(None);
    };
    let count = || std::thread::available_parallelism().map_or(1, |all| all.get() - 1);
    let slots = DRAWING.get_or_init(|| Slots::new(count().clamp(1, 4)));
    let slot = slots.take().await;
    if let Some(kept) = shelf.kept_picture(&shown) {
        return Ok(Some(kept));
    }
    let drawn = aside(move || {
        // Kept until it is drawn, also when nobody waits for it any more.
        let _slot = slot;
        let jpeg = draw(&sitter)?;
        let kept = shelf.keep_picture(&shown, &jpeg);
        kept.map_err(|error| error.to_string())
    });
    let drawn = drawn.await;
    let drawn = drawn.unwrap_or_else(|| Err("the picture could not be drawn".to_owned()));
    drawn.map(Some).map_err(Failure::Unreadable)
}

fn draw(sitter: &Sitter) -> Result<Vec<u8>, String> {
    let preset = sitter.preset.as_ref();
    let picture = rise_visual::picture(&Subject {
        effect: sitter.effect.clone(),
        preset: preset.map_or_else(String::new, |path| path.to_string_lossy().into_owned()),
        style: sitter.style,
        ..Subject::default()
    })?;
    let file = jpeg(&picture.pixels, picture.width, picture.height);
    file.ok_or_else(|| "the picture could not be kept".to_owned())
}

/// Draws what a visualiser looks like, off the screen and to made-up music. It takes a second or so.
/// `subject_json` has `effect`, `preset` (a path) and `palette`. `out_pixels` gets rows of BGRA from
/// the top down, to be released with `rise_buffer_free`.
///
/// # Safety
/// `subject_json` must be a valid string, and the others writable.
#[no_mangle]
pub unsafe extern "C" fn rise_visual_picture(
    subject_json: *const c_char,
    out_width: *mut u32,
    out_height: *mut u32,
    out_pixels: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let subject = unsafe { json_arg::<Subject>(subject_json, "subject_json")? };
        let picture = rise_visual::picture(&subject).map_err(CoreError::Refused)?;
        let bytes = picture.pixels.iter().flat_map(|p| p.to_le_bytes());
        // SAFETY: caller contract.
        unsafe {
            write_out(out_width, picture.width, "out_width")?;
            write_out(out_height, picture.height, "out_height")?;
            write_out(
                out_pixels,
                RiseBuffer::from_vec(bytes.collect()),
                "out_pixels",
            )
        }
    })
}
