//! Pixel work on BGRA8 frames and artwork. Pixels cross as raw slices: these run per frame.

use rise_core::imaging::{self, BgraImage, CaptionRegion};

use crate::abi::{bytes_arg, bytes_mut_arg, guard, write_out, FfiError, FfiResult, RiseStatus};

/// Where a caption sits over a video frame, in layout units (mirrors `CaptionRegion`).
#[repr(C)]
#[derive(Debug, Clone, Copy)]
pub struct RiseCaptionRegion {
    pub caption_left: f64,
    pub caption_width: f64,
    pub caption_height: f64,
    pub image_left: f64,
    pub image_top: f64,
    pub image_width: f64,
    pub image_height: f64,
    /// Brightness multiplier already applied to the frame, 0..=1.
    pub tint: f64,
}

impl From<RiseCaptionRegion> for CaptionRegion {
    fn from(r: RiseCaptionRegion) -> Self {
        Self {
            caption_left: r.caption_left,
            caption_width: r.caption_width,
            caption_height: r.caption_height,
            image_left: r.image_left,
            image_top: r.image_top,
            image_width: r.image_width,
            image_height: r.image_height,
            tint: r.tint,
        }
    }
}

/// # Safety
/// `pixels` must be valid for `len` bytes.
unsafe fn image_arg<'a>(
    pixels: *const u8,
    len: usize,
    width: usize,
    height: usize,
) -> FfiResult<BgraImage<'a>> {
    // SAFETY: forwarded caller contract.
    let pixels = unsafe { bytes_arg(pixels, len, "pixels") }?;
    BgraImage::new(pixels, width, height).ok_or_else(|| {
        FfiError::invalid(format!(
            "{len} bytes is too small for a {width}x{height} BGRA image"
        ))
    })
}

/// Copies a `width`×`height` BGRA frame with row pitch `src_stride` into a tightly packed `dst`,
/// forcing alpha to opaque (video surfaces leave it undefined).
///
/// # Safety
/// `src` must be valid for `src_len` bytes and `dst` for `dst_len` bytes, not overlapping.
#[no_mangle]
pub unsafe extern "C" fn rise_imaging_copy_bgra_opaque(
    src: *const u8,
    src_len: usize,
    src_stride: usize,
    dst: *mut u8,
    dst_len: usize,
    width: usize,
    height: usize,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (src, dst) = unsafe {
            (
                bytes_arg(src, src_len, "src")?,
                bytes_mut_arg(dst, dst_len, "dst")?,
            )
        };
        if imaging::copy_bgra_opaque(src, src_stride, dst, width, height) {
            Ok(())
        } else {
            Err(FfiError::invalid(
                "buffers are too small for the frame size and stride",
            ))
        }
    })
}

/// Whether the frame under a caption is dark enough that the caption needs light text.
///
/// # Safety
/// `pixels` must be valid for `len` bytes; `region` readable; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_imaging_caption_needs_light_foreground(
    pixels: *const u8,
    len: usize,
    width: usize,
    height: usize,
    region: *const RiseCaptionRegion,
    out: *mut bool,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let image = unsafe { image_arg(pixels, len, width, height) }?;
        // SAFETY: caller contract.
        let region = unsafe { region.as_ref() }
            .ok_or_else(|| FfiError::invalid("`region` must not be null"))?;
        let light = imaging::caption_needs_light_foreground(&image, &(*region).into());
        // SAFETY: caller contract.
        unsafe { write_out(out, light, "out") }
    })
}

/// Makes an artist's logo of one shade of grey stand out from the page behind it, by turning it
/// black or white. `pixels` is unpremultiplied BGRA. Writes whether it was changed.
///
/// # Safety
/// `pixels` must be valid for reads and writes of `len` bytes; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_imaging_recolour_logo(
    pixels: *mut u8,
    len: usize,
    on_light: bool,
    out: *mut bool,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let pixels = unsafe { bytes_mut_arg(pixels, len, "pixels") }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, imaging::recolour_logo(pixels, on_light), "out") }
    })
}
