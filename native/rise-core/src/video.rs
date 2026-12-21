/// Copies BGRA rows from `src` (with `src_stride`) to packed `dst` while forcing alpha = 0xFF.
///
/// # Safety
/// Caller must ensure `src` is valid for `height * src_stride` bytes and `dst` for `height * width * 4` bytes.
pub unsafe fn bgra_copy_opaque(
    src: *const u8,
    src_stride: usize,
    dst: *mut u8,
    width: usize,
    height: usize,
) {
    if src.is_null() || dst.is_null() || width == 0 || height == 0 {
        return;
    }
    let row_pixels = width;
    let row_bytes = width * 4;
    if src_stride < row_bytes {
        return;
    }

    for row in 0..height {
        let src_row = src.add(row * src_stride) as *const u32;
        let dst_row = dst.add(row * row_bytes) as *mut u32;
        for col in 0..row_pixels {
            let px = std::ptr::read_unaligned(src_row.add(col));
            std::ptr::write_unaligned(dst_row.add(col), px | 0xFF00_0000);
        }
    }
}

#[inline]
fn srgb_to_linear(channel: f64) -> f64 {
    if channel <= 0.04045 {
        channel / 12.92
    } else {
        ((channel + 0.055) / 1.055).powf(2.4)
    }
}

/// Samples an 8x8 grid over a caption region on a packed BGRA image and returns true if dark background
/// (needs light foreground text).
///
/// # Safety
/// Caller must ensure `pixels` is valid for `width * height * 4` bytes.
#[allow(clippy::too_many_arguments)]
pub unsafe fn sample_caption_needs_light_foreground(
    pixels: *const u8,
    width: usize,
    height: usize,
    caption_left: f64,
    caption_width: f64,
    caption_height: f64,
    image_width: f64,
    image_height: f64,
    image_left: f64,
    image_top: f64,
    tint: f64,
) -> bool {
    if pixels.is_null() || width == 0 || height == 0 || image_width <= 0.0 || image_height <= 0.0 {
        return true;
    }

    const SAMPLES: usize = 8;
    let mut luminance = 0.0;
    let w_f = width as f64;
    let h_f = height as f64;

    for row in 0..SAMPLES {
        let y = caption_height * (row as f64 + 0.5) / SAMPLES as f64;
        let source_y = ((y - image_top) * h_f / image_height).floor() as isize;
        if source_y < 0 || source_y >= height as isize {
            continue;
        }
        let sy = source_y as usize;
        for col in 0..SAMPLES {
            let x = caption_left + caption_width * (col as f64 + 0.5) / SAMPLES as f64;
            let source_x = ((x - image_left) * w_f / image_width).floor() as isize;
            if source_x < 0 || source_x >= width as isize {
                continue;
            }
            let offset = (sy * width + source_x as usize) * 4;
            let b = *pixels.add(offset) as f64 * tint / 255.0;
            let g = *pixels.add(offset + 1) as f64 * tint / 255.0;
            let r = *pixels.add(offset + 2) as f64 * tint / 255.0;
            luminance += 0.2126 * srgb_to_linear(r) + 0.7152 * srgb_to_linear(g) + 0.0722 * srgb_to_linear(b);
        }
    }

    luminance / ((SAMPLES * SAMPLES) as f64) < 0.179
}

/// Extracts a dominant RGB color from a packed BGRA image using a 12-bit quantized histogram.
/// Prefers saturated pixels when present, falling back to the most frequent bucket.
///
/// # Safety
/// Caller must ensure `pixels` is valid for `width * height * 4` bytes.
pub unsafe fn extract_dominant_bgra(
    pixels: *const u8,
    width: usize,
    height: usize,
    out_r: *mut u8,
    out_g: *mut u8,
    out_b: *mut u8,
) -> bool {
    if pixels.is_null() || out_r.is_null() || out_g.is_null() || out_b.is_null() || width == 0 || height == 0 {
        return false;
    }

    const BUCKETS: usize = 4096; // 4 bits per channel (R, G, B)
    let mut counts = [0u32; BUCKETS];
    let mut sum_r = [0u64; BUCKETS];
    let mut sum_g = [0u64; BUCKETS];
    let mut sum_b = [0u64; BUCKETS];

    let step_x = (width / 64).max(1);
    let step_y = (height / 64).max(1);
    let mut total = 0u64;

    let mut y = 0;
    while y < height {
        let mut x = 0;
        while x < width {
            let offset = (y * width + x) * 4;
            let b = *pixels.add(offset);
            let g = *pixels.add(offset + 1);
            let r = *pixels.add(offset + 2);
            let a = *pixels.add(offset + 3);
            if a >= 32 {
                let idx = (((r as usize) >> 4) << 8) | (((g as usize) >> 4) << 4) | ((b as usize) >> 4);
                counts[idx] += 1;
                sum_r[idx] += r as u64;
                sum_g[idx] += g as u64;
                sum_b[idx] += b as u64;
                total += 1;
            }
            x += step_x;
        }
        y += step_y;
    }

    if total == 0 {
        return false;
    }

    let mut best_idx = 0usize;
    let mut best_score = 0u64;

    for idx in 0..BUCKETS {
        let count = counts[idx];
        if count == 0 {
            continue;
        }
        let avg_r = (sum_r[idx] / count as u64) as i32;
        let avg_g = (sum_g[idx] / count as u64) as i32;
        let avg_b = (sum_b[idx] / count as u64) as i32;
        let max_c = avg_r.max(avg_g).max(avg_b);
        let min_c = avg_r.min(avg_g).min(avg_b);
        let chroma = (max_c - min_c) as u64;
        // Weight vibrant colors higher while still respecting dominant frequency.
        let score = (count as u64) * (1 + chroma / 16);
        if score > best_score {
            best_score = score;
            best_idx = idx;
        }
    }

    let count = counts[best_idx].max(1) as u64;
    *out_r = (sum_r[best_idx] / count) as u8;
    *out_g = (sum_g[best_idx] / count) as u8;
    *out_b = (sum_b[best_idx] / count) as u8;
    true
}

/// Resolves displayed video aspect ratio from dimensions and rotation (swapping width/height on 90°/270°).
#[inline]
pub fn resolve_video_aspect(width: f64, height: f64, rotation: f64, reported_aspect: f64) -> f64 {
    let (w, h) = if (rotation - 90.0).abs() < 1e-6 || (rotation - 270.0).abs() < 1e-6 {
        (height, width)
    } else {
        (width, height)
    };
    if w > 0.0 && h > 0.0 {
        w / h
    } else {
        reported_aspect
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn extracts_dominant_vibrant_color() {
        // 2x2 BGRA image: 3 vibrant blue pixels (#1E90FF -> BGR: 255, 144, 30) and 1 gray pixel
        let pixels: [u8; 16] = [
            255, 144, 30, 255,
            255, 144, 30, 255,
            255, 144, 30, 255,
            128, 128, 128, 255,
        ];
        let (mut r, mut g, mut b) = (0, 0, 0);
        let ok = unsafe { extract_dominant_bgra(pixels.as_ptr(), 2, 2, &mut r, &mut g, &mut b) };
        assert!(ok);
        assert_eq!((r, g, b), (30, 144, 255));
    }
}
