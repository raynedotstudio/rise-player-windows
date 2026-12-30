//! Small copies of covers. A shell keeps the whole file of every picture it shows in memory, and
//! those of artists and playlists are often a hundred times larger than what is seen of them.

use png::{BitDepth, ColorType, Transformations};
use zune_jpeg::zune_core::bytestream::ZCursor;
use zune_jpeg::zune_core::colorspace::ColorSpace;
use zune_jpeg::zune_core::options::DecoderOptions;
use zune_jpeg::{JpegDecoder, JpegScale};

/// The larger the picture, the less can be seen of what is lost.
const QUALITY: u8 = 90;
const QUALITY_LARGE: u8 = 85;
const LARGE: u16 = 300;
/// Pictures that take up no more than this are fine as they are.
const SMALL_ENOUGH: usize = 12 * 1024;
/// Nothing with more pixels is opened.
const MOST_PIXELS: usize = 64_000_000;
/// The kinds that can only be opened whole are left alone above this.
const MOST_PIXELS_AT_ONCE: usize = 6_000_000;
/// A sample is made of one picture at a time, so that may be larger.
const MOST_PIXELS_TO_SAMPLE: usize = 25_000_000;

/// What to make of a picture.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Wanted {
    /// Just large enough to fill a square of this many pixels, and as good as the picture itself.
    Copy(u32),
    /// Squeezed into such a square, only to go by its colours.
    Sample(u32),
}

/// The picture just large enough to fill a square of `pixels`, in its own shape. `None` when that
/// would save little, or when it cannot be done without changing how the picture looks.
pub fn small_copy(picture: &[u8], pixels: u32) -> Option<Vec<u8>> {
    if picture.len() <= SMALL_ENOUGH || pixels == 0 {
        return None;
    }
    let small = shrink(picture, Wanted::Copy(pixels))?;
    let mut copy = Vec::new();
    let (width, height) = (
        u16::try_from(small.to.0).ok()?,
        u16::try_from(small.to.1).ok()?,
    );
    let quality = if width.min(height) < LARGE {
        QUALITY
    } else {
        QUALITY_LARGE
    };
    let mut encoder = jpeg_encoder::Encoder::new(&mut copy, quality);
    encoder.set_sampling_factor(jpeg_encoder::SamplingFactor::F_2_2);
    encoder.set_optimized_huffman_tables(true);
    encoder
        .encode(&small.made, width, height, jpeg_encoder::ColorType::Rgb)
        .ok()?;
    (copy.len() < picture.len() / 4 * 3).then_some(copy)
}

/// The picture as a PNG of no more than `pixels` each way, whatever its shape, to find colours in.
/// What is see-through in it counts as black. `None` when it cannot be read.
pub fn sample(picture: &[u8], pixels: u32) -> Option<Vec<u8>> {
    let small = shrink(picture, Wanted::Sample(pixels))?;
    let (width, height) = (
        u32::try_from(small.to.0).ok()?,
        u32::try_from(small.to.1).ok()?,
    );
    let mut file = Vec::new();
    let mut encoder = png::Encoder::new(&mut file, width, height);
    encoder.set_color(ColorType::Rgb);
    let mut writer = encoder.write_header().ok()?;
    writer.write_image_data(&small.made).ok()?;
    writer.finish().ok()?;
    Some(file)
}

fn shrink(picture: &[u8], wanted: Wanted) -> Option<Shrink> {
    if picture.starts_with(b"\xFF\xD8") {
        from_jpeg(picture, wanted)
    } else if picture.starts_with(b"\x89PNG") {
        from_png(picture, wanted)
    } else if picture.starts_with(b"RIFF") {
        from_webp(picture, wanted)
    } else {
        None
    }
}

/// The size to make a picture. A copy's shorter side is what is wanted, unless the picture is
/// smaller already.
fn fitting(width: usize, height: usize, wanted: Wanted) -> Option<(usize, usize)> {
    let shorter = width.min(height);
    if shorter == 0 || width.checked_mul(height)? > MOST_PIXELS {
        return None;
    }
    let pixels = match wanted {
        Wanted::Copy(pixels) => pixels,
        Wanted::Sample(0) => return None,
        Wanted::Sample(pixels) => {
            return Some((width.min(pixels as usize), height.min(pixels as usize)));
        }
    };
    let wanted = (pixels as usize).min(shorter);
    let scaled = |side: usize| ((side * wanted + shorter / 2) / shorter).max(1);
    Some((scaled(width), scaled(height)))
}

fn from_jpeg(picture: &[u8], wanted: Wanted) -> Option<Shrink> {
    let options = DecoderOptions::default().jpeg_set_out_colorspace(ColorSpace::RGB);
    let mut decoder = JpegDecoder::new_with_options(ZCursor::new(picture), options);
    decoder.decode_headers().ok()?;
    // Colours made for printing come out differently in every program.
    if matches!(
        decoder.input_colorspace()?,
        ColorSpace::CMYK | ColorSpace::YCCK
    ) || (matches!(wanted, Wanted::Copy(_))
        && decoder.exif().is_some_and(|exif| is_turned(exif)))
    {
        return None;
    }
    let (width, height) = decoder.dimensions()?;
    let to = fitting(width, height, wanted)?;
    // Opened at a half, a quarter or an eighth of its size it takes far less time and memory.
    let shorter = width.min(height);
    let scale = [
        (8, JpegScale::Eighth),
        (4, JpegScale::Quarter),
        (2, JpegScale::Half),
    ];
    let scale = scale.into_iter().find(|(part, _)| {
        shorter / part >= to.0.min(to.1) && width.max(height) / part >= to.0.max(to.1)
    });
    let (opened, from) = if let Some((_, scale)) = scale {
        let mut opened = vec![0; decoder.scaled_output_buffer_size(scale)?];
        decoder.decode_scaled_into(scale, &mut opened).ok()?;
        (opened, decoder.scaled_dimensions(scale)?)
    } else {
        (decoder.decode().ok()?, (width, height))
    };
    let mut small = Shrink::new(from, to);
    for row in opened.chunks_exact(from.0 * 3) {
        small.add(row.chunks_exact(3).map(|p| [p[0], p[1], p[2]]));
    }
    small.is_whole().then_some(small)
}

/// Whether a photo says that it is to be shown turned or mirrored.
fn is_turned(exif: &[u8]) -> bool {
    let is_little = exif.starts_with(b"II");
    let number = |at: usize, length: usize| -> Option<usize> {
        let bytes = exif.get(at..at.checked_add(length)?)?;
        let add = |sum: usize, byte: &u8| sum << 8 | usize::from(*byte);
        Some(if is_little {
            bytes.iter().rev().fold(0, add)
        } else {
            bytes.iter().fold(0, add)
        })
    };
    let orientation = || {
        let entries = number(4, 4)?;
        let count = number(entries, 2)?;
        let entry = (0..count)
            .map(|i| entries + 2 + i * 12)
            .find(|at| number(*at, 2) == Some(0x112))?;
        number(entry + 8, 2)
    };
    orientation().is_some_and(|orientation| orientation > 1)
}

fn from_png(picture: &[u8], wanted: Wanted) -> Option<Shrink> {
    let mut decoder = png::Decoder::new(std::io::Cursor::new(picture));
    decoder.set_transformations(Transformations::EXPAND | Transformations::STRIP_16);
    let mut reader = decoder.read_info().ok()?;
    if reader.info().interlaced {
        return None;
    }
    let from = (
        usize::try_from(reader.info().width).ok()?,
        usize::try_from(reader.info().height).ok()?,
    );
    let mut small = Shrink::new(from, fitting(from.0, from.1, wanted)?);
    let is_sample = matches!(wanted, Wanted::Sample(_));
    let (color, depth) = reader.output_color_type();
    if depth != BitDepth::Eight {
        return None;
    }
    while let Some(row) = reader.next_row().ok()? {
        let row = row.data();
        // A see-through picture stays as it is, since the copy could not be.
        match color {
            ColorType::Rgb => small.add(row.chunks_exact(3).map(|p| [p[0], p[1], p[2]])),
            ColorType::Rgba if row.chunks_exact(4).all(|p| p[3] == 255) => {
                small.add(row.chunks_exact(4).map(|p| [p[0], p[1], p[2]]));
            }
            ColorType::Rgba if is_sample => {
                small.add(
                    row.chunks_exact(4)
                        .map(|p| on_black([p[0], p[1], p[2]], p[3])),
                );
            }
            ColorType::Grayscale => small.add(row.iter().map(|p| [*p; 3])),
            ColorType::GrayscaleAlpha if row.chunks_exact(2).all(|p| p[1] == 255) => {
                small.add(row.chunks_exact(2).map(|p| [p[0]; 3]));
            }
            ColorType::GrayscaleAlpha if is_sample => {
                small.add(row.chunks_exact(2).map(|p| on_black([p[0]; 3], p[1])));
            }
            _ => return None,
        }
    }
    small.is_whole().then_some(small)
}

fn on_black(pixel: [u8; 3], alpha: u8) -> [u8; 3] {
    pixel.map(|part| (u16::from(part) * u16::from(alpha) / 255) as u8)
}

fn from_webp(picture: &[u8], wanted: Wanted) -> Option<Shrink> {
    let mut decoder = image_webp::WebPDecoder::new(std::io::Cursor::new(picture)).ok()?;
    let (width, height) = decoder.dimensions();
    let from = (usize::try_from(width).ok()?, usize::try_from(height).ok()?);
    let has_alpha = decoder.has_alpha();
    let most = match wanted {
        Wanted::Copy(_) if has_alpha || decoder.is_animated() => return None,
        Wanted::Copy(_) => MOST_PIXELS_AT_ONCE,
        Wanted::Sample(_) => MOST_PIXELS_TO_SAMPLE,
    };
    if from.0.checked_mul(from.1)? > most {
        return None;
    }
    let mut opened = vec![0; decoder.output_buffer_size()?];
    decoder.read_image(&mut opened).ok()?;
    let mut small = Shrink::new(from, fitting(from.0, from.1, wanted)?);
    if has_alpha {
        for row in opened.chunks_exact(from.0 * 4) {
            small.add(
                row.chunks_exact(4)
                    .map(|p| on_black([p[0], p[1], p[2]], p[3])),
            );
        }
    } else {
        for row in opened.chunks_exact(from.0 * 3) {
            small.add(row.chunks_exact(3).map(|p| [p[0], p[1], p[2]]));
        }
    }
    small.is_whole().then_some(small)
}

/// Makes a picture smaller, a row at a time: each new pixel is the average of all it covers.
struct Shrink {
    from: (usize, usize),
    to: (usize, usize),
    /// The rows taken so far.
    rows: usize,
    /// One row, already as narrow as the new picture.
    narrow: Vec<[u64; 3]>,
    /// The rows that make up the next one of the new picture.
    sums: Vec<[u64; 3]>,
    made: Vec<u8>,
}

impl Shrink {
    fn new(from: (usize, usize), to: (usize, usize)) -> Self {
        Self {
            from,
            to,
            rows: 0,
            narrow: vec![[0; 3]; to.0],
            sums: vec![[0; 3]; to.0],
            made: Vec::with_capacity(to.0 * to.1 * 3),
        }
    }

    fn is_whole(&self) -> bool {
        self.made.len() == self.to.0 * self.to.1 * 3
    }

    // Measured in units that both sizes divide evenly: an old pixel is as wide as the new picture
    // has pixels, and the other way round.
    fn add(&mut self, row: impl Iterator<Item = [u8; 3]>) {
        if self.is_whole() {
            return;
        }
        self.narrow.fill([0; 3]);
        let (old, new) = (self.to.0, self.from.0);
        for (x, pixel) in row.enumerate().take(self.from.0) {
            let (start, end) = (x * old, (x + 1) * old);
            let place = start / new;
            let next = (place + 1) * new;
            let here = end.min(next) - start;
            weigh(&mut self.narrow[place], pixel.map(u64::from), here);
            if end > next {
                weigh(
                    &mut self.narrow[place + 1],
                    pixel.map(u64::from),
                    end - next,
                );
            }
        }
        let (old, new) = (self.to.1, self.from.1);
        let (start, end) = (self.rows * old, (self.rows + 1) * old);
        let next = (start / new + 1) * new;
        self.rows += 1;
        self.add_narrow(end.min(next) - start);
        if end >= next {
            self.finish_row();
            if end > next {
                self.add_narrow(end - next);
            }
        }
    }

    fn add_narrow(&mut self, weight: usize) {
        for (sum, pixel) in self.sums.iter_mut().zip(&self.narrow) {
            weigh(sum, *pixel, weight);
        }
    }

    fn finish_row(&mut self) {
        let whole = (self.from.0 * self.from.1) as u64;
        for sum in &mut self.sums {
            let pixel = sum.map(|part| u8::try_from((part + whole / 2) / whole).unwrap_or(255));
            self.made.extend_from_slice(&pixel);
            *sum = [0; 3];
        }
    }
}

fn weigh(sum: &mut [u64; 3], pixel: [u64; 3], weight: usize) {
    for (sum, part) in sum.iter_mut().zip(pixel) {
        *sum += part * weight as u64;
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Noise, which takes up much room, dark on the left half and light on the right.
    fn noise(width: usize, height: usize) -> Vec<u8> {
        let mut seed = 7_u32;
        let mut pixels = Vec::new();
        for i in 0..width * height {
            for _ in 0..3 {
                seed = seed.wrapping_mul(1_664_525).wrapping_add(1_013_904_223);
                let base = if i % width < width / 2 { 0 } else { 191 };
                pixels.push(base + (seed >> 26) as u8);
            }
        }
        pixels
    }

    fn jpeg(width: u16, height: u16) -> Vec<u8> {
        let mut file = Vec::new();
        jpeg_encoder::Encoder::new(&mut file, 95)
            .encode(
                &noise(width.into(), height.into()),
                width,
                height,
                jpeg_encoder::ColorType::Rgb,
            )
            .expect("encode");
        file
    }

    fn png(width: u32, height: u32, alpha: Option<u8>) -> Vec<u8> {
        let mut pixels = noise(width as usize, height as usize);
        if let Some(alpha) = alpha {
            pixels = pixels
                .chunks_exact(3)
                .flat_map(|p| [p[0], p[1], p[2], alpha])
                .collect();
        }
        let mut file = Vec::new();
        let mut encoder = png::Encoder::new(&mut file, width, height);
        encoder.set_color(alpha.map_or(ColorType::Rgb, |_| ColorType::Rgba));
        let mut writer = encoder.write_header().expect("header");
        writer.write_image_data(&pixels).expect("pixels");
        writer.finish().expect("end");
        file
    }

    fn opened(copy: &[u8]) -> ((usize, usize), Vec<u8>) {
        let mut decoder = JpegDecoder::new(ZCursor::new(copy));
        let pixels = decoder.decode().expect("decode");
        (decoder.dimensions().expect("size"), pixels)
    }

    fn is_dark_then_light(((width, height), pixels): &((usize, usize), Vec<u8>)) -> bool {
        let at = |x: usize| pixels[(height / 2 * width + x) * 3];
        at(width / 4) < 80 && at(width * 3 / 4) > 170
    }

    #[test]
    fn every_kind_is_made_to_fit() {
        for (picture, size) in [
            (jpeg(1000, 1000), (240, 240)),
            (jpeg(1600, 900), (427, 240)),
            (jpeg(300, 300), (240, 240)),
            (png(700, 700, None), (240, 240)),
            (png(400, 700, Some(255)), (240, 420)),
        ] {
            let copy = small_copy(&picture, 240).expect("a copy");
            let opened = opened(&copy);
            assert_eq!(opened.0, size);
            assert!(is_dark_then_light(&opened));
            assert!(copy.len() < picture.len());
        }
    }

    #[test]
    fn a_sample_keeps_the_colours_of_any_cover() {
        for (picture, size) in [
            (jpeg(1600, 900), (16, 16)),
            (jpeg(40, 10), (16, 10)),
            (png(700, 700, Some(255)), (16, 16)),
        ] {
            let made = sample(&picture, 16).expect("a sample");
            assert!(made.len() < 2000);
            let mut reader = png::Decoder::new(std::io::Cursor::new(made))
                .read_info()
                .expect("png");
            let mut pixels = vec![0; reader.output_buffer_size().expect("size")];
            let info = reader.next_frame(&mut pixels).expect("pixels");
            assert_eq!((info.width, info.height), size);
            let across = (info.width as usize, info.height as usize);
            assert!(is_dark_then_light(&(across, pixels)));
        }
        // A copy of it could not be see-through, but its colours can be told.
        assert!(sample(&png(700, 700, Some(120)), 16).is_some());
        assert!(sample(b"not a picture", 16).is_none());
        assert!(sample(&jpeg(40, 40), 0).is_none());
    }

    #[test]
    fn what_a_copy_would_spoil_is_left_alone() {
        assert!(small_copy(&png(700, 700, Some(120)), 240).is_none());
        assert!(small_copy(&jpeg(40, 40), 240).is_none());
        assert!(small_copy(&[0; 40_000], 240).is_none());
        assert!(small_copy(&jpeg(600, 600)[..30_000], 0).is_none());
    }

    #[test]
    fn a_turned_photo_is_seen() {
        let exif = |orientation: u8| {
            let mut exif = b"II*\0\x08\0\0\0\x01\0\x12\x01\x03\0\x01\0\0\0".to_vec();
            exif.extend([orientation, 0, 0, 0]);
            exif
        };
        assert!(!is_turned(&exif(1)));
        assert!(is_turned(&exif(6)));
        assert!(!is_turned(b"II"));
    }

    #[test]
    fn averages_are_exact() {
        let mut small = Shrink::new((3, 3), (2, 2));
        for row in [[0, 90, 180], [90, 90, 90], [180, 90, 0]] {
            small.add(row.into_iter().map(|p| [p; 3]));
        }
        assert!(small.is_whole());
        let made: Vec<u8> = small.made.chunks_exact(3).map(|p| p[0]).collect();
        assert_eq!(made, [50, 130, 130, 50]);
    }
}
