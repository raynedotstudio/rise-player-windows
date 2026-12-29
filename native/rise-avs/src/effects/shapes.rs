//! Effects that draw what is heard as bars, lines and dots.

use std::f64::consts::PI;

use crate::blend::WHITE;
use crate::bytes::Bytes;
use crate::effects::Effect;
use crate::frame::{colour_of, place, Frame};
use crate::sound::{Channel, Heard, SILENCE};

/// Goes from one colour to the next, 64 frames each.
pub(crate) struct Colours {
    colours: Vec<u32>,
    at: usize,
}

impl Colours {
    pub fn read(bytes: &mut Bytes<'_>) -> Self {
        Self {
            colours: bytes.colours(),
            at: 0,
        }
    }

    /// None when there are no colours, and then nothing is drawn.
    pub fn next(&mut self) -> Option<u32> {
        let count = self.colours.len();
        if count == 0 {
            return None;
        }
        self.at = (self.at + 1) % (count * 64);
        let share = (self.at % 64) as u32;
        let from = self.colours[self.at / 64];
        let to = self.colours[(self.at / 64 + 1) % count];
        let part = |shift: u32| {
            ((from >> shift & 0xFF) * (63 - share) + (to >> shift & 0xFF) * share) / 64
        };
        Some(colour_of(part(16), part(8), part(0)))
    }
}

/// The left, right or middle channel, as the bits of an effect say.
fn channel_of(bits: i32) -> usize {
    (bits & 3).min(2) as usize
}

/// Bars or a line, of the waveform or the spectrum, over the whole width.
pub(crate) struct Simple {
    bits: i32,
    colours: Colours,
}

impl Simple {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        Self {
            bits: bytes.int(2 << 2 | 2 << 4),
            colours: Colours::read(&mut bytes),
        }
    }

    fn spectrum(&self, frame: &mut Frame<'_>, colour: u32, channel: &Channel) {
        let (width, height) = frame.sides();
        let where_to = self.bits >> 4 & 3;
        let mut scale = height as f32 / 2.0 / 256.0;
        let mut middle = height / 2;
        if where_to != 1 {
            scale = -scale;
        }
        if where_to == 2 {
            middle -= (scale * 256.0 / 2.0) as i32;
        }
        let adjust = i32::from(where_to == 1);
        if self.bits & (1 << 6) == 0 && self.bits & 3 == 1 {
            let step = width as f32 / 288.0 * (288.0 / 200.0);
            let at = |x: usize| {
                let y = middle + (f32::from(channel[x]) * scale) as i32;
                ((x as f32 * step) as i32, y)
            };
            for x in 1..200 {
                frame.line(at(x - 1), at(x), colour);
            }
            return;
        }
        for x in 0..width {
            let value = Heard::at(channel, x as f32 * 200.0 / width as f32);
            let y = middle + adjust + (value * scale - 1.0) as i32;
            if self.bits & (1 << 6) != 0 {
                dot(frame, x, y, colour);
            } else {
                frame.line((x, middle - adjust), (x, y), colour);
            }
        }
    }

    fn waveform(&self, frame: &mut Frame<'_>, colour: u32, channel: &Channel) {
        let (width, height) = frame.sides();
        let where_to = self.bits >> 4 & 3;
        let scale = height as f32 / 2.0 / 256.0;
        let top = if where_to == 2 {
            height / 4
        } else {
            where_to * height / 2
        };
        if self.bits & (1 << 6) == 0 && self.bits & 3 == 2 {
            let step = width as f32 / 288.0;
            let at = |x: usize| {
                let y = top + (f32::from(channel[x]) * scale) as i32;
                ((x as f32 * step) as i32, y)
            };
            for x in 1..288 {
                frame.line(at(x - 1), at(x), colour);
            }
            return;
        }
        let middle = top + (scale * 128.0) as i32;
        for x in 0..width {
            let value = Heard::at(channel, x as f32 * 288.0 / width as f32);
            let y = top + (value * scale) as i32;
            if self.bits & (1 << 6) != 0 {
                dot(frame, x, y, colour);
            } else {
                frame.line((x, middle - 1), (x, y), colour);
            }
        }
    }
}

/// These dots do not look at how lines are drawn.
fn dot(frame: &mut Frame<'_>, x: i32, y: i32, colour: u32) {
    frame.mixed_dot(x, y, colour, crate::blend::Mix::Replace);
}

impl Effect for Simple {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        let Some(colour) = self.colours.next() else {
            return;
        };
        let heard = frame.heard;
        let channel = channel_of(self.bits >> 2);
        if self.bits & 2 == 0 {
            self.spectrum(frame, colour, &heard.spectrum[channel]);
        } else {
            self.waveform(frame, colour, &heard.waveform[channel]);
        }
    }
}

/// Where the middle of a ring or star is: left, right or in the middle.
fn middle_of(bits: i32, width: i32) -> i32 {
    match bits >> 4 {
        2 => width / 2,
        0 => width / 4,
        _ => width / 2 + width / 4,
    }
}

fn is_inside(frame: &Frame<'_>, (x, y): (i32, i32)) -> bool {
    let (width, height) = frame.sides();
    (0..width).contains(&x) && (0..height).contains(&y)
}

/// A star of five waveforms.
pub(crate) struct Star {
    bits: i32,
    colours: Colours,
    size: i32,
    turning: i32,
    angle: f64,
}

impl Star {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        Self {
            bits: bytes.int(2 << 2 | 2 << 4),
            colours: Colours::read(&mut bytes),
            size: bytes.int(8),
            turning: bytes.int(3),
            angle: 0.0,
        }
    }
}

impl Effect for Star {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        let Some(colour) = self.colours.next() else {
            return;
        };
        let channel = &frame.heard.waveform[channel_of(self.bits >> 2)];
        let (width, height) = frame.sides();
        let scale = f64::from(self.size) / 32.0;
        let size = place(f64::from(height) * scale).min(place(f64::from(width) * scale));
        let size = f64::from(size);
        let middle = (middle_of(self.bits, width), height / 2);
        for arm in 0..5 {
            let angle = self.angle + f64::from(arm) * (PI * 2.0 / 5.0);
            let (sin, cos) = angle.sin_cos();
            let mut last = middle;
            let mut wide = 1.0 / 1024.0;
            for step in 0..64 {
                let value = f64::from(channel[arm as usize * 64 + step]) - f64::from(SILENCE);
                let off = value * wide * size;
                let along = size / 64.0 * step as f64;
                let next = (
                    middle.0 + place(cos * along) - place(sin * off),
                    middle.1 + place(sin * along) + place(cos * off),
                );
                if is_inside(frame, next) || is_inside(frame, last) {
                    frame.line(next, last, colour);
                }
                last = next;
                wide -= (1.0 / 1024.0 - 1.0 / 128.0) / 64.0;
            }
        }
        self.angle = (self.angle + 0.01 * f64::from(self.turning)) % (PI * 2.0);
    }
}

/// A ring with the waveform or the spectrum in it.
pub(crate) struct Ring {
    bits: i32,
    colours: Colours,
    size: i32,
    of_spectrum: bool,
}

impl Ring {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        Self {
            bits: bytes.int(2 << 2 | 2 << 4),
            colours: Colours::read(&mut bytes),
            size: bytes.int(8),
            of_spectrum: bytes.is(false),
        }
    }
}

impl Effect for Ring {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        let Some(colour) = self.colours.next() else {
            return;
        };
        let heard = frame.heard;
        let which = channel_of(self.bits >> 2);
        let (width, height) = frame.sides();
        let size = f64::from(width.min(height)) * f64::from(self.size) / 32.0;
        let middle = (
            f64::from(middle_of(self.bits, width)),
            f64::from(height / 2),
        );
        let at = |step: usize| {
            let from_end = if step > 40 { 80 - step } else { step };
            let value = if self.of_spectrum {
                let channel = &heard.spectrum[which];
                channel[from_end * 2] / 2 + channel[from_end * 2 + 1] / 2
            } else {
                heard.waveform[which][from_end]
            };
            let far = size * (0.1 + f64::from(value) / 255.0 * 0.9);
            let (sin, cos) = (-PI * 2.0 / 80.0 * step as f64).sin_cos();
            (place(middle.0 + cos * far), place(middle.1 + sin * far))
        };
        let mut last = at(0);
        for step in 1..=80 {
            let next = at(step);
            if is_inside(frame, next) || is_inside(frame, last) {
                frame.line(next, last, colour);
            }
            last = next;
        }
    }
}

/// Two stars that go round, and grow with the bass.
pub(crate) struct TurningStars {
    colours: Colours,
    angle: f64,
}

impl TurningStars {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        Self {
            colours: Colours::read(&mut bytes),
            angle: 0.0,
        }
    }
}

impl Effect for TurningStars {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        let Some(colour) = self.colours.next() else {
            return;
        };
        let (width, height) = (frame.width as f64, frame.height as f64);
        let (sin, cos) = self.angle.sin_cos();
        let off = ((cos * width / 4.0).trunc(), (sin * height / 4.0).trunc());
        for (which, side) in [1.0, -1.0].into_iter().enumerate() {
            let spectrum = &frame.heard.spectrum[which];
            let mut loudest = 0;
            for at in 3..14 {
                let value = i32::from(spectrum[at]);
                let is_top = value > i32::from(spectrum[at + 1]) + 4
                    && value > i32::from(spectrum[at - 1]) + 4;
                if is_top && value > loudest {
                    loudest = value;
                }
            }
            let grown = f64::from(loudest + 9) / 88.0;
            let at = |step: i32| {
                let angle = -self.angle + f64::from(step) * PI * 4.0 / 5.0;
                let (sin, cos) = angle.sin_cos();
                (
                    (cos * width / 8.0 * grown + (frame.width / 2) as f64 + side * off.0) as i32,
                    (sin * height / 8.0 * grown + (frame.height / 2) as f64 + side * off.1) as i32,
                )
            };
            let corners = [at(0), at(1), at(2), at(3), at(4), at(5)];
            for ends in corners.windows(2) {
                frame.line(ends[0], ends[1], colour);
            }
        }
        self.angle = (self.angle + 0.1) % (PI * 2.0);
    }
}

/// Two hands that turn with the bass of each side.
pub(crate) struct BassSpin {
    sides: i32,
    colours: [u32; 2],
    is_filled: bool,
    loudness: i32,
    /// Where each end of each hand was.
    last: [[Option<(i32, i32)>; 2]; 2],
    angles: [f64; 2],
    speeds: [f64; 2],
}

impl BassSpin {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        Self {
            sides: bytes.int(3),
            colours: [bytes.colour(WHITE), bytes.colour(WHITE)],
            is_filled: bytes.int(1) != 0,
            loudness: 0,
            last: [[None; 2]; 2],
            angles: [PI, 0.0],
            speeds: [0.0; 2],
        }
    }
}

impl Effect for BassSpin {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        let (width, height) = frame.sides();
        let size = (height / 2).min(width * 3 / 8);
        for side in 0..2 {
            if self.sides & (1 << side) == 0 {
                continue;
            }
            let bass = &frame.heard.spectrum[side][..44];
            let loudness: i32 = bass.iter().copied().map(i32::from).sum();
            let level = (loudness * 512 / (self.loudness + 30 * 256)).min(255);
            self.loudness = loudness;
            let speed = 0.7 * (f64::from((level - 104).max(12)) / 96.0) + 0.3 * self.speeds[side];
            self.speeds[side] = speed;
            let way = if side == 0 { -1.0 } else { 1.0 };
            self.angles[side] = (self.angles[side] + PI / 6.0 * speed * way) % (PI * 2.0);

            let far = f64::from(size) * f64::from(level) / 256.0;
            let (sin, cos) = self.angles[side].sin_cos();
            let (x, y) = ((cos * far) as i32, (sin * far) as i32);
            let middle = match side {
                0 => (width / 2 - size / 2, height / 2),
                _ => (width / 2 + size / 2, height / 2),
            };
            let colour = self.colours[side];
            for (end, sign) in [1, -1].into_iter().enumerate() {
                let next = (middle.0 + x * sign, middle.1 + y * sign);
                let last = self.last[side][end].replace(next);
                if self.is_filled {
                    if let Some(last) = last {
                        triangle(frame, [middle, last, next], colour);
                    }
                } else {
                    if let Some(last) = last {
                        frame.line(last, next, colour);
                    }
                    frame.line(middle, next, colour);
                }
            }
        }
    }
}

/// Fills what is between three corners.
fn triangle(frame: &mut Frame<'_>, mut corners: [(i32, i32); 3], colour: u32) {
    corners.sort_by_key(|corner| corner.1);
    let [top, middle, bottom] = corners;
    let slope = |from: (i32, i32), to: (i32, i32)| -> i32 {
        if from.1 < to.1 {
            ((to.0 - from.0) << 16) / (to.1 - from.1)
        } else {
            0
        }
    };
    let (mut one, mut other) = (top.0 << 16, top.0 << 16);
    let (mut one_slope, other_slope) = (slope(top, middle), slope(top, bottom));
    let mix = frame.pen.mix;
    for y in top.1..bottom.1.min(frame.height as i32) {
        if y == middle.1 {
            one = middle.0 << 16;
            one_slope = slope(middle, bottom);
        }
        let from = (one.min(other) - 32768) >> 16;
        let to = (one.max(other) + 32768) >> 16;
        frame.row(y, from, to.max(from + 1), colour, mix);
        one = one.wrapping_add(one_slope);
        other = other.wrapping_add(other_slope);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn colours_go_round() {
        let mut colours = Colours {
            colours: vec![0, WHITE],
            at: 0,
        };
        let seen: Vec<_> = (0..128).filter_map(|_| colours.next()).collect();
        assert_eq!(seen[62], 0x00FB_FBFB & seen[62]);
        assert!(seen[62] > 0x00F0_F0F0);
        assert_eq!(seen[127], 0);
    }
}
