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
    fn pixel(&self, x: usize, y: usize) -> (u8, u8, u8, u8) {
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

fn srgb_to_linear(channel: f64) -> f64 {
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

#[cfg(test)]
mod tests {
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
