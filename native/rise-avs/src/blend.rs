//! Sums of colours. A colour is `0x00RRGGBB`, and all of its parts are worked on at once.

pub(crate) const WHITE: u32 = 0x00FF_FFFF;

const TOP_BITS: u32 = 0x8080_8080;
const LOW_BITS: u32 = 0x7F7F_7F7F;
/// Red and blue. There is room for a product above each.
const RED_BLUE: u32 = 0x00FF_00FF;
const GREEN: u32 = 0x0000_FF00;

#[inline(always)]
pub(crate) fn add(a: u32, b: u32) -> u32 {
    let low = (a & LOW_BITS) + (b & LOW_BITS);
    let over = ((a & b) | ((a | b) & low)) & TOP_BITS;
    let full = (over << 1).wrapping_sub(over >> 7);
    (low ^ ((a ^ b) & TOP_BITS)) | full
}

#[inline(always)]
pub(crate) fn subtract(a: u32, b: u32) -> u32 {
    !add(!a, b)
}

#[inline(always)]
pub(crate) fn max(a: u32, b: u32) -> u32 {
    subtract(a, b).wrapping_add(b)
}

#[inline(always)]
pub(crate) fn min(a: u32, b: u32) -> u32 {
    a.wrapping_sub(subtract(a, b))
}

#[inline(always)]
pub(crate) fn average(a: u32, b: u32) -> u32 {
    ((a >> 1) & LOW_BITS) + ((b >> 1) & LOW_BITS)
}

/// `share` of 255 of `a`, and the rest of `b`. As in Winamp a little is lost each time, which is
/// what makes trails go dark.
#[inline(always)]
pub(crate) fn adjust(a: u32, b: u32, share: u32) -> u32 {
    let rest = 255 - share;
    let red_blue = ((a & RED_BLUE) * share + (b & RED_BLUE) * rest) >> 8;
    let green = ((a >> 8) & 0xFF) * share + ((b >> 8) & 0xFF) * rest;
    (red_blue & RED_BLUE) | (green & GREEN)
}

#[inline(always)]
pub(crate) fn multiply(a: u32, b: u32) -> u32 {
    let red = ((a >> 16) & 0xFF) * ((b >> 16) & 0xFF);
    let green = ((a >> 8) & 0xFF) * ((b >> 8) & 0xFF);
    let blue = (a & 0xFF) * (b & 0xFF);
    ((red << 8) & 0x00FF_0000) | (green & GREEN) | (blue >> 8)
}

/// What is between four pixels. `x` and `y` are parts of 255.
#[inline(always)]
pub(crate) fn between(quad: [u32; 4], x: u32, y: u32) -> u32 {
    adjust(adjust(quad[3], quad[2], x), adjust(quad[1], quad[0], x), y)
}

/// `between` for the pixel at `at` and those right of it and below it.
#[inline(always)]
pub(crate) fn between_at(image: &[u32], width: usize, at: usize, x: u32, y: u32) -> u32 {
    let below = at + width;
    match (image.get(at..at + 2), image.get(below..below + 2)) {
        (Some(&[a, b]), Some(&[c, d])) => between([a, b, c, d], x, y),
        _ => 0,
    }
}

/// The largest part of a colour.
#[inline(always)]
pub(crate) fn depth(colour: u32) -> u32 {
    (colour & 0xFF)
        .max((colour >> 8) & 0xFF)
        .max((colour >> 16) & 0xFF)
}

/// How a colour goes on top of another.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub(crate) enum Mix {
    #[default]
    Replace,
    Average,
    Max,
    Add,
    Subtract,
    SubtractFrom,
    EveryOtherLine,
    EveryOtherPixel,
    Xor,
    /// So many of 255 of what goes on top.
    Adjust(u32),
    Multiply,
    Min,
}

impl Mix {
    /// Which of three ways two switches mean, as in many effects.
    pub fn of_switches(adds: bool, averages: bool) -> Self {
        if adds {
            Self::Add
        } else if averages {
            Self::Average
        } else {
            Self::Replace
        }
    }

    #[inline(always)]
    pub fn one(self, under: u32, over: u32) -> u32 {
        match self {
            Self::Replace | Self::EveryOtherLine | Self::EveryOtherPixel => over,
            Self::Average => average(under, over),
            Self::Max => max(under, over),
            Self::Add => add(under, over),
            Self::Subtract => subtract(under, over),
            Self::SubtractFrom => subtract(over, under),
            Self::Xor => under ^ over,
            Self::Adjust(share) => adjust(over, under, share),
            Self::Multiply => multiply(under, over),
            Self::Min => min(under, over),
        }
    }

    /// Puts one image on another of the same size.
    pub fn image(self, under: &mut [u32], over: &[u32], width: usize) {
        match self {
            Self::Replace => {
                let count = under.len().min(over.len());
                under[..count].copy_from_slice(&over[..count]);
            }
            Self::Average => each(under, over, average),
            Self::Max => each(under, over, max),
            Self::Add => each(under, over, add),
            Self::Subtract => each(under, over, subtract),
            Self::SubtractFrom => each(under, over, |under, over| subtract(over, under)),
            Self::Xor => each(under, over, |under, over| under ^ over),
            Self::Adjust(share) => each(under, over, |under, over| adjust(over, under, share)),
            Self::Multiply => each(under, over, multiply),
            Self::Min => each(under, over, min),
            Self::EveryOtherLine => {
                let rows = under.chunks_exact_mut(width).zip(over.chunks_exact(width));
                for (under, over) in rows.step_by(2) {
                    under.copy_from_slice(over);
                }
            }
            Self::EveryOtherPixel => {
                let rows = under.chunks_exact_mut(width).zip(over.chunks_exact(width));
                for (y, (under, over)) in rows.enumerate() {
                    for (under, over) in under.iter_mut().zip(over).skip(y % 2).step_by(2) {
                        *under = *over;
                    }
                }
            }
        }
    }

    /// Puts one colour on every pixel.
    pub fn colour(self, under: &mut [u32], colour: u32) {
        match self {
            Self::Replace => under.fill(colour),
            Self::Average => every(under, |pixel| average(pixel, colour)),
            Self::Add => every(under, |pixel| add(pixel, colour)),
            _ => every(under, |pixel| self.one(pixel, colour)),
        }
    }
}

#[inline(always)]
pub(crate) fn each(under: &mut [u32], over: &[u32], mix: impl Fn(u32, u32) -> u32) {
    for (under, over) in under.iter_mut().zip(over) {
        *under = mix(*under, *over);
    }
}

#[inline(always)]
pub(crate) fn every(image: &mut [u32], change: impl Fn(u32) -> u32) {
    for pixel in image {
        *pixel = change(*pixel);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn by_part(a: u32, b: u32, sum: impl Fn(i32, i32) -> i32) -> u32 {
        [16, 8, 0].iter().fold(0, |colour, shift| {
            let part = sum((a >> shift & 0xFF) as i32, (b >> shift & 0xFF) as i32);
            colour | (part.clamp(0, 255) as u32) << shift
        })
    }

    #[test]
    fn sums_are_right_for_every_part() {
        let mut seed = 1_u32;
        let mut colour = || {
            seed = seed.wrapping_mul(1_664_525).wrapping_add(1_013_904_223);
            (seed >> 7) & WHITE
        };
        for _ in 0..20_000 {
            let (a, b) = (colour(), colour());
            assert_eq!(add(a, b), by_part(a, b, |a, b| a + b));
            assert_eq!(subtract(a, b), by_part(a, b, |a, b| a - b));
            assert_eq!(max(a, b), by_part(a, b, i32::max));
            assert_eq!(min(a, b), by_part(a, b, i32::min));
            assert_eq!(average(a, b), by_part(a, b, |a, b| a / 2 + b / 2));
            assert_eq!(multiply(a, b), by_part(a, b, |a, b| a * b / 256));
            let share = (a & 0xFF) as i32;
            let mixed = by_part(a, b, |a, b| (a * share + b * (255 - share)) / 256);
            assert_eq!(adjust(a, b, share as u32), mixed);
        }
    }
}
