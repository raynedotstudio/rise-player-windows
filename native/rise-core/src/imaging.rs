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

/// Finds the dominant colour of an image (e.g. album artwork) from a 12-bit quantised histogram
/// over a ~64x64 sample grid. Vibrant buckets are weighted up so a small saturated area can beat
/// a large grey one. Returns `None` when the image is fully transparent.
pub fn dominant_colour(image: &BgraImage<'_>) -> Option<Rgb> {
    const BUCKETS: usize = 1 << 12;
    const MIN_ALPHA: u8 = 32;

    #[derive(Clone, Copy, Default)]
    struct Bucket {
        count: u64,
        r: u64,
        g: u64,
        b: u64,
    }

    let mut buckets = vec![Bucket::default(); BUCKETS];
    let step_x = (image.width / 64).max(1);
    let step_y = (image.height / 64).max(1);

    for y in (0..image.height).step_by(step_y) {
        for x in (0..image.width).step_by(step_x) {
            let (b, g, r, a) = image.pixel(x, y);
            if a < MIN_ALPHA {
                continue;
            }
            let index =
                (usize::from(r >> 4) << 8) | (usize::from(g >> 4) << 4) | usize::from(b >> 4);
            let bucket = &mut buckets[index];
            bucket.count += 1;
            bucket.r += u64::from(r);
            bucket.g += u64::from(g);
            bucket.b += u64::from(b);
        }
    }

    let average = |bucket: &Bucket| Rgb {
        r: (bucket.r / bucket.count) as u8,
        g: (bucket.g / bucket.count) as u8,
        b: (bucket.b / bucket.count) as u8,
    };

    buckets
        .iter()
        .filter(|bucket| bucket.count > 0)
        .max_by_key(|bucket| {
            let c = average(bucket);
            let chroma = u64::from(c.r.max(c.g).max(c.b) - c.r.min(c.g).min(c.b));
            bucket.count * (1 + chroma / 16)
        })
        .map(average)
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

/// Converts a frame's picture to opaque, tightly packed BGRA. False when `dst` or the frame is too
/// small for it, and then nothing is drawn.
pub fn nv12_to_bgra(
    frame: &Nv12Frame<'_>,
    width: usize,
    height: usize,
    colours: YuvColours,
    dst: &mut [u8],
) -> bool {
    let (stride, left, top) = (frame.stride, frame.left, frame.top);
    if width == 0
        || height == 0
        || dst.len() / 4 / width < height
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

    for (row, out) in dst.chunks_exact_mut(width * 4).take(height).enumerate() {
        let line = &bright[(top + row) * stride..][left..left + width];
        let pairs = &colour[(top + row) / 2 * stride..][..stride];
        for (x, (&y, out)) in line.iter().zip(out.chunks_exact_mut(4)).enumerate() {
            let at = (left + x) & !1;
            let (u, v) = (i32::from(pairs[at]) - 128, i32::from(pairs[at + 1]) - 128);
            let y = (i32::from(y) - offset) * y_scale + 32768;
            out[0] = byte(y + blue_u * u);
            out[1] = byte(y - green_u * u - green_v * v);
            out[2] = byte(y + red_v * v);
            out[3] = 255;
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
        assert!(nv12_to_bgra(&frame, 3, 3, colours, &mut out));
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
    fn a_frame_too_small_for_its_picture_is_not_drawn() {
        let data = plain(16, 128, 128);
        let frame = Nv12Frame {
            data: &data[..30],
            stride: 6,
            coded_height: 4,
            left: 0,
            top: 0,
        };
        assert!(!nv12_to_bgra(&frame, 4, 4, SD, &mut [0; 64]));
        let frame = Nv12Frame {
            data: &data,
            ..frame
        };
        assert!(!nv12_to_bgra(&frame, 4, 4, SD, &mut [0; 63]));
        assert!(!nv12_to_bgra(&frame, 7, 4, SD, &mut [0; 256]));
        assert!(!nv12_to_bgra(&frame, 4, 5, SD, &mut [0; 256]));
        assert!(nv12_to_bgra(&frame, 4, 4, SD, &mut [0; 64]));
    }

    use super::*;

    #[test]
    fn dominant_colour_prefers_vibrant_majority() {
        #[rustfmt::skip]
        let pixels = [
            255, 144, 30, 255,
            255, 144, 30, 255,
            255, 144, 30, 255,
            128, 128, 128, 255,
        ];
        let image = BgraImage::new(&pixels, 2, 2).expect("valid image");
        assert_eq!(
            dominant_colour(&image),
            Some(Rgb {
                r: 30,
                g: 144,
                b: 255
            })
        );
    }

    #[test]
    fn dominant_colour_of_transparent_image_is_none() {
        let pixels = [0u8; 16];
        let image = BgraImage::new(&pixels, 2, 2).expect("valid image");
        assert_eq!(dominant_colour(&image), None);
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
