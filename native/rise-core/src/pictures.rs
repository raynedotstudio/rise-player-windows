//! Small copies of covers. A shell keeps the whole file of every picture it shows in memory, and
//! those of artists and playlists are often a hundred times larger than what is seen of them.

use std::fs;
use std::path::{Path, PathBuf};
use std::sync::Mutex;

use png::{BitDepth, ColorType, Transformations};
use zune_jpeg::zune_core::bytestream::ZCursor;
use zune_jpeg::zune_core::colorspace::ColorSpace;
use zune_jpeg::zune_core::options::DecoderOptions;
use zune_jpeg::{JpegDecoder, JpegScale};

use crate::colour::{accent, page_background, Colour};
use crate::files;
use crate::imaging::{recolour_logo, BgraImage, Rgb};
use crate::tasks::lock;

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

/// Colours are looked for in a copy no larger than this each way.
const COLOUR_SAMPLE: u32 = 64;
/// Behind a page whose picture has no colour to go by, or could not be read.
const NO_COLOUR: Rgb = Rgb {
    r: 32,
    g: 32,
    b: 32,
};

/// What a colour is wanted for.
#[derive(Debug, Clone, Copy, PartialEq, Eq, serde::Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum ColourFor {
    /// The background of a page; dark grey when the picture has no colour.
    Page,
    /// The liveliest there is, if any.
    Accent,
}

impl ColourFor {
    /// What to use without a picture.
    pub fn otherwise(self) -> Option<Colour> {
        (self == Self::Page).then_some(Colour(NO_COLOUR))
    }

    /// The colour of a picture file's content.
    pub fn of(self, picture: &[u8]) -> Option<Colour> {
        let found = colour_sample(picture).and_then(|(pixels, width, height)| {
            let image = BgraImage::new(&pixels, width, height)?;
            match self {
                Self::Page => page_background(&image),
                Self::Accent => accent(&image),
            }
        });
        found.map(Colour).or_else(|| self.otherwise())
    }
}

/// The accent of the picture that was last asked about, which several parts of the app want of each
/// song. They wait for one another, so that it is only worked out once.
pub fn playing_accent(picture: &[u8]) -> Option<Colour> {
    static LAST: Mutex<Option<(String, Option<Colour>)>> = Mutex::new(None);
    if picture.is_empty() {
        return None;
    }
    let name = files::name_for_bytes(picture);
    let mut last = lock(&LAST);
    match &*last {
        Some((known, colour)) if *known == name => *colour,
        _ => {
            let colour = ColourFor::Accent.of(picture);
            *last = Some((name, colour));
            colour
        }
    }
}

/// A small copy as BGRA with its width and height. How see-through each part is stays in it, so that
/// what cannot be seen has no say.
fn colour_sample(picture: &[u8]) -> Option<(Vec<u8>, usize, usize)> {
    if let Some(whole) = Whole::see_through(picture) {
        return Some(whole.sample(COLOUR_SAMPLE as usize));
    }
    let small = shrink(picture, Wanted::Sample(COLOUR_SAMPLE))?;
    let pixels = small.made.chunks_exact(3);
    let pixels = pixels.flat_map(|p| [p[2], p[1], p[0], 255]).collect();
    Some((pixels, small.to.0, small.to.1))
}

/// An opened picture, as red, green, blue and how solid it is.
struct Whole {
    pixels: Vec<u8>,
    width: usize,
    height: usize,
}

impl Whole {
    /// Opens a picture that can be see-through, or that comes in no order that suits [`shrink`].
    /// `None` for any other.
    fn see_through(picture: &[u8]) -> Option<Self> {
        if picture.starts_with(b"\x89PNG") {
            Self::from_png(picture)
        } else if picture.starts_with(b"RIFF") {
            Self::from_webp(picture)
        } else {
            None
        }
    }

    fn from_png(picture: &[u8]) -> Option<Self> {
        let mut decoder = png::Decoder::new(std::io::Cursor::new(picture));
        decoder.set_transformations(Transformations::ALPHA | Transformations::STRIP_16);
        let mut reader = decoder.read_info().ok()?;
        let info = reader.info();
        let has_alpha = info.trns.is_some()
            || matches!(info.color_type, ColorType::Rgba | ColorType::GrayscaleAlpha);
        if !has_alpha && !info.interlaced {
            return None;
        }
        let (width, height) = (info.width as usize, info.height as usize);
        if width.checked_mul(height)? > MOST_PIXELS_TO_SAMPLE {
            return None;
        }
        let mut opened = vec![0; reader.output_buffer_size()?];
        let frame = reader.next_frame(&mut opened).ok()?;
        opened.truncate(frame.buffer_size());
        let pixels = match reader.output_color_type() {
            (ColorType::Rgba, BitDepth::Eight) => opened,
            (ColorType::GrayscaleAlpha, BitDepth::Eight) => {
                let pixels = opened.chunks_exact(2);
                pixels.flat_map(|p| [p[0], p[0], p[0], p[1]]).collect()
            }
            _ => return None,
        };
        Self::of(pixels, width, height)
    }

    fn from_webp(picture: &[u8]) -> Option<Self> {
        let mut decoder = image_webp::WebPDecoder::new(std::io::Cursor::new(picture)).ok()?;
        let (width, height) = decoder.dimensions();
        let (width, height) = (width as usize, height as usize);
        if !decoder.has_alpha() || width.checked_mul(height)? > MOST_PIXELS_TO_SAMPLE {
            return None;
        }
        let mut pixels = vec![0; decoder.output_buffer_size()?];
        decoder.read_image(&mut pixels).ok()?;
        Self::of(pixels, width, height)
    }

    fn of(pixels: Vec<u8>, width: usize, height: usize) -> Option<Self> {
        let is_whole = pixels.len() == width.checked_mul(height)?.checked_mul(4)?;
        (is_whole && !pixels.is_empty()).then_some(Self {
            pixels,
            width,
            height,
        })
    }

    /// As BGRA, no larger than `most` each way. Each colour counts for as much as it is solid.
    fn sample(&self, most: usize) -> (Vec<u8>, usize, usize) {
        let (from, to) = (
            (self.width, self.height),
            (self.width.min(most), self.height.min(most)),
        );
        let mut colours = Shrink::new(from, to);
        let mut solid = Shrink::new(from, to);
        for row in self.pixels.chunks_exact(self.width * 4) {
            let pixels = || row.chunks_exact(4);
            colours.add(pixels().map(|p| on_black([p[0], p[1], p[2]], p[3])));
            solid.add(pixels().map(|p| [p[3]; 3]));
        }
        let pixels = colours.made.chunks_exact(3).zip(solid.made.chunks_exact(3));
        let bgra = |(colour, alpha): (&[u8], &[u8])| {
            let whole = u16::from(alpha[0]).max(1);
            let part = |at: usize| (u16::from(colour[at]) * 255 / whole).min(255) as u8;
            [part(2), part(1), part(0), alpha[0]]
        };
        (pixels.flat_map(bgra).collect(), to.0, to.1)
    }

    fn to_png(&self) -> Option<Vec<u8>> {
        let (width, height) = (
            u32::try_from(self.width).ok()?,
            u32::try_from(self.height).ok()?,
        );
        let mut file = Vec::new();
        let mut encoder = png::Encoder::new(&mut file, width, height);
        encoder.set_color(ColorType::Rgba);
        let mut writer = encoder.write_header().ok()?;
        writer.write_image_data(&self.pixels).ok()?;
        writer.finish().ok()?;
        Some(file)
    }
}

/// The file of an artist's logo to show on a light or dark page: the logo itself, or beside it a copy
/// in black or white when it would not stand out.
pub fn logo_for(logo: &Path, on_light: bool) -> PathBuf {
    let mut copy = logo.as_os_str().to_owned();
    copy.push(if on_light { ".black.png" } else { ".white.png" });
    let copy = PathBuf::from(copy);
    if copy.is_file() || recoloured(logo, on_light).is_some_and(|png| keep(&copy, &png)) {
        copy
    } else {
        logo.to_owned()
    }
}

fn keep(file: &Path, content: &[u8]) -> bool {
    files::write_whole(file, content).is_ok()
}

fn recoloured(logo: &Path, on_light: bool) -> Option<Vec<u8>> {
    let mut whole = Whole::see_through(&fs::read(logo).ok()?)?;
    // It only looks at shades of grey, for which it is one whether red or blue comes first.
    recolour_logo(&mut whole.pixels, on_light).then(|| whole.to_png())?
}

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

/// The colours of such a sample, as red, green and blue.
pub(crate) fn sample_colours(picture: &[u8], pixels: u32) -> Option<Vec<[u8; 3]>> {
    let small = shrink(picture, Wanted::Sample(pixels))?;
    Some(
        small
            .made
            .chunks_exact(3)
            .map(|p| [p[0], p[1], p[2]])
            .collect(),
    )
}

/// A drawn picture as the content of a JPEG file. `pixels` are rows of `0xAARRGGBB` from the top down.
pub fn jpeg(pixels: &[u32], width: u32, height: u32) -> Option<Vec<u8>> {
    let (width, height) = (u16::try_from(width).ok()?, u16::try_from(height).ok()?);
    let bytes: Vec<u8> = pixels.iter().flat_map(|p| p.to_le_bytes()).collect();
    let mut file = Vec::new();
    let encoder = jpeg_encoder::Encoder::new(&mut file, QUALITY);
    let encoded = encoder.encode(&bytes, width, height, jpeg_encoder::ColorType::Bgra);
    encoded.ok().map(|()| file)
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

    fn painted(width: u32, height: u32, pixel: impl Fn(u32) -> [u8; 4]) -> Vec<u8> {
        let whole = Whole {
            pixels: (0..width * height)
                .flat_map(|at| pixel(at % width))
                .collect(),
            width: width as usize,
            height: height as usize,
        };
        whole.to_png().expect("a picture")
    }

    #[test]
    fn a_picture_gives_a_colour_for_a_page_and_an_accent() {
        let red = painted(200, 200, |_| [200, 30, 30, 255]);
        let accent = ColourFor::Accent.of(&red).expect("an accent").0;
        assert!(accent.r > 190 && accent.g < 40 && accent.b < 40);
        let page = ColourFor::Page.of(&red).expect("a background").0;
        assert!(page.r > page.g && page.r < accent.r);
        assert_eq!(playing_accent(&red), Some(Colour(accent)));
        assert_eq!(playing_accent(&red), Some(Colour(accent)));
        assert_eq!(playing_accent(b""), None);

        let grey = painted(200, 200, |_| [90, 90, 90, 255]);
        assert_eq!(ColourFor::Accent.of(&grey), None);
        assert_eq!(ColourFor::Page.of(&grey), Some(Colour(NO_COLOUR)));
        assert_eq!(ColourFor::Page.of(b"no picture"), Some(Colour(NO_COLOUR)));
        assert_eq!(ColourFor::Accent.of(b""), None);
    }

    #[test]
    fn what_cannot_be_seen_has_no_colour() {
        let half = painted(100, 100, |x| match x < 50 {
            true => [20, 40, 220, 255],
            false => [220, 40, 20, 0],
        });
        let accent = ColourFor::Accent.of(&half).expect("an accent").0;
        assert!(accent.b > 200 && accent.r < 60, "{accent:?}");
        // One that is only faint keeps its own shade.
        let faint = painted(100, 100, |_| [20, 40, 220, 200]);
        let accent = ColourFor::Accent.of(&faint).expect("an accent").0;
        assert!(accent.b > 210 && accent.r < 30, "{accent:?}");
    }

    #[test]
    fn a_logo_that_would_not_stand_out_gets_a_copy() {
        let folder = std::env::temp_dir().join(format!("rise-logo-{}", std::process::id()));
        fs::create_dir_all(&folder).expect("folder");
        let logo = folder.join("logo.img");
        let white = painted(40, 20, |x| if x < 20 { [255; 4] } else { [9, 9, 9, 0] });
        fs::write(&logo, white).expect("write");

        assert_eq!(logo_for(&logo, false), logo);
        let copy = logo_for(&logo, true);
        assert_eq!(copy, folder.join("logo.img.black.png"));
        let made = Whole::see_through(&fs::read(&copy).expect("read")).expect("a picture");
        assert_eq!((made.width, made.height), (40, 20));
        assert_eq!(made.pixels[..4], [0, 0, 0, 255]);
        assert_eq!(made.pixels[20 * 4 + 3], 0);
        // The copy is there now, so the logo is not opened again.
        fs::write(&logo, b"gone").expect("write");
        assert_eq!(logo_for(&logo, true), copy);
        assert_eq!(logo_for(&logo, false), logo);
        let _ = fs::remove_dir_all(&folder);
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
