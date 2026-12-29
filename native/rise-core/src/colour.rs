//! The colours the app takes from artwork: page backgrounds, tints and the accent palette.
//!
//! Lightness is changed in Oklab, where equal steps look equal, so every hue ends up as readable as
//! any other.

use std::collections::HashMap;

use serde::{Deserialize, Serialize};

use crate::imaging::{BgraImage, Rgb};

const MIN_ALPHA: u8 = 128;
/// What has less difference between its channels is as good as grey.
const MIN_CHROMA: u8 = 20;
const LIGHT_TINT: f64 = 0.8;
const DARK_SHADE: f64 = 0.6;

const BLACK: Rgb = Rgb { r: 0, g: 0, b: 0 };
const WHITE: Rgb = Rgb {
    r: 255,
    g: 255,
    b: 255,
};

/// Crosses to the shells as `0xRRGGBB`.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(from = "u32", into = "u32")]
pub struct Colour(pub Rgb);

impl From<u32> for Colour {
    fn from(value: u32) -> Self {
        let [_, r, g, b] = value.to_be_bytes();
        Self(Rgb { r, g, b })
    }
}

impl From<Colour> for u32 {
    fn from(Colour(Rgb { r, g, b }): Colour) -> Self {
        Self::from_be_bytes([0, r, g, b])
    }
}

/// The sum of some pixels.
#[derive(Default, Clone, Copy)]
struct Sum {
    r: u64,
    g: u64,
    b: u64,
    count: u64,
}

impl Sum {
    fn add(&mut self, c: Rgb) {
        self.r += u64::from(c.r);
        self.g += u64::from(c.g);
        self.b += u64::from(c.b);
        self.count += 1;
    }

    fn average(&self) -> Option<Rgb> {
        let of = |sum: u64| sum.checked_div(self.count).map(|v| v as u8);
        Some(Rgb {
            r: of(self.r)?,
            g: of(self.g)?,
            b: of(self.b)?,
        })
    }
}

fn chroma(c: Rgb) -> u8 {
    c.r.max(c.g).max(c.b) - c.r.min(c.g).min(c.b)
}

fn coloured_pixels<'a>(image: &'a BgraImage<'_>) -> impl Iterator<Item = Rgb> + 'a {
    let rows = 0..image.height();
    rows.flat_map(move |y| (0..image.width()).map(move |x| image.pixel(x, y)))
        .filter(|&(.., alpha)| alpha >= MIN_ALPHA)
        .map(|(b, g, r, _)| Rgb { r, g, b })
        .filter(|&c| chroma(c) >= MIN_CHROMA)
}

/// A deep shade of what a picture is like overall, for a page background white text is read on.
/// `None` for a picture without colour.
pub fn page_background(image: &BgraImage<'_>) -> Option<Rgb> {
    let mut sum = Sum::default();
    coloured_pixels(image).for_each(|c| sum.add(c));
    let shade = Oklab::from(sum.average()?);
    Some(shade.at((shade.l * 0.45 + 0.16).clamp(0.22, 0.38)))
}

/// The liveliest colour in a picture that there is a fair amount of. `None` for a picture without
/// colour.
pub fn accent(image: &BgraImage<'_>) -> Option<Rgb> {
    // Kept in the order they are first seen, so a tie always goes the same way.
    let mut sums: Vec<Sum> = Vec::new();
    let mut places: HashMap<(u8, u8, u8), usize> = HashMap::new();
    let mut total = 0u64;
    for c in coloured_pixels(image) {
        let place = *places
            .entry((c.r >> 3, c.g >> 3, c.b >> 3))
            .or_insert(sums.len());
        if place == sums.len() {
            sums.push(Sum::default());
        }
        sums[place].add(c);
        total += 1;
    }

    let mut best: Option<(f64, Rgb)> = None;
    for sum in sums {
        let Some(c) = sum.average() else { continue };
        let spread = f64::from(chroma(c));
        let saturation = spread / f64::from(c.r.max(c.g).max(c.b).max(1));
        let weight = sum.count as f64 / total as f64;
        let score = spread / 255.0 * saturation * (0.4 + weight.sqrt());
        if best.map_or(true, |(top, _)| score > top) {
            best = Some((score, c));
        }
    }
    best.map(|(_, c)| c)
}

/// How much of a picture's colour its tints have.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Tone {
    Soft,
    #[default]
    Normal,
    Vivid,
}

impl Tone {
    /// The same colour as light as it was, with less or more of its hue.
    fn of(self, source: Rgb) -> Rgb {
        let strength = match self {
            Self::Soft => 0.45,
            Self::Normal => return source,
            Self::Vivid => 1.6,
        };
        let shade = Oklab::from(source);
        Oklab {
            a: shade.a * strength,
            b: shade.b * strength,
            ..shade
        }
        .at(shade.l)
    }
}

/// A page's colours in one theme.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
pub struct PageColours {
    pub background: Colour,
    pub text: Colour,
}

/// A pale tint with black text for the light theme, a deep shade with white text for the dark one.
pub fn page_colours(source: Rgb, light_theme: bool, tone: Tone) -> PageColours {
    let source = tone.of(source);
    let (toward, amount, text) = if light_theme {
        (WHITE, LIGHT_TINT, BLACK)
    } else {
        (BLACK, DARK_SHADE, WHITE)
    };
    let mix = |from: u8, to: u8| {
        let (from, to) = (f64::from(from), f64::from(to));
        (from + (to - from) * amount) as u8
    };
    PageColours {
        background: Colour(Rgb {
            r: mix(source.r, toward.r),
            g: mix(source.g, toward.g),
            b: mix(source.b, toward.b),
        }),
        text: Colour(text),
    }
}

/// Whether a colour is seen as light, and so goes with the light theme.
pub fn is_light(c: Rgb) -> bool {
    0.299 * f64::from(c.r) + 0.587 * f64::from(c.g) + 0.114 * f64::from(c.b) >= 128.0
}

/// The tint behind a bar that shows what is playing; plain grey without a colour to go by.
pub fn bar_tint(source: Option<Rgb>, light_theme: bool, tone: Tone) -> Rgb {
    let Some(source) = source else {
        let grey = if light_theme { 240 } else { 32 };
        return Rgb {
            r: grey,
            g: grey,
            b: grey,
        };
    };
    let shade = Oklab::from(tone.of(source));
    shade.at(if light_theme {
        (shade.l + 0.22).clamp(0.78, 0.88)
    } else {
        (shade.l - 0.08).clamp(0.22, 0.36)
    })
}

/// The shades of an accent colour: deeper ones for the light theme, brighter ones for the dark.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct AccentShades {
    pub light1: Colour,
    pub light2: Colour,
    pub light3: Colour,
    pub dark1: Colour,
    pub dark2: Colour,
    pub dark3: Colour,
}

pub fn accent_shades(base: Rgb) -> AccentShades {
    let shade = Oklab::from(base);
    let at = |change: f64, least: f64, most: f64| {
        Colour(shade.at((shade.l + change).clamp(least, most)))
    };
    AccentShades {
        light1: at(0.10, 0.68, 0.84),
        light2: at(0.20, 0.76, 0.88),
        light3: at(0.26, 0.82, 0.92),
        dark1: at(-0.045, 0.30, 0.53),
        dark2: at(-0.09, 0.25, 0.48),
        dark3: at(-0.14, 0.20, 0.42),
    }
}

#[derive(Debug, Clone, Copy)]
struct Oklab {
    l: f64,
    a: f64,
    b: f64,
}

impl From<Rgb> for Oklab {
    fn from(c: Rgb) -> Self {
        let linear = |channel: u8| crate::imaging::srgb_to_linear(f64::from(channel) / 255.0);
        let (r, g, b) = (linear(c.r), linear(c.g), linear(c.b));
        let l = (0.412_221_470_8 * r + 0.536_332_536_3 * g + 0.051_445_992_9 * b).cbrt();
        let m = (0.211_903_498_2 * r + 0.680_699_545_1 * g + 0.107_396_956_6 * b).cbrt();
        let s = (0.088_302_461_9 * r + 0.281_718_837_6 * g + 0.629_978_700_5 * b).cbrt();
        Self {
            l: 0.210_454_255_3 * l + 0.793_617_785_0 * m - 0.004_072_046_8 * s,
            a: 1.977_998_495_1 * l - 2.428_592_205_0 * m + 0.450_593_709_9 * s,
            b: 0.025_904_037_1 * l + 0.782_771_766_2 * m - 0.808_675_766_0 * s,
        }
    }
}

impl Oklab {
    /// The same colour this light. What no screen can show is made paler rather than clipped, which
    /// would shift its hue.
    fn at(&self, lightness: f64) -> Rgb {
        let linear = |strength: f64| {
            let (a, b) = (self.a * strength, self.b * strength);
            let l = (lightness + 0.396_337_777_4 * a + 0.215_803_757_3 * b).powi(3);
            let m = (lightness - 0.105_561_345_8 * a - 0.063_854_172_8 * b).powi(3);
            let s = (lightness - 0.089_484_177_5 * a - 1.291_485_548_0 * b).powi(3);
            [
                4.076_741_662_1 * l - 3.307_711_591_3 * m + 0.230_969_929_2 * s,
                -1.268_438_004_6 * l + 2.609_757_401_1 * m - 0.341_319_396_5 * s,
                -0.004_196_086_3 * l - 0.703_418_614_7 * m + 1.707_614_701_0 * s,
            ]
        };
        let (mut least, mut most) = (0.0, 1.0);
        for _ in 0..12 {
            let middle = (least + most) * 0.5;
            let shown = linear(middle)
                .iter()
                .all(|channel| (-0.001..=1.001).contains(channel));
            if shown {
                least = middle;
            } else {
                most = middle;
            }
        }
        let [r, g, b] = linear(least).map(|channel| {
            let channel = channel.clamp(0.0, 1.0);
            let encoded = if channel <= 0.003_130_8 {
                12.92 * channel
            } else {
                1.055 * channel.powf(1.0 / 2.4) - 0.055
            };
            (encoded * 255.0).round() as u8
        });
        Rgb { r, g, b }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn rgb(value: u32) -> Rgb {
        Colour::from(value).0
    }

    fn hex(c: Rgb) -> String {
        format!("{:06x}", u32::from(Colour(c)))
    }

    fn picture(parts: &[(u32, usize)]) -> Vec<u8> {
        parts
            .iter()
            .flat_map(|&(argb, count)| argb.to_le_bytes().repeat(count))
            .collect()
    }

    fn look<T>(parts: &[(u32, usize)], at: impl Fn(&BgraImage<'_>) -> T) -> T {
        let pixels = picture(parts);
        at(&BgraImage::new(&pixels, pixels.len() / 4, 1).expect("image"))
    }

    // The values these had in the Windows app before the code moved here.
    #[test]
    fn shades_are_those_the_app_always_had() {
        let shades = accent_shades(rgb(0x0000_78D4));
        let all = [
            shades.light1,
            shades.light2,
            shades.light3,
            shades.dark1,
            shades.dark2,
            shades.dark3,
        ];
        assert_eq!(
            all.map(|c| hex(c.0)),
            ["3a9bfa", "76b8ff", "9ccbff", "006bbf", "005ea9", "004e8e"]
        );
        assert_eq!(
            hex(bar_tint(Some(rgb(0x00E8_1123)), true, Tone::Normal)),
            "ffa59c"
        );
        assert_eq!(
            hex(bar_tint(Some(rgb(0x00E8_1123)), false, Tone::Normal)),
            "790009"
        );
        assert_eq!(hex(bar_tint(None, true, Tone::Vivid)), "f0f0f0");
        assert_eq!(hex(bar_tint(None, false, Tone::Soft)), "202020");
    }

    #[test]
    fn a_page_goes_with_its_theme() {
        let light = page_colours(rgb(0x0064_3219), true, Tone::Normal);
        assert_eq!(
            (hex(light.background.0), hex(light.text.0)),
            ("e0d6d1".into(), "000000".into())
        );
        let dark = page_colours(rgb(0x0064_3219), false, Tone::Normal);
        assert_eq!(
            (hex(dark.background.0), hex(dark.text.0)),
            ("28140a".into(), "ffffff".into())
        );
        assert!(is_light(rgb(0x00FF_FF00)) && !is_light(rgb(0x0000_00FF)));
    }

    #[test]
    fn the_accent_is_lively_and_the_background_deep() {
        // Mostly grey, some dull brown, a little bright red.
        let parts = [
            (0xFF80_8080, 60),
            (0xFF64_503C, 30),
            (0xFFE6_1E1E, 8),
            (0x0000_FF00, 40),
        ];
        assert_eq!(look(&parts, accent).map(hex).as_deref(), Some("e61e1e"));
        assert_eq!(
            look(&parts, page_background).map(hex).as_deref(),
            Some("632c1d")
        );
        let grey = [(0xFF80_8080, 60), (0xFF10_1010, 9)];
        assert_eq!(look(&grey, accent), None);
        assert_eq!(look(&grey, page_background), None);
    }

    #[test]
    fn a_tone_changes_how_much_colour_there_is_and_not_how_light_it_is() {
        let brown = rgb(0x0064_3219);
        let (soft, vivid) = (Tone::Soft.of(brown), Tone::Vivid.of(brown));
        assert!(chroma(soft) < chroma(brown) && chroma(brown) < chroma(vivid));
        for toned in [soft, vivid] {
            assert!((Oklab::from(toned).l - Oklab::from(brown).l).abs() < 0.02);
        }
        let grey = rgb(0x0080_8080);
        assert_eq!(hex(Tone::Vivid.of(grey)), "808080");
    }
}
