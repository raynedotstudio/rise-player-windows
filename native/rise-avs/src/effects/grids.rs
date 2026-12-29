//! Movements that scripts work out anew for each frame.

use std::f64::consts::PI;

use rise_eel::Name;

use crate::blend::{self, add, adjust, between, between_at, Mix, WHITE};
use crate::bytes::Bytes;
use crate::code::{Code, Texts};
use crate::effects::Effect;
use crate::frame::{part, place, Frame};

/// Where a corner of the grid is taken from, in 65536ths of a pixel, and how much of it is mixed in.
type Corner = [i32; 3];

/// Moves the corners of a grid by a script, and what is between them along with them.
pub(crate) struct DynamicMovement {
    code: Code,
    names: [Name; 8],
    is_smooth: bool,
    is_rectangular: bool,
    cells: (usize, usize),
    blends: bool,
    wraps: bool,
    /// Which of the shared images it is taken from, or 0 for the image itself.
    buffer: usize,
    only_blends: bool,
    corners: Vec<Corner>,
    /// The corners along one line, and how they go on to the next line.
    line: Vec<(Corner, Corner)>,
}

impl DynamicMovement {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let scripts = bytes.scripts().unwrap_or_default();
        let mut code = Code::new(Texts::point_first(&scripts));
        let is_smooth = bytes.is(true);
        let is_rectangular = bytes.is(false);
        let mut cells = || bytes.int(16).clamp(1, 255) as usize;
        Self {
            names: code.names(["d", "b", "r", "x", "y", "w", "h", "alpha"]),
            code,
            is_smooth,
            is_rectangular,
            cells: (cells(), cells()),
            blends: bytes.is(false),
            wraps: bytes.is(false),
            buffer: bytes.int(0).clamp(0, 9) as usize,
            only_blends: bytes.is(false),
            corners: Vec::new(),
            line: Vec::new(),
        }
    }

    /// Runs the script for every corner.
    fn move_corners(&mut self, frame: &mut Frame<'_>, cells: (usize, usize), ends: (i32, i32)) {
        let [d, _, r, x, y, _, _, alpha] = self.names;
        let (width, height) = (frame.width as f64, frame.height as f64);
        let far = width.hypot(height) * 0.5;
        let step = |side: usize, cells: usize| ((side << 16) / cells) as f64 / 65536.0;
        let (step_x, step_y) = (step(frame.width, cells.0), step(frame.height, cells.1));
        self.corners.clear();
        for row in 0..=cells.1 {
            for column in 0..=cells.0 {
                let across = column as f64 * step_x - width * 0.5;
                let down = row as f64 * step_y - height * 0.5;
                self.code.set(x, across * 2.0 / width);
                self.code.set(y, down * 2.0 / height);
                self.code.set(d, across.hypot(down) / far);
                self.code.set(r, down.atan2(across) + PI * 0.5);
                self.code.point(frame);
                let (to_x, to_y) = if self.is_rectangular {
                    (
                        self.code.get(x) * width * 0.5,
                        self.code.get(y) * height * 0.5,
                    )
                } else {
                    let away = self.code.get(d) * far;
                    let (sin, cos) = (self.code.get(r) - PI * 0.5).sin_cos();
                    (cos * away, sin * away)
                };
                // More than this does not fit when lines go from one end to the other.
                const FAR: f64 = 16_383.0;
                let fixed = |value: f64, side: f64, end: i32| {
                    let value = value + side * 0.5;
                    if value.is_nan() {
                        return 0;
                    }
                    let value = (value.clamp(-FAR, FAR) * 65536.0) as i32;
                    if self.wraps {
                        value
                    } else {
                        value.clamp(0, end)
                    }
                };
                let share = self.code.get(alpha).clamp(0.0, 1.0) * 255.0 * 65536.0;
                self.corners.push([
                    fixed(to_x, width, ends.0),
                    fixed(to_y, height, ends.1),
                    share as i32,
                ]);
            }
        }
    }
}

/// What a span of pixels between two corners is taken from.
struct Span<'a> {
    image: &'a [u32],
    width: usize,
    ends: (i32, i32),
    at: Corner,
    step: Corner,
}

impl Span<'_> {
    #[inline(always)]
    fn draw<const WRAPS: bool, const SMOOTH: bool, const BLENDS: bool>(
        mut self,
        to: &mut [u32],
        under: &[u32],
    ) {
        let kept = |value: i32, end: i32| {
            if !WRAPS {
                value.clamp(0, end - 1)
            } else if value < 0 {
                value + end
            } else if value >= end {
                value - end
            } else {
                value
            }
        };
        if WRAPS {
            self.at[0] = self.at[0].rem_euclid(self.ends.0);
            self.at[1] = self.at[1].rem_euclid(self.ends.1);
            self.step[0] = self.step[0].clamp(1 - self.ends.0, self.ends.0 - 1);
            self.step[1] = self.step[1].clamp(1 - self.ends.1, self.ends.1 - 1);
        }
        let [mut x, mut y, mut share] = self.at;
        for (to, under) in to.iter_mut().zip(under) {
            x = kept(x, self.ends.0);
            y = kept(y, self.ends.1);
            let at = (y >> 16) as usize * self.width + (x >> 16) as usize;
            let mut pixel = if SMOOTH {
                let (x, y) = ((x >> 8 & 0xFF) as u32, (y >> 8 & 0xFF) as u32);
                between_at(self.image, self.width, at, x, y)
            } else {
                self.image.get(at).copied().unwrap_or(0)
            };
            if BLENDS {
                pixel = adjust(pixel, *under, (share >> 16 & 0xFF) as u32);
                share += self.step[2];
            }
            *to = pixel;
            x += self.step[0];
            y += self.step[1];
        }
    }

    fn draw_as(self, (wraps, smooth, blends): (bool, bool, bool), to: &mut [u32], under: &[u32]) {
        match (wraps, smooth, blends) {
            (false, false, false) => self.draw::<false, false, false>(to, under),
            (false, false, true) => self.draw::<false, false, true>(to, under),
            (false, true, false) => self.draw::<false, true, false>(to, under),
            (false, true, true) => self.draw::<false, true, true>(to, under),
            (true, false, false) => self.draw::<true, false, false>(to, under),
            (true, false, true) => self.draw::<true, false, true>(to, under),
            (true, true, false) => self.draw::<true, true, false>(to, under),
            (true, true, true) => self.draw::<true, true, true>(to, under),
        }
    }
}

/// The step from one corner to another, that is so many pixels away.
fn step_to(from: &Corner, to: &Corner, away: usize) -> Corner {
    let away = away.max(1) as i32;
    [0, 1, 2].map(|at| (to[at] - from[at]) / away)
}

fn moved(corner: &mut Corner, step: &Corner) {
    for (value, step) in corner.iter_mut().zip(step) {
        *value = value.saturating_add(*step);
    }
}

impl Effect for DynamicMovement {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        let size = frame.size();
        if self.buffer > 0 && frame.buffers.get(self.buffer - 1, size).is_none() {
            return;
        }
        let [_, b, _, _, _, w, h, alpha] = self.names;
        self.code.set(w, size.0 as f64);
        self.code.set(h, size.1 as f64);
        self.code.set(b, f64::from(u8::from(frame.is_beat)));
        self.code.set(alpha, 0.5);
        self.code.step(frame);
        let cells = (self.cells.0.min(size.0 / 2), self.cells.1.min(size.1 / 2));
        let less = if self.is_smooth { 2 } else { 1 };
        let ends = (
            ((size.0 - less) << 16) as i32,
            ((size.1 - less) << 16) as i32,
        );
        self.move_corners(frame, cells, ends);

        let source = match self.buffer {
            0 => None,
            buffer => frame.buffers.get(buffer - 1, size),
        };
        let image = source.unwrap_or(&frame.image[..]);
        let end_of = |cell: usize, cells: usize, side: usize| {
            if cell + 1 == cells {
                side
            } else {
                ((cell + 1) * ((side << 16) / cells)) >> 16
            }
        };
        let kind = (self.wraps, self.is_smooth, self.blends);
        let corners_across = cells.0 + 1;
        let mut top = 0;
        for cell in 0..cells.1 {
            let bottom = end_of(cell, cells.1, size.1);
            let corners = &self.corners[cell * corners_across..];
            let (above, below) = corners.split_at(corners_across);
            self.line.clear();
            self.line.extend(
                above
                    .iter()
                    .zip(below)
                    .map(|(above, below)| (*above, step_to(above, below, bottom - top))),
            );
            for y in top..bottom {
                let row = y * size.0..(y + 1) * size.0;
                let under = &frame.image[row.clone()];
                let to = &mut frame.spare[row.clone()];
                let mut left = 0;
                for (cell, ends_of_cell) in self.line.windows(2).enumerate() {
                    let right = end_of(cell, cells.0, size.0);
                    let (at, next) = (ends_of_cell[0].0, ends_of_cell[1].0);
                    let span = Span {
                        image,
                        width: size.0,
                        ends,
                        at,
                        step: step_to(&at, &next, right - left),
                    };
                    let (to, under) = (&mut to[left..right], &under[left..right]);
                    if self.only_blends {
                        // Without a movement only the mixing is left, with the same place.
                        let over = source.map(|source| &source[row.start + left..]);
                        fade(to, under, over, span.at[2], span.step[2]);
                    } else {
                        span.draw_as(kind, to, under);
                    }
                    left = right;
                }
                for (corner, step) in &mut self.line {
                    moved(corner, step);
                }
            }
            top = bottom;
        }
        frame.turn();
    }
}

fn fade(to: &mut [u32], under: &[u32], over: Option<&[u32]>, mut share: i32, step: i32) {
    for (at, (to, under)) in to.iter_mut().zip(under).enumerate() {
        let over = over.map_or(0, |over| over[at]);
        *to = adjust(over, *under, (share >> 16 & 0xFF) as u32);
        share += step;
    }
}

/// Shifts the whole image to where a script says.
pub(crate) struct DynamicShift {
    code: Code,
    names: [Name; 6],
    blends: bool,
    is_smooth: bool,
    size: (usize, usize),
}

impl DynamicShift {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let [init, frame, beat] = bytes.scripts().unwrap_or_default();
        let mut code = Code::new(Texts {
            init: &init,
            frame: &frame,
            beat: &beat,
            point: "",
        });
        Self {
            names: code.names(["x", "y", "w", "h", "b", "alpha"]),
            code,
            blends: bytes.is(false),
            is_smooth: bytes.is(true),
            size: (0, 0),
        }
    }
}

/// A shift in whole pixels, and what is left of it for the pixels next to each other.
fn whole_and_part(value: f64, is_smooth: bool, side: i32) -> (i32, u32) {
    let whole = place(value);
    if !is_smooth {
        return (whole.clamp(-side, side), 0);
    }
    let part = ((value - f64::from(whole)) * 255.0) as i32;
    let (whole, part) = if part < 0 {
        (whole, -part)
    } else {
        (whole + 1, 255 - part)
    };
    (whole.clamp(1 - side, side - 1), part.clamp(0, 255) as u32)
}

impl Effect for DynamicShift {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        let size = frame.size();
        let [x, y, w, h, b, alpha] = self.names;
        self.code.set(w, size.0 as f64);
        self.code.set(h, size.1 as f64);
        self.code.set(b, f64::from(u8::from(frame.is_beat)));
        if self.size != size {
            self.size = size;
            self.code.set(x, 0.0);
            self.code.set(y, 0.0);
            self.code.set(alpha, 0.5);
            self.code.begin_again();
        }
        self.code.step(frame);
        let mut share = None;
        if self.blends {
            let value = place(self.code.get(alpha) * 255.0);
            if value <= 0 {
                return;
            }
            share = (value < 255).then_some(value as u32);
        }
        let (width, height) = frame.sides();
        let (right, part_x) = whole_and_part(self.code.get(x), self.is_smooth, width);
        let (down, part_y) = whole_and_part(self.code.get(y), self.is_smooth, height);
        // The last row and column have nothing next to them to mix with.
        let less = i32::from(self.is_smooth);
        let columns = right.max(0)..(width - less + right.min(0)).max(right.max(0));
        let (from_x, to_x) = (
            columns.start,
            columns.end.min(width - less).max(columns.start),
        );
        let count = (to_x - from_x) as usize;
        for y in 0..height {
            let to = &mut frame.spare[(y * width) as usize..][..size.0];
            to.fill(0);
            let from_y = y - down;
            if from_y < 0 || from_y >= height - less || count == 0 {
                continue;
            }
            let start = (from_y * width + from_x - right) as usize;
            let to = &mut to[from_x as usize..to_x as usize];
            if self.is_smooth {
                let row = &frame.image[start..start + count + 1];
                let below = &frame.image[start + size.0..start + size.0 + count + 1];
                for (to, (row, below)) in to.iter_mut().zip(row.windows(2).zip(below.windows(2))) {
                    *to = between([row[0], row[1], below[0], below[1]], part_x, part_y);
                }
            } else {
                to.copy_from_slice(&frame.image[start..start + count]);
            }
        }
        if let Some(share) = share {
            blend::each(frame.spare, frame.image, |over, under| {
                adjust(over, under, share)
            });
        }
        frame.turn();
    }
}

const HALF_TURN: f32 = std::f32::consts::PI;

/// Puts the image on itself some times, in a ring.
pub(crate) struct Interferences {
    is_on: bool,
    count: i32,
    turned: i32,
    /// How far away the images are, how light, and how much they turn: always, and after a beat.
    always: [i32; 3],
    after_beat: [i32; 3],
    mix: Mix,
    splits_colours: bool,
    is_on_beats: bool,
    speed: f32,
    status: f32,
}

impl Interferences {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let is_on = bytes.is(true);
        let count = bytes.int(2).clamp(0, 8);
        let turned = bytes.int(0).clamp(-255, 255);
        let far = |value: i32| value.clamp(-10_000, 10_000);
        let always = [bytes.int(10), bytes.int(128), bytes.int(0)].map(far);
        let mix = Mix::of_switches(bytes.is(false), false);
        let averages = bytes.is(false);
        let after_beat = [bytes.int(32), bytes.int(192), bytes.int(25)].map(far);
        Self {
            is_on,
            count,
            turned,
            always,
            after_beat,
            mix: if averages { Mix::Average } else { mix },
            splits_colours: bytes.is(true),
            is_on_beats: bytes.is(true),
            speed: bytes.float(0.2),
            status: HALF_TURN,
        }
    }
}

impl Effect for Interferences {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if !self.is_on || self.count == 0 {
            return;
        }
        if self.is_on_beats && frame.is_beat && self.status >= HALF_TURN {
            self.status = 0.0;
        }
        let height = self.status.sin();
        let now = |at: usize| {
            let (always, after) = (self.always[at], self.after_beat[at]);
            always + ((after - always) as f32 * height) as i32
        };
        let (away, light, turn) = (now(0), now(1).clamp(0, 255) as u32, now(2));
        let splits = self.splits_colours && (self.count == 3 || self.count == 6);
        let (width, sides) = (frame.width, frame.sides());
        frame.spare.fill(0);
        for at in 0..self.count {
            let angle = f64::from(self.turned) / 255.0 + f64::from(at) / f64::from(self.count);
            let (sin, cos) = (angle * PI * 2.0).sin_cos();
            let right = place(cos * f64::from(away)).clamp(-sides.0, sides.0);
            let down = place(sin * f64::from(away)).clamp(-sides.1, sides.1);
            let mask = match at % 3 {
                _ if !splits => WHITE,
                0 => 0x0000_00FF,
                1 => 0x0000_FF00,
                _ => 0x00FF_0000,
            };
            let count = (sides.0 - right.abs()) as usize;
            let (to_x, from_x) = (right.max(0) as usize, (-right).max(0) as usize);
            for y in down.max(0)..(sides.1 + down.min(0)) {
                let from = &frame.image[(y - down) as usize * width + from_x..][..count];
                let to = &mut frame.spare[y as usize * width + to_x..][..count];
                blend::each(to, from, |to, from| add(to, scaled(from & mask, light)));
            }
        }
        self.turned += turn;
        if self.turned > 255 {
            self.turned -= 255;
        } else if self.turned < -255 {
            self.turned += 255;
        }
        self.turned = self.turned.clamp(-255, 255);
        self.status = (self.status + self.speed).clamp(0.0, HALF_TURN);
        if self.mix == Mix::Replace {
            frame.turn();
        } else {
            self.mix.image(frame.image, frame.spare, width);
        }
    }
}

/// `light` of 255 of a colour, exactly as far as it is a whole number.
#[inline(always)]
fn scaled(colour: u32, light: u32) -> u32 {
    let red_blue = (colour & 0x00FF_00FF) * light + 0x0001_0001;
    let green = (colour >> 8 & 0xFF) * light + 1;
    let red_blue = (red_blue + (red_blue >> 8 & 0x00FF_00FF)) >> 8 & 0x00FF_00FF;
    red_blue | (green + (green >> 8)) & 0xFF00
}

/// Runs scripts that only set what others read.
pub(crate) struct GlobalScripts {
    code: Code,
    names: [Name; 3],
}

impl GlobalScripts {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        bytes.take(4 + 24);
        let [init, frame, beat] = [(); 3].map(|()| bytes.ended_text());
        let mut code = Code::new(Texts {
            init: &init,
            frame: &frame,
            beat: &beat,
            point: "",
        });
        Self {
            names: code.names(["w", "h", "b"]),
            code,
        }
    }
}

impl Effect for GlobalScripts {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        let [w, h, b] = self.names;
        self.code.set(w, frame.width as f64);
        self.code.set(h, frame.height as f64);
        self.code.set(b, f64::from(u8::from(frame.is_beat)));
        self.code.step(frame);
    }
}

/// The colour that a script has set.
pub(crate) fn colour_from(code: &Code, [red, green, blue]: [Name; 3]) -> u32 {
    let part = |name: Name| part(code.get(name));
    crate::frame::colour_of(part(red), part(green), part(blue))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn light_is_exact() {
        for light in 0..256 {
            for value in 0..256 {
                let exact = value * light / 255;
                let colour = crate::frame::colour_of(value, value, value);
                let grey = crate::frame::colour_of(exact, exact, exact);
                assert_eq!(scaled(colour, light), grey);
            }
        }
    }
}
