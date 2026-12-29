//! Effects that draw a small picture again and again.
//!
//! The pictures were files next to Winamp that a preset only names. Here they are made from the one
//! that came with the effect, in the size and with the edge that the name says.

use rise_eel::Name;

use crate::blend::{self, multiply, Mix, WHITE};
use crate::bytes::Bytes;
use crate::code::{Code, Texts};
use crate::effects::grids::colour_from;
use crate::effects::Effect;
use crate::frame::Frame;

/// The length that a preset has for the name of a file.
const NAME: usize = 260;

/// A blurred disc of 21 by 21, from "avsres_texer_circle_heavyblur_21x21": the right half of its
/// middle line. All of it is round enough to be made from that.
const BLURRED: [u8; 11] = [255, 255, 254, 249, 233, 203, 166, 126, 85, 48, 16];

/// Shades of grey, that an effect gives a colour.
struct Texture {
    width: usize,
    height: usize,
    shades: Vec<u8>,
}

impl Texture {
    fn named(name: &str) -> Self {
        let name = name.to_ascii_lowercase();
        let (width, height) = size_in(&name).unwrap_or((21, 21));
        let has = |word: &str| name.contains(word);
        let mut shades = Vec::with_capacity(width * height);
        for y in 0..height {
            for x in 0..width {
                // How far from the middle, where 1 is the edge.
                let off = |at: usize, side: usize| {
                    ((2 * at + 1) as f32 - side as f32).abs() / side as f32
                };
                let (x, y) = (off(x, width), off(y, height));
                let away = if has("square") { x.max(y) } else { x.hypot(y) };
                let pixels = (1.0 - away) * width as f32 / 2.0;
                let shade = if has("edgeonly") {
                    1.0 - (pixels - 1.0).abs()
                } else if has("sharp") {
                    pixels + 0.5
                } else if has("slightblur") {
                    pixels / 3.0
                } else {
                    let at = away * 10.5;
                    let first = (at as usize).min(10);
                    let next = BLURRED.get(first + 1).copied().unwrap_or(0);
                    let part = at - first as f32;
                    let shade = f32::from(BLURRED[first]) * (1.0 - part) + f32::from(next) * part;
                    if away < 1.05 {
                        shade / 255.0
                    } else {
                        0.0
                    }
                };
                shades.push((shade.clamp(0.0, 1.0) * 255.0) as u8);
            }
        }
        Self {
            width,
            height,
            shades,
        }
    }

    /// Draws it with its middle at `middle`, which is in pixels, so many times as large.
    fn draw(
        &self,
        frame: &mut Frame<'_>,
        middle: (f64, f64),
        size: (f64, f64),
        colour: u32,
        line: &mut Vec<(usize, u32)>,
    ) {
        let across = Side::new(self.width, size.0, middle.0, frame.width);
        let down = Side::new(self.height, size.1, middle.1, frame.height);
        let count = (across.end - across.start) * (down.end - down.start);
        if count == 0 || !frame.may_draw(count) {
            return;
        }
        line.clear();
        line.extend((across.start..across.end).map(|x| across.at(x)));
        let mix = frame.pen.mix;
        let red_blue = colour & 0x00FF_00FF;
        let green = colour & 0xFF00;
        for y in down.start..down.end {
            let (row, part_y) = down.at(y);
            let row_of = |row: usize| &self.shades[row * self.width..][..self.width];
            let (above, below) = (row_of(row), row_of((row + 1).min(self.height - 1)));
            let start = y * frame.width;
            let to = &mut frame.image[start + across.start..start + across.end];
            for (to, (column, part_x)) in to.iter_mut().zip(&*line) {
                let next = (column + 1).min(self.width - 1);
                let between =
                    |a: u8, b: u8, part: u32| u32::from(a) * (256 - part) + u32::from(b) * part;
                let top = between(above[*column], above[next], *part_x);
                let bottom = between(below[*column], below[next], *part_x);
                let shade = (top * (256 - part_y) + bottom * part_y) >> 16;
                let shade = shade + (shade >> 7);
                let red_blue = (red_blue * shade) >> 8 & 0x00FF_00FF;
                let over = red_blue | (green * shade) >> 8 & 0xFF00;
                *to = mix.one(*to, over);
            }
        }
    }
}

/// Where one side of a picture goes on the image, and from what it is taken.
struct Side {
    start: usize,
    end: usize,
    left: f64,
    step: f64,
    count: usize,
    is_mirrored: bool,
}

impl Side {
    fn new(count: usize, size: f64, middle: f64, end: usize) -> Self {
        let last = count.saturating_sub(1) as f64;
        let scale = size.abs();
        let left = middle + 0.5 - last * 0.5 * scale;
        let right = middle + 0.5 + (last - 1.0).max(0.0) * 0.5 * scale;
        // What is not a number becomes 0, and then nothing is drawn.
        let start = left.round().max(0.0) as usize;
        let end = ((right.round() + 1.0).max(0.0) as usize).min(end);
        Self {
            start: start.min(end),
            end,
            left,
            step: (last - 1.0).max(0.0) / (right - left + 1.0),
            count,
            is_mirrored: size < 0.0,
        }
    }

    /// The first of two in the picture, and how much of the second in parts of 256.
    fn at(&self, pixel: usize) -> (usize, u32) {
        let last = (self.count - 1) as f64;
        let at = (0.5 + (pixel as f64 - self.left) * self.step).clamp(0.0, last);
        let at = if self.is_mirrored { last - at } else { at };
        (at as usize, (at.fract() * 256.0) as u32)
    }
}

/// The size at the end of a name, as in "circle_15x15.bmp".
fn size_in(name: &str) -> Option<(usize, usize)> {
    let name = name.strip_suffix(".bmp")?;
    let (_, size) = name.rsplit_once('_')?;
    let (width, height) = size.split_once('x')?;
    let side = |digits: &str| -> Option<usize> {
        let side = digits.parse().ok()?;
        (1..=256).contains(&side).then_some(side)
    };
    Some((side(width)?, side(height)?))
}

/// Draws the picture on every pixel that is not black.
pub(crate) struct Texer {
    texture: Texture,
    adds_to_image: bool,
    is_coloured: bool,
    most: usize,
}

impl Texer {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        bytes.take(16);
        let texture = Texture::named(&bytes.fixed_text(NAME));
        let bits = bytes.int(0);
        Self {
            texture,
            adds_to_image: bits & 3 == 2,
            is_coloured: bits & 12 == 8,
            most: bytes.int(100).clamp(0, 1 << 20) as usize,
        }
    }
}

impl Effect for Texer {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if self.adds_to_image {
            frame.spare.copy_from_slice(frame.image);
        } else {
            frame.spare.fill(0);
        }
        let (width, height) = frame.size();
        let Texture {
            width: wide,
            height: high,
            shades,
        } = &self.texture;
        let mut count = 0;
        for at in 0..frame.image.len() {
            let colour = frame.image[at];
            if colour == 0 {
                continue;
            }
            if count == self.most || !frame.may_draw(wide * high) {
                break;
            }
            count += 1;
            let (x, y) = (at % width, at / width);
            let colour = if self.is_coloured { colour } else { WHITE };
            let skipped = (wide / 2).saturating_sub(x);
            let left = x + skipped - wide / 2;
            let end = width.min(x + wide - wide / 2);
            for (row, shades) in shades.chunks_exact(*wide).enumerate() {
                let y = (y + row).wrapping_sub(high / 2);
                if y >= height {
                    continue;
                }
                let to = &mut frame.spare[y * width + left..y * width + end];
                for (to, shade) in to.iter_mut().zip(&shades[skipped..]) {
                    let grey = u32::from(*shade) * 0x0001_0101;
                    *to = blend::add(*to, multiply(grey, colour));
                }
            }
        }
        frame.turn();
    }
}

/// Draws the picture where a script says.
pub(crate) struct TexerTwo {
    code: Code,
    names: Names,
    texture: Texture,
    is_scaled: bool,
    wraps: bool,
    wraps_once: bool,
    is_coloured: bool,
    line: Vec<(usize, u32)>,
}

struct Names {
    count: Name,
    index: Name,
    place: [Name; 2],
    value: Name,
    beat: Name,
    sides: [Name; 4],
    size: [Name; 2],
    colour: [Name; 3],
    skip: Name,
}

impl TexerTwo {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let version = bytes.int(0);
        let texture = Texture::named(&bytes.fixed_text(NAME));
        let [is_scaled, wraps, is_coloured] = [(); 3].map(|()| bytes.is(false));
        bytes.int(0);
        let scripts = [(); 4].map(|()| bytes.text());
        let mut code = Code::new(Texts::point_last(&scripts));
        let [count, index, value, beat, skip] = code.names(["n", "i", "v", "b", "skip"]);
        Self {
            names: Names {
                count,
                index,
                place: code.names(["x", "y"]),
                value,
                beat,
                sides: code.names(["w", "h", "iw", "ih"]),
                size: code.names(["sizex", "sizey"]),
                colour: code.names(["red", "green", "blue"]),
                skip,
            },
            code,
            texture,
            is_scaled,
            wraps,
            wraps_once: version != 1,
            is_coloured,
            line: Vec::new(),
        }
    }

    fn draw_one(&mut self, frame: &mut Frame<'_>) {
        let [x, y] = self.names.place.map(|name| self.code.get(name));
        let size = self.names.size.map(|name| self.code.get(name));
        if !(size[0].abs() > 0.01 && size[1].abs() > 0.01) {
            return;
        }
        let size = if self.is_scaled {
            size
        } else {
            size.map(f64::signum)
        };
        let colour = if self.is_coloured {
            colour_from(&self.code, self.names.colour)
        } else {
            WHITE
        };
        if colour == 0 && frame.pen.mix == Mix::Add {
            return;
        }
        let sides = [frame.width, frame.height];
        let pictures = [self.texture.width, self.texture.height];
        let one = |place: f64, at: usize| -> (f64, Option<f64>) {
            if !self.wraps {
                return (place, None);
            }
            let place = if !self.wraps_once {
                place - (place / 2.0).round() * 2.0
            } else if place > 1.0 {
                place - 2.0
            } else if place < -1.0 {
                place + 2.0
            } else {
                place
            };
            let half = size[at].abs() * (pictures[at] - 1) as f64 / sides[at] as f64;
            let other = if place > 0.0 {
                place - 2.0
            } else {
                place + 2.0
            };
            (place, (place.abs() + half > 1.0).then_some(other))
        };
        let (across, down) = (one(x, 0), one(y, 1));
        let pixel = |place: f64, side: usize| (place * 0.5 + 0.5) * (side - 1) as f64;
        for x in [Some(across.0), across.1].into_iter().flatten() {
            for y in [Some(down.0), down.1].into_iter().flatten() {
                let mut middle = (pixel(x, sides[0]), pixel(y, sides[1]));
                if !self.is_scaled {
                    middle = (middle.0.round(), middle.1.round());
                }
                let size = (size[0], size[1]);
                self.texture
                    .draw(frame, middle, size, colour, &mut self.line);
            }
        }
    }
}

impl Effect for TexerTwo {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        let names = &self.names;
        let sides = [
            frame.width,
            frame.height,
            self.texture.width,
            self.texture.height,
        ];
        for (name, side) in names.sides.iter().zip(sides) {
            self.code.set(*name, side as f64);
        }
        for name in names.place.into_iter().chain([names.index, names.value]) {
            self.code.set(name, 0.0);
        }
        for name in names.size.into_iter().chain(names.colour) {
            self.code.set(name, 1.0);
        }
        self.code
            .set(names.beat, f64::from(u8::from(frame.is_beat)));
        self.code.set(names.skip, 0.0);
        self.code.step(frame);
        let count = self.code.get(self.names.count).round().clamp(0.0, 65_536.0) as usize;
        let last = count.saturating_sub(1).max(1) as f64;
        for at in 0..count {
            let [left, right, _] = &frame.heard.waveform;
            let sample = at * 575 / count;
            let value = f64::from(left[sample]) + f64::from(right[sample]) - 256.0;
            self.code.set(self.names.value, value / 256.0);
            self.code.set(self.names.index, at as f64 / last);
            self.code.set(self.names.skip, 0.0);
            self.code.point(frame);
            if self.code.get(self.names.skip) == 0.0 {
                self.draw_one(frame);
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn names_say_the_size() {
        assert_eq!(
            size_in("avsres_texer_circle_edgeonly_15x15.bmp"),
            Some((15, 15))
        );
        assert_eq!(size_in("mine.bmp"), None);
        assert_eq!(size_in("a_0x99999999999999999999.bmp"), None);
        assert_eq!(Texture::named("a_7x9.bmp").shades.len(), 63);
    }
}
