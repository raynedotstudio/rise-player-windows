//! The colours the visualiser draws in when it does not use its own.

use crate::colour::Colour;
use crate::imaging::{BgraImage, Rgb};
use crate::pictures::sample_colours;

const MOST: usize = 8;

/// Shades of one colour: lighter, darker and stronger.
pub fn of_accent(accent: Rgb) -> Vec<Colour> {
    const VALUES: [f64; MOST] = [1.0, 0.85, 0.7, 0.55, 1.0, 0.8, 0.6, 0.4];
    const SATURATIONS: [f64; MOST] = [1.0, 0.9, 1.0, 0.85, 0.6, 0.7, 0.5, 0.8];
    let (hue, saturation, value) = hsv(accent);
    let shades = VALUES.iter().zip(SATURATIONS).enumerate();
    shades
        .map(|(i, (v, s))| {
            let lift = if i >= 4 { 0.15 } else { 0.0 };
            let value = (value * v + lift).clamp(0.25, 1.0);
            Colour(from_hsv(hue, (saturation * s).max(0.2), value))
        })
        .collect()
}

/// The colours in some text such as `#RRGGBB` or `#AARRGGBB`.
pub fn of_text(colours: &[String]) -> Vec<Colour> {
    let known = colours.iter().filter_map(|text| {
        let text = text.trim_start_matches('#');
        let text = if text.len() == 8 {
            text.get(2..)?
        } else {
            text
        };
        let is_colour = text.len() == 6 && text.bytes().all(|b| b.is_ascii_hexdigit());
        let value = u32::from_str_radix(text, 16).ok().filter(|_| is_colour)?;
        Some(Colour::from(value))
    });
    known.take(MOST).collect()
}

/// The main colours of a small picture, the most common first. Greys only count when there is
/// nothing else.
pub fn of_picture(picture: &BgraImage<'_>) -> Vec<Colour> {
    main_of(
        (0..picture.height())
            .flat_map(|y| (0..picture.width()).map(move |x| picture.pixel(x, y)))
            .map(|(b, g, r, _)| [r, g, b])
            .collect(),
    )
}

/// The same of a cover, as it is in its file. None when that cannot be read.
pub fn of_cover(cover: &[u8]) -> Vec<Colour> {
    // Only its main colours matter.
    const SIDE: u32 = 16;
    main_of(sample_colours(cover, SIDE).unwrap_or_default())
}

fn main_of(all: Vec<[u8; 3]>) -> Vec<Colour> {
    let is_lively = |c: &&[u8; 3]| {
        let (most, least) = (c[0].max(c[1]).max(c[2]), c[0].min(c[1]).min(c[2]));
        most > 35 && most - least > 20
    };
    let lively: Vec<[u8; 3]> = all.iter().filter(is_lively).copied().collect();
    let samples = if lively.is_empty() { all } else { lively };
    let samples: Vec<_> = samples.iter().map(|c| c.map(f64::from)).collect();
    clusters(&samples)
        .into_iter()
        .map(|[r, g, b]| {
            let (r, g, b) = (r as u8, g as u8, b as u8);
            Colour(Rgb { r, g, b })
        })
        .collect()
}

/// The middles of the groups the samples fall into (k-means), the largest group first.
fn clusters(samples: &[[f64; 3]]) -> Vec<[f64; 3]> {
    const ROUNDS: usize = 8;
    let count = MOST.min(samples.len());
    let mut centres: Vec<_> = (0..count)
        .map(|c| (samples[c * samples.len() / count], 0_usize))
        .collect();
    for _ in 0..ROUNDS {
        let mut sums = vec![([0.0; 3], 0_usize); count];
        for sample in samples {
            let distance = |centre: &[f64; 3]| -> f64 {
                let parts = sample.iter().zip(centre);
                parts.map(|(a, b)| (a - b) * (a - b)).sum()
            };
            let mut nearest = (f64::MAX, 0);
            for (place, (centre, _)) in centres.iter().enumerate() {
                let distance = distance(centre);
                if distance < nearest.0 {
                    nearest = (distance, place);
                }
            }
            let (sum, size) = &mut sums[nearest.1];
            for (sum, part) in sum.iter_mut().zip(sample) {
                *sum += part;
            }
            *size += 1;
        }
        for ((centre, size), (sum, new_size)) in centres.iter_mut().zip(sums) {
            *size = new_size;
            if new_size > 0 {
                *centre = sum.map(|part| part / new_size as f64);
            }
        }
    }
    centres.retain(|(_, size)| *size > 0);
    centres.sort_by_key(|(_, size)| std::cmp::Reverse(*size));
    centres.into_iter().map(|(centre, _)| centre).collect()
}

/// Hue in degrees, then saturation and value from 0 to 1.
fn hsv(colour: Rgb) -> (f64, f64, f64) {
    let [r, g, b] = [colour.r, colour.g, colour.b].map(|c| f64::from(c) / 255.0);
    let (most, least) = (r.max(g).max(b), r.min(g).min(b));
    let spread = most - least;
    if spread <= 0.0 {
        return (0.0, 0.0, most);
    }
    // The strongest part is one of the three, exactly.
    let hue = if r >= most {
        (g - b) / spread
    } else if g >= most {
        (b - r) / spread + 2.0
    } else {
        (r - g) / spread + 4.0
    };
    ((hue * 60.0).rem_euclid(360.0), spread / most, most)
}

/// `hue` is in degrees, from 0 up to 360.
pub(super) fn from_hsv(hue: f64, saturation: f64, value: f64) -> Rgb {
    let strong = value * saturation;
    let middle = strong * (1.0 - ((hue / 60.0) % 2.0 - 1.0).abs());
    let (r, g, b) = match hue {
        h if h < 60.0 => (strong, middle, 0.0),
        h if h < 120.0 => (middle, strong, 0.0),
        h if h < 180.0 => (0.0, strong, middle),
        h if h < 240.0 => (0.0, middle, strong),
        h if h < 300.0 => (middle, 0.0, strong),
        _ => (strong, 0.0, middle),
    };
    let part = |part: f64| ((part + (value - strong)) * 255.0) as u8;
    Rgb {
        r: part(r),
        g: part(g),
        b: part(b),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn numbers(colours: Vec<Colour>) -> Vec<u32> {
        colours.into_iter().map(u32::from).collect()
    }

    #[test]
    fn text_that_is_no_colour_is_passed_over() {
        let text = ["#FF0000", "#8000FF00", "blue", "#+12345", "", "ééé"].map(str::to_owned);
        assert_eq!(numbers(of_text(&text)), [0xFF_0000, 0x00_FF00]);
    }

    #[test]
    fn an_accent_gives_shades_of_its_hue() {
        let shades = of_accent(Rgb { r: 255, g: 0, b: 0 });
        assert_eq!(shades.len(), MOST);
        assert_eq!(u32::from(shades[0]), 0xFF_0000);
        assert!(shades.iter().all(|Colour(c)| c.r > c.g && c.g == c.b));
    }

    #[test]
    fn the_most_common_colour_comes_first() {
        let red = [0, 0, 200, 255];
        let blue = [200, 0, 0, 255];
        let grey = [90, 90, 90, 255];
        let pixels = [blue, red, red, grey, red, blue, grey, red].concat();
        let picture = BgraImage::new(&pixels, 4, 2).expect("a picture");
        assert_eq!(numbers(of_picture(&picture)), [0xC8_0000, 0x00_00C8]);
        let pixels = grey.repeat(4);
        let picture = BgraImage::new(&pixels, 2, 2).expect("a picture");
        assert_eq!(numbers(of_picture(&picture)), [0x5A_5A5A]);
    }
}
