//! Pixel algorithms over packed 32-bit BGRA images (the layout every platform's
//! compositor hands us). Pure functions over slices: no allocation in the hot paths.

/// A borrowed, tightly packed BGRA image (`width * 4` bytes per row).
#[derive(Debug, Clone, Copy)]
pub struct BgraImage<'a> {
    pixels: &'a [u8],
    width: usize,
    height: usize,
}

impl<'a> BgraImage<'a> {
    /// Wraps `pixels`, or returns `None` when the buffer is empty or too small for the dimensions.
    pub fn new(pixels: &'a [u8], width: usize, height: usize) -> Option<Self> {
        let needed = width.checked_mul(height)?.checked_mul(4)?;
        (needed > 0 && pixels.len() >= needed).then_some(Self {
            pixels,
            width,
            height,
        })
    }

    pub fn width(&self) -> usize {
        self.width
    }

    pub fn height(&self) -> usize {
        self.height
    }

    /// Returns `(b, g, r, a)` at `(x, y)`. Callers keep coordinates in range.
    pub(crate) fn pixel(&self, x: usize, y: usize) -> (u8, u8, u8, u8) {
        let o = (y * self.width + x) * 4;
        (
            self.pixels[o],
            self.pixels[o + 1],
            self.pixels[o + 2],
            self.pixels[o + 3],
        )
    }
}

/// Copies `height` rows of `width` BGRA pixels from a strided source into a packed destination,
/// forcing every pixel opaque. Returns `false` (copying nothing) when either buffer is too small.
pub fn copy_bgra_opaque(
    src: &[u8],
    src_stride: usize,
    dst: &mut [u8],
    width: usize,
    height: usize,
) -> bool {
    let row_bytes = width * 4;
    let src_needed = height.saturating_sub(1) * src_stride + row_bytes;
    if width == 0
        || height == 0
        || src_stride < row_bytes
        || src.len() < src_needed
        || dst.len() < row_bytes * height
    {
        return false;
    }
    for (src_row, dst_row) in src
        .chunks(src_stride)
        .zip(dst.chunks_exact_mut(row_bytes))
        .take(height)
    {
        dst_row.copy_from_slice(&src_row[..row_bytes]);
        for alpha in dst_row.iter_mut().skip(3).step_by(4) {
            *alpha = 0xFF;
        }
    }
    true
}

/// Where a caption sits relative to the video frame it is drawn over, in layout units.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct CaptionRegion {
    pub caption_left: f64,
    pub caption_width: f64,
    pub caption_height: f64,
    pub image_left: f64,
    pub image_top: f64,
    pub image_width: f64,
    pub image_height: f64,
    /// Brightness multiplier already applied to the frame (e.g. a dimming overlay), 0..=1.
    pub tint: f64,
}

/// Samples an 8x8 grid under the caption and reports whether the background is dark enough
/// that the caption needs a light foreground. Defaults to `true` when nothing can be sampled.
pub fn caption_needs_light_foreground(image: &BgraImage<'_>, region: &CaptionRegion) -> bool {
    const SAMPLES: usize = 8;
    // WCAG midpoint between black and white text contrast.
    const DARK_THRESHOLD: f64 = 0.179;

    if region.image_width <= 0.0 || region.image_height <= 0.0 {
        return true;
    }
    let scale_x = image.width as f64 / region.image_width;
    let scale_y = image.height as f64 / region.image_height;

    let mut luminance = 0.0;
    for row in 0..SAMPLES {
        let y = region.caption_height * (row as f64 + 0.5) / SAMPLES as f64;
        let Some(sy) = to_index((y - region.image_top) * scale_y, image.height) else {
            continue;
        };
        for col in 0..SAMPLES {
            let x =
                region.caption_left + region.caption_width * (col as f64 + 0.5) / SAMPLES as f64;
            let Some(sx) = to_index((x - region.image_left) * scale_x, image.width) else {
                continue;
            };
            let (b, g, r, _) = image.pixel(sx, sy);
            let channel = |c: u8| srgb_to_linear(f64::from(c) * region.tint / 255.0);
            luminance += 0.2126 * channel(r) + 0.7152 * channel(g) + 0.0722 * channel(b);
        }
    }
    luminance / (SAMPLES * SAMPLES) as f64 <= DARK_THRESHOLD
}

fn to_index(value: f64, len: usize) -> Option<usize> {
    let floored = value.floor();
    (floored >= 0.0 && floored < len as f64).then_some(floored as usize)
}

pub(crate) fn srgb_to_linear(channel: f64) -> f64 {
    if channel <= 0.04045 {
        channel / 12.92
    } else {
        ((channel + 0.055) / 1.055).powf(2.4)
    }
}

/// An sRGB colour.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Rgb {
    pub r: u8,
    pub g: u8,
    pub b: u8,
}

/// Makes a logo of one shade of grey stand out from the page behind it: a light one turns black on
/// a light page, and a dark one white on a dark page. Takes unpremultiplied BGRA. Returns false,
/// with the logo as it was, when it has colours or stands out already.
pub fn recolour_logo(pixels: &mut [u8], on_light: bool) -> bool {
    const SOLID: u8 = 128;
    const GREY_SPREAD: u8 = 40;
    const GREY_SHARE: f64 = 0.9;
    const LIGHT: f64 = 0.6;
    const DARK: f64 = 0.4;

    let (mut solid, mut grey, mut brightness) = (0_u64, 0_u64, 0.0);
    for pixel in pixels.chunks_exact(4).filter(|pixel| pixel[3] >= SOLID) {
        let (b, g, r) = (pixel[0], pixel[1], pixel[2]);
        solid += 1;
        grey += u64::from(r.max(g).max(b) - r.min(g).min(b) <= GREY_SPREAD);
        brightness += 0.299 * f64::from(r) + 0.587 * f64::from(g) + 0.114 * f64::from(b);
    }
    if solid == 0 || (grey as f64) < solid as f64 * GREY_SHARE {
        return false;
    }
    let average = brightness / solid as f64 / 255.0;
    let shade = match on_light {
        true if average >= LIGHT => 0,
        false if average <= DARK => 255,
        _ => return false,
    };
    for pixel in pixels.chunks_exact_mut(4).filter(|pixel| pixel[3] != 0) {
        pixel[..3].fill(shade);
    }
    true
}

/// A video frame as decoders give it: a plane of brightness, then one of half-size colour pairs.
#[derive(Debug, Clone, Copy)]
pub struct Nv12Frame<'a> {
    pub data: &'a [u8],
    /// Bytes per row, in both planes.
    pub stride: usize,
    /// Rows of brightness before the colour plane starts, which can be more than are shown.
    pub coded_height: usize,
    /// Where the picture starts within the frame.
    pub left: usize,
    pub top: usize,
}

/// How a video's brightness and colour stand for red, green and blue.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct YuvColours {
    /// High definition's standard; otherwise standard definition's, BT.601.
    pub is_bt709: bool,
    /// Uses all of 0 to 255; otherwise 16 is black and 235 white.
    pub is_full_range: bool,
}

/// Converts a frame's picture to opaque, tightly packed BGRA. With `halve` it comes out half as wide
/// and high, rounded down. False when `dst` or the frame is too small for it, and then nothing is
/// drawn.
pub fn nv12_to_bgra(
    frame: &Nv12Frame<'_>,
    width: usize,
    height: usize,
    colours: YuvColours,
    halve: bool,
    dst: &mut [u8],
) -> bool {
    let step = if halve { 2 } else { 1 };
    let (out_width, out_height) = (width / step, height / step);
    let (stride, left, top) = (frame.stride, frame.left, frame.top);
    if out_width == 0
        || out_height == 0
        || dst.len() / 4 / out_width < out_height
        || (left + width).next_multiple_of(2) > stride
        || top + height > frame.coded_height
        || frame.data.len() < (frame.coded_height + (top + height).div_ceil(2)) * stride
    {
        return false;
    }
    let (bright, colour) = frame.data.split_at(frame.coded_height * stride);

    // In 1/65536ths. A video's narrower range is stretched to the screen's.
    let (offset, y_scale, c_scale) = if colours.is_full_range {
        (0, 65536.0, 1.0)
    } else {
        (16, 65536.0 * 255.0 / 219.0, 255.0 / 224.0)
    };
    let (kr, kb) = if colours.is_bt709 {
        (0.2126, 0.0722)
    } else {
        (0.299, 0.114)
    };
    let kg = 1.0 - kr - kb;
    #[allow(clippy::cast_possible_truncation)] // At most a few times 65536.
    let fixed = |share: f64| (share * 65536.0 * c_scale).round() as i32;
    #[allow(clippy::cast_possible_truncation)]
    let y_scale = y_scale as i32;
    let (red_v, blue_u) = (fixed(2.0 * (1.0 - kr)), fixed(2.0 * (1.0 - kb)));
    let green_u = fixed(2.0 * (1.0 - kb) * kb / kg);
    let green_v = fixed(2.0 * (1.0 - kr) * kr / kg);
    #[allow(clippy::cast_possible_truncation, clippy::cast_sign_loss)] // Clamped to a byte.
    let byte = |value: i32| (value >> 16).clamp(0, 255) as u8;

    let write = |out: &mut [u8], y: i32, pair: &[u8]| {
        let (u, v) = (i32::from(pair[0]) - 128, i32::from(pair[1]) - 128);
        let y = (y - offset) * y_scale + 32768;
        out[0] = byte(y + blue_u * u);
        out[1] = byte(y - green_u * u - green_v * v);
        out[2] = byte(y + red_v * v);
        out[3] = 255;
    };

    let rows = dst.chunks_exact_mut(out_width * 4).take(out_height);
    for (row, out) in rows.enumerate() {
        let row = top + row * step;
        let line = &bright[row * stride..][left..left + width];
        let pairs = &colour[row / 2 * stride..][..stride];
        if halve {
            // Each new pixel is the average of four.
            let below = &bright[(row + 1) * stride..][left..left + width];
            let blocks = line.chunks_exact(2).zip(below.chunks_exact(2));
            for (x, (out, (a, b))) in out.chunks_exact_mut(4).zip(blocks).enumerate() {
                let sum = [a[0], a[1], b[0], b[1]].map(i32::from).iter().sum::<i32>();
                write(out, (sum + 2) / 4, &pairs[(left + x * 2) & !1..]);
            }
        } else {
            for (x, (&y, out)) in line.iter().zip(out.chunks_exact_mut(4)).enumerate() {
                write(out, i32::from(y), &pairs[(left + x) & !1..]);
            }
        }
    }
    true
}

#[cfg(test)]
mod tests {
    const SD: YuvColours = YuvColours {
        is_bt709: false,
        is_full_range: false,
    };

    /// A 4x4 frame of one colour, in rows of 6 bytes.
    fn plain(y: u8, u: u8, v: u8) -> Vec<u8> {
        let mut data = vec![y; 24];
        data.extend([u, v].repeat(6));
        data
    }

    fn first_pixel(data: &[u8], colours: YuvColours) -> [u8; 4] {
        let frame = Nv12Frame {
            data,
            stride: 6,
            coded_height: 4,
            left: 1,
            top: 1,
        };
        let mut out = [0; 3 * 3 * 4];
        assert!(nv12_to_bgra(&frame, 3, 3, colours, false, &mut out));
        [out[0], out[1], out[2], out[3]]
    }

    #[test]
    fn video_colours_become_screen_colours() {
        assert_eq!(first_pixel(&plain(16, 128, 128), SD), [0, 0, 0, 255]);
        assert_eq!(first_pixel(&plain(235, 128, 128), SD), [255, 255, 255, 255]);
        // BT.601's red.
        let red = first_pixel(&plain(81, 90, 240), SD);
        assert!(red[0] <= 2 && red[1] <= 2 && red[2] >= 253, "{red:?}");
        // The same red in BT.709.
        let hd = YuvColours {
            is_bt709: true,
            is_full_range: false,
        };
        let red = first_pixel(&plain(63, 102, 240), hd);
        assert!(red[0] <= 2 && red[1] <= 2 && red[2] >= 252, "{red:?}");
        let full = YuvColours {
            is_bt709: false,
            is_full_range: true,
        };
        assert_eq!(first_pixel(&plain(16, 128, 128), full), [16, 16, 16, 255]);
    }

    #[test]
    fn a_halved_picture_averages_its_pixels() {
        // Two rows of 4: a block of black and white, and one of white.
        let mut data = vec![16, 235, 235, 235, 235, 16, 235, 235];
        data.extend([128; 4]);
        let frame = Nv12Frame {
            data: &data,
            stride: 4,
            coded_height: 2,
            left: 0,
            top: 0,
        };
        let mut out = [0; 8];
        assert!(!nv12_to_bgra(&frame, 4, 2, SD, true, &mut out[..7]));
        assert!(nv12_to_bgra(&frame, 4, 2, SD, true, &mut out));
        assert!((127..=129).contains(&out[0]), "{out:?}");
        assert_eq!(out[4..], [255; 4]);
        // Nothing is left of a picture one pixel high.
        assert!(!nv12_to_bgra(&frame, 4, 1, SD, true, &mut out));
    }

    #[test]
    fn a_frame_too_small_for_its_picture_is_not_drawn() {
        let data = plain(16, 128, 128);
        let frame = Nv12Frame {
            data: &data[..30],
            stride: 6,
            coded_height: 4,
            left: 0,
            top: 0,
        };
        assert!(!nv12_to_bgra(&frame, 4, 4, SD, false, &mut [0; 64]));
        let frame = Nv12Frame {
            data: &data,
            ..frame
        };
        assert!(!nv12_to_bgra(&frame, 4, 4, SD, false, &mut [0; 63]));
        assert!(!nv12_to_bgra(&frame, 7, 4, SD, false, &mut [0; 256]));
        assert!(!nv12_to_bgra(&frame, 4, 5, SD, false, &mut [0; 256]));
        assert!(nv12_to_bgra(&frame, 4, 4, SD, false, &mut [0; 64]));
    }

    use super::*;

    #[test]
    fn a_grey_logo_is_made_to_stand_out() {
        let logo = [250, 250, 250, 255, 240, 240, 240, 90, 9, 9, 9, 0];
        let mut light = logo;
        assert!(recolour_logo(&mut light, true));
        // Its edges keep how see-through they are, and what is not there is left alone.
        assert_eq!(light, [0, 0, 0, 255, 0, 0, 0, 90, 9, 9, 9, 0]);
        assert!(!recolour_logo(&mut logo.clone(), false));

        let mut dark = [20, 20, 20, 255];
        assert!(recolour_logo(&mut dark, false));
        assert_eq!(dark, [255, 255, 255, 255]);
        assert!(!recolour_logo(&mut [20, 20, 20, 255], true));

        let mut red = [0, 0, 255, 255];
        assert!(!recolour_logo(&mut red, true) && !recolour_logo(&mut red, false));
        assert!(!recolour_logo(&mut [0; 8], true));
    }

    #[test]
    fn image_rejects_short_buffers() {
        assert!(BgraImage::new(&[0; 15], 2, 2).is_none());
        assert!(BgraImage::new(&[], 0, 0).is_none());
    }

    #[test]
    fn copy_forces_alpha_and_drops_stride_padding() {
        // 1x2 image with 8-byte stride (4 bytes padding per row).
        let src = [1, 2, 3, 0, 9, 9, 9, 9, 4, 5, 6, 7];
        let mut dst = [0u8; 8];
        assert!(copy_bgra_opaque(&src, 8, &mut dst, 1, 2));
        assert_eq!(dst, [1, 2, 3, 255, 4, 5, 6, 255]);
        assert!(
            !copy_bgra_opaque(&src, 2, &mut dst, 1, 2),
            "stride shorter than a row"
        );
    }

    #[test]
    fn caption_over_black_needs_light_text_and_over_white_does_not() {
        let region = CaptionRegion {
            caption_left: 0.0,
            caption_width: 4.0,
            caption_height: 4.0,
            image_left: 0.0,
            image_top: 0.0,
            image_width: 4.0,
            image_height: 4.0,
            tint: 1.0,
        };
        let black = [0u8; 64];
        let white = [255u8; 64];
        assert!(caption_needs_light_foreground(
            &BgraImage::new(&black, 4, 4).expect("image"),
            &region
        ));
        assert!(!caption_needs_light_foreground(
            &BgraImage::new(&white, 4, 4).expect("image"),
            &region
        ));
    }
}
