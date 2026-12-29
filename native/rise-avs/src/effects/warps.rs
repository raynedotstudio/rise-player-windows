//! Effects that move the pixels.

use std::f64::consts::PI;

use crate::blend::{self, average, between_at, Mix};
use crate::bytes::Bytes;
use crate::code::{Code, Texts};
use crate::effects::dots::coarse;
use crate::effects::Effect;
use crate::frame::{place, Frame};

/// Zooms the image, and further at a beat.
pub(crate) struct Zoom {
    scale: i32,
    beat_scale: i32,
    averages: bool,
    is_on_beats: bool,
    is_smooth: bool,
    now: i32,
}

impl Zoom {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let scale = bytes.int(30).clamp(0, 1 << 12);
        Self {
            scale,
            beat_scale: bytes.int(30).clamp(0, 1 << 12),
            averages: bytes.is(false),
            is_on_beats: bytes.is(false),
            is_smooth: bytes.is(false),
            now: scale,
        }
    }

    fn step(&mut self, is_beat: bool) -> i32 {
        if is_beat && self.is_on_beats {
            self.now = self.beat_scale;
        }
        let scale = if self.scale < self.beat_scale {
            let scale = self.now.max(self.scale);
            self.now = (self.now - 3).max(self.scale);
            scale
        } else {
            let scale = self.now.min(self.scale);
            self.now = (self.now + 3).min(self.scale);
            scale
        };
        scale.max(0)
    }

    /// Makes the image larger: draws from a part of it.
    fn closer(&self, frame: &mut Frame<'_>, scale: i32) {
        let (width, height) = frame.size();
        let step = (((scale + 32) << 16) / 64) as usize;
        let first = |side: usize| ((side << 16) - step * side) / 2;
        let image = &frame.image[..];
        for (y, to) in frame.spare.chunks_exact_mut(width).enumerate() {
            let from_y = first(height) + y * step;
            let row = (from_y >> 16) * width;
            let down = (((from_y >> 8 & 0xFF) * 255) >> 8) as u32;
            let mut from_x = first(width);
            if self.is_smooth {
                for to in to.iter_mut() {
                    let across = (from_x >> 8 & 0xFF) as u32;
                    *to = between_at(image, width, row + (from_x >> 16), across, down);
                    from_x += step;
                }
            } else {
                let row = &image[row..row + width];
                for to in to.iter_mut() {
                    *to = row[(from_x >> 16).min(width - 1)];
                    from_x += step;
                }
            }
        }
        if self.averages {
            blend::each(frame.spare, frame.image, average);
        }
        frame.turn();
    }

    /// Makes the image smaller, and leaves what is around it.
    fn away(&self, frame: &mut Frame<'_>, scale: i32) {
        let (width, height) = frame.size();
        let step = ((scale + 128 - 32) << 9) as usize;
        let columns = ((width << 16) / step) & !3;
        let rows = (height << 16) / step;
        if columns >= width || rows >= height {
            return;
        }
        let start = (height - rows) / 2 * width + (width - columns) / 2;
        for y in 0..rows {
            let row = &frame.image[((32768 + y * step) >> 16) * width..][..width];
            let to = &mut frame.spare[start + y * width..][..columns];
            for (x, to) in to.iter_mut().enumerate() {
                *to = row[((32768 + x * step) >> 16).min(width - 1)];
            }
        }
        let mix = if self.averages {
            Mix::Average
        } else {
            Mix::Replace
        };
        for y in 0..rows {
            let at = start + y * width..start + y * width + columns;
            mix.image(&mut frame.image[at.clone()], &frame.spare[at], width);
        }
    }
}

impl Effect for Zoom {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        let scale = self.step(frame.is_beat);
        if scale < 32 {
            self.closer(frame, scale);
        } else if scale > 32 {
            self.away(frame, scale);
        }
    }
}

/// Turns and zooms the image, which goes on past its edges.
pub(crate) struct TurnZoom {
    scale: i32,
    turn: i32,
    averages: bool,
    turns_on_beats: bool,
    slowness: i32,
    beat_scale: i32,
    zooms_on_beats: bool,
    is_smooth: bool,
    scale_now: i32,
    way: f64,
    way_now: f64,
}

impl TurnZoom {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let scale = bytes.int(31).clamp(0, 1 << 12);
        Self {
            scale,
            turn: bytes.int(31),
            averages: bytes.is(false),
            turns_on_beats: bytes.is(false),
            slowness: bytes.int(0).max(0),
            beat_scale: bytes.int(31).clamp(0, 1 << 12),
            zooms_on_beats: bytes.is(false),
            is_smooth: bytes.is(false),
            scale_now: scale,
            way: 1.0,
            way_now: 1.0,
        }
    }

    fn step(&mut self, is_beat: bool) -> (f64, f64) {
        if !self.turns_on_beats {
            self.way = 1.0;
        } else if is_beat {
            self.way = -self.way;
        }
        self.way_now += (self.way - self.way_now) / (1.0 + f64::from(self.slowness) * 4.0);
        self.way_now = self.way_now.clamp(-1.0, 1.0);
        if is_beat && self.zooms_on_beats {
            self.scale_now = self.beat_scale;
        }
        let scale;
        if self.scale < self.beat_scale {
            scale = self.scale_now.max(self.scale);
            if self.scale_now > self.scale {
                self.scale_now -= 3;
            }
        } else {
            scale = self.scale_now.min(self.scale);
            if self.scale_now < self.scale {
                self.scale_now += 3;
            }
        }
        let zoom = 1.0 + f64::from(scale - 31) / 31.0;
        let angle = (f64::from(self.turn) - 32.0) * self.way_now;
        (angle.to_radians(), zoom)
    }
}

impl Effect for TurnZoom {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        let (angle, zoom) = self.step(frame.is_beat);
        let (width, height) = (frame.width as i64, frame.height as i64);
        let along = (angle.cos() * zoom * 65536.0) as i64;
        let across = (angle.sin() * zoom * 65536.0) as i64;
        let (wide, high) = ((width - 1) << 16, (height - 1) << 16);
        if along.abs() >= wide || across.abs() >= high {
            return;
        }
        let middle = 32768 + (1 << 20);
        let mut first_x =
            (height - 1) / 2 * across - (width - 1) / 2 * along + (width - 1) * middle;
        let mut first_y =
            -(width - 1) / 2 * across - (height - 1) / 2 * along + (height - 1) * middle;
        let (step_x, step_y) = (along as i32, across as i32);
        let (wide, high) = (wide as i32, high as i32);
        let image = &frame.image[..];
        let width = frame.width;
        for to in frame.spare.chunks_exact_mut(width) {
            let mut x = first_x.rem_euclid(i64::from(wide)) as i32;
            let mut y = first_y.rem_euclid(i64::from(high)) as i32;
            for to in to {
                let at = (y >> 16) as usize * width + (x >> 16) as usize;
                *to = if self.is_smooth {
                    let part = |value: i32| (value >> 8 & 0xFF) as u32;
                    between_at(image, width, at, part(x), part(y))
                } else {
                    image[at.min(image.len() - 1)]
                };
                x = around(x + step_x, wide);
                y = around(y + step_y, high);
            }
            first_x -= across;
            first_y += along;
        }
        if self.averages {
            blend::each(frame.spare, frame.image, average);
        }
        frame.turn();
    }
}

/// Goes back in at the other end. The value is at most once past an end.
#[inline(always)]
fn around(value: i32, end: i32) -> i32 {
    if value >= end {
        value - end
    } else if value < 0 {
        value + end
    } else {
        value
    }
}

/// The scripts of the built-in movements that have one, by their number from 18 on, and whether it
/// works on x and y.
const SCRIPTS: [(&str, bool); 6] = [
    (
        "d = d * (1 - (sin((r-$PI*0.5) * 7) * .03)); r = r + (cos(d * 12) * .03);",
        false,
    ),
    (
        "d = d * (1 - (sin((r - $PI*0.5) * 12) * .05)); r = r + (cos(d * 18) * .05);
         d = d * (1-((d - .4) * .03)); r = r + ((d - .4) * .13)",
        false,
    ),
    (
        "x = x + (cos(y * 18) * .02); y = y + (sin(x * 14) * .03);",
        true,
    ),
    (
        "x = x + (cos(abs(y-.5) * 8) * .02); y = y + (sin(abs(x-.5) * 8) * .05);
         x = x * .95; y = y * .95;",
        true,
    ),
    (
        "y = y * ( 1 + (sin(r + $PI/2) * .3) ); x = x * ( 1 + (cos(r + $PI/2) * .3) );
         x = x * .995; y = y * .995;",
        true,
    ),
    ("y = (r*6)/($PI); x = d;", true),
];

/// The number of a movement whose script is in the preset.
const OWN_SCRIPT: i32 = 32767;

/// Above so many pixels there is no room in the table for parts of pixels.
const MOST_SMOOTH: usize = 1 << 22;

/// Moves every pixel in the same way each frame.
pub(crate) struct Movement {
    kind: i32,
    script: String,
    averages: bool,
    /// 1 when pixels are pushed instead of fetched. With 2 this changes at a beat.
    pushes: i32,
    is_rectangular: bool,
    is_smooth: bool,
    wraps: bool,
    /// Where each pixel comes from. In a smooth one there are 32nds of a pixel in the top bits.
    places: Vec<u32>,
    has_parts: bool,
    size: (usize, usize),
}

impl Movement {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let mut kind = bytes.int(1);
        let mut script = String::new();
        let mut is_rectangular = false;
        if kind == OWN_SCRIPT {
            is_rectangular = bytes.0.starts_with(b"!rect ");
            if is_rectangular {
                bytes.take(6);
            }
            if bytes.first() == Some(1) {
                bytes.take(1);
                script = bytes.text();
            } else {
                script = bytes.fixed_text(256 - if is_rectangular { 6 } else { 0 });
            }
        }
        let averages = bytes.is(false);
        let pushes = bytes.int(0);
        let is_rectangular = bytes.is(is_rectangular);
        let is_smooth = bytes.is(false);
        let wraps = bytes.is(false);
        if kind == 0 {
            kind = bytes.int(0);
        }
        if kind != OWN_SCRIPT && !(0..=23).contains(&kind) {
            kind = 0;
        }
        Self {
            kind,
            script,
            averages,
            pushes,
            is_rectangular,
            is_smooth,
            wraps,
            places: Vec::new(),
            has_parts: false,
            size: (0, 0),
        }
    }

    fn fit(&mut self, frame: &mut Frame<'_>) {
        self.size = frame.size();
        let (width, height) = self.size;
        let count = width * height;
        self.places.clear();
        self.places.reserve_exact(count);
        self.has_parts =
            self.is_smooth && count < MOST_SMOOTH && !matches!(self.kind, 0 | 1 | 2 | 7);
        match self.kind {
            1 => {
                for at in 0..count as i32 {
                    let off =
                        frame.random.below(3) - 1 + (frame.random.below(3) - 1) * width as i32;
                    self.places
                        .push((at + off).clamp(0, count as i32 - 1) as u32);
                }
            }
            2 => {
                for y in 0..height {
                    let row = (0..width).map(|x| (y * width + (x + width / 64) % width) as u32);
                    self.places.extend(row);
                }
            }
            7 => {
                let closer = |at: usize, side: usize| {
                    let half = (side / 2) as i32;
                    (half + ((at & !1) as i32 - half) * 7 / 8) as usize
                };
                for y in 0..height {
                    for x in 0..width {
                        let place = if x & 2 != 0 || y & 2 != 0 {
                            y * width + x
                        } else {
                            closer(y, height) * width + closer(x, width)
                        };
                        self.places.push(place as u32);
                    }
                }
            }
            3..=17 => self.fit_formula(),
            _ => self.fit_script(frame),
        }
    }

    fn fit_formula(&mut self) {
        let (width, height) = self.size;
        let (half_x, half_y) = ((width / 2) as f64, (height / 2) as f64);
        let far = ((width * width + height * height) as f64 / 4.0).sqrt();
        let shift = if self.kind == 14 {
            8.0 * width as f64 / 256.0
        } else {
            0.0
        };
        for y in 0..height {
            for x in 0..width {
                let (across, down) = (x as f64 - half_x, y as f64 - half_y);
                let from = (down.atan2(across), across.hypot(down));
                let (angle, length) = formula(self.kind, from, far);
                let (sin, cos) = angle.sin_cos();
                self.push(
                    half_x + cos * length + 0.5 + shift,
                    half_y + sin * length + 0.5,
                );
            }
        }
    }

    fn fit_script(&mut self, frame: &mut Frame<'_>) {
        let (script, is_rectangular) = match self.kind {
            OWN_SCRIPT => (self.script.as_str(), self.is_rectangular),
            kind => SCRIPTS[(kind - 18).clamp(0, 5) as usize],
        };
        let mut code = Code::new(Texts {
            point: script,
            ..Texts::default()
        });
        let (width, height) = self.size;
        if !code.has_points() {
            self.has_parts = false;
            self.places.extend(0..(width * height) as u32);
            return;
        }
        let [d, r, x, y, sw, sh] = code.names(["d", "r", "x", "y", "sw", "sh"]);
        code.set(sw, width as f64);
        code.set(sh, height as f64);
        let far = (width as f64).hypot(height as f64) / 2.0;
        let (half_x, half_y) = ((width / 2) as f64, (height / 2) as f64);
        let round = if self.has_parts { 0.0 } else { 0.5 };
        for row in 0..height {
            for column in 0..width {
                let (across, down) = (column as f64 - half_x, row as f64 - half_y);
                code.set(x, across / half_x);
                code.set(y, down / half_y);
                code.set(d, across.hypot(down) / far);
                code.set(r, down.atan2(across) + PI * 0.5);
                code.point(frame);
                let (to_x, to_y) = if is_rectangular {
                    ((code.get(x) + 1.0) * half_x, (code.get(y) + 1.0) * half_y)
                } else {
                    let length = code.get(d) * far;
                    let (sin, cos) = (code.get(r) - PI * 0.5).sin_cos();
                    (half_x + cos * length, half_y + sin * length)
                };
                self.push(to_x + round, to_y + round);
            }
        }
    }

    fn push(&mut self, x: f64, y: f64) {
        let (width, height) = (self.size.0 as i32, self.size.1 as i32);
        let one = |value: f64, side: i32| -> (i32, i32) {
            let whole = place(value);
            if !self.has_parts {
                let whole = if self.wraps {
                    whole.rem_euclid(side)
                } else {
                    whole.clamp(0, side - 1)
                };
                return (whole, 0);
            }
            let part = ((value - f64::from(whole)) * 32.0) as i32 & 31;
            if self.wraps {
                (whole.rem_euclid(side - 1), part)
            } else if value.is_nan() || whole < 0 {
                (0, 0)
            } else if whole >= side - 1 {
                (side - 2, 31)
            } else {
                (whole, part)
            }
        };
        let ((x, part_x), (y, part_y)) = (one(x, width), one(y, height));
        let parts = (part_y as u32) << 22 | (part_x as u32) << 27;
        self.places.push((y * width + x) as u32 | parts);
    }
}

fn formula(kind: i32, (mut r, mut d): (f64, f64), far: f64) -> (f64, f64) {
    let part = d / far;
    match kind {
        3 | 14 => {
            r += 0.1 - 0.2 * part;
            d *= 0.96;
        }
        4 => {
            d *= 0.99 * (1.0 - r.sin() / 32.0);
            r += 0.03 * (d / far * PI * 4.0).sin();
        }
        5 => d *= 0.94 + (r * 32.0).cos() * 0.06,
        6 => {
            d *= 1.01 + (r * 4.0).cos() * 0.04;
            r += 0.03 * (d / far * PI * 4.0).sin();
        }
        8 => r += 0.1 * (part * PI * 5.0).sin(),
        9 | 10 => {
            d -= 8.0 * (part * PI).sin().powi(5);
            if kind == 10 {
                r += 0.1 * (d / far * PI / 2.0).cos().powi(3);
            }
        }
        11 => d *= 0.95 + (r * 5.0 - PI / 2.5).cos() * 0.03,
        12 => {
            r += 0.04;
            d *= 0.96 + (part * PI).cos() * 0.05;
        }
        13 => {
            let t = (part * PI).cos();
            r += 0.07 * t;
            d *= 0.98 + t * 0.10;
        }
        15 => d = far * 0.15,
        16 => r = (r * 3.0).cos(),
        17 => {
            d *= 1.0 - (part - 0.35) * 0.5;
            r += 0.1;
        }
        _ => {}
    }
    (r, d)
}

impl Effect for Movement {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        const PLACE: u32 = (1 << 22) - 1;
        if self.kind == 0 {
            return;
        }
        if self.size != frame.size() {
            self.fit(frame);
        }
        if self.pushes & 2 != 0 && frame.is_beat {
            self.pushes ^= 1;
        }
        let mask = if self.has_parts { PLACE } else { !0 };
        let image = &frame.image[..];
        let spare = &mut frame.spare[..];
        if self.pushes & 1 != 0 {
            if self.averages {
                spare.copy_from_slice(image);
            } else {
                spare.fill(0);
            }
            for (pixel, place) in image.iter().zip(&self.places) {
                if let Some(to) = spare.get_mut((place & mask) as usize) {
                    *to = blend::max(*to, *pixel);
                }
            }
        } else if self.has_parts {
            for (to, place) in spare.iter_mut().zip(&self.places) {
                let (x, y) = (place >> 27 << 3, (place >> 22 & 31) << 3);
                *to = between_at(image, self.size.0, (place & PLACE) as usize, x, y);
            }
        } else {
            for (to, place) in spare.iter_mut().zip(&self.places) {
                *to = image.get(*place as usize).copied().unwrap_or(0);
            }
        }
        if self.averages {
            blend::each(spare, image, average);
        }
        frame.turn();
    }
}

/// Moves pixels nearer or further by a script that knows only how far they are.
pub(crate) struct Distances {
    code: Code,
    averages: bool,
    is_smooth: bool,
    table: Vec<i32>,
}

impl Distances {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let scripts = bytes.scripts().unwrap_or_default();
        Self {
            code: Code::new(Texts::point_first(&scripts)),
            averages: bytes.is(false),
            is_smooth: bytes.is(false),
            table: Vec::new(),
        }
    }
}

impl Effect for Distances {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        let (width, height) = frame.size();
        let far = ((width * width + height * height) as f64 / 4.0).sqrt();
        let count = ((far + 32.9) as usize).max(33);
        let [d, b] = self.code.names(["d", "b"]);
        self.code.set(b, f64::from(u8::from(frame.is_beat)));
        self.code.step(frame);
        self.table.clear();
        if self.code.has_points() {
            for at in 0..count - 32 {
                self.code.set(d, at as f64 / (far - 1.0));
                self.code.point(frame);
                let value = self.code.get(d) * 256.0 * far / (at + 1) as f64;
                self.table.push(place(value));
            }
        }
        let last = self.table.last().copied().unwrap_or(0);
        self.table.resize(count, last);

        let (half_x, half_y) = ((width / 2) as i32, (height / 2) as i32);
        let image = &frame.image[..];
        let table = &self.table[..];
        for (y, to) in frame.spare.chunks_exact_mut(width).enumerate() {
            let down = y as i32 - half_y;
            for (x, to) in to.iter_mut().enumerate() {
                let across = x as i32 - half_x;
                let away = across * across - across + down * down + 256;
                let scale = table[((away as f32).sqrt() as usize).min(count - 1)];
                let from_x = scale.wrapping_mul(across).wrapping_add(128);
                let from_y = scale.wrapping_mul(down).wrapping_add(128);
                let (x, y) = (half_x + (from_x >> 8), half_y + (from_y >> 8));
                *to = if self.is_smooth {
                    let x = x.clamp(0, width as i32 - 2) as usize;
                    let y = y.clamp(0, height as i32 - 2) as usize;
                    let part = |value: i32| (value & 0xFF) as u32;
                    between_at(image, width, y * width + x, part(from_x), part(from_y))
                } else {
                    let x = x.clamp(0, width as i32 - 1) as usize;
                    let y = y.clamp(0, height as i32 - 1) as usize;
                    image[y * width + x]
                };
            }
        }
        if self.averages {
            blend::each(frame.spare, frame.image, average);
        }
        frame.turn();
    }
}

/// Swaps pixels with those near them.
pub(crate) struct Scatter {
    is_on: bool,
}

impl Scatter {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        Self {
            is_on: bytes.is(true),
        }
    }
}

impl Effect for Scatter {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if !self.is_on {
            return;
        }
        let width = frame.width;
        // Up to four lines and pixels each way, and twice as often none.
        let mut near = [0_isize; 64];
        for (at, near) in near.iter_mut().enumerate() {
            let off = |at: usize| at as isize - if at < 4 { 3 } else { 4 };
            *near = off(at / 8) * width as isize + off(at % 8);
        }
        let edge = (4 * width).min(frame.image.len() / 2);
        let end = frame.image.len() - edge;
        frame.spare[..edge].copy_from_slice(&frame.image[..edge]);
        frame.spare[end..].copy_from_slice(&frame.image[end..]);
        for at in edge..end {
            let from = at as isize + near[(frame.random.next() >> 7 & 63) as usize];
            let from = usize::try_from(from).unwrap_or(0);
            frame.spare[at] = frame.image[from.min(frame.image.len() - 1)];
        }
        frame.turn();
    }
}

/// Copies one half of the image to the other.
pub(crate) struct Mirror {
    is_on: bool,
    ways: i32,
    is_on_beats: bool,
    is_smooth: bool,
    slowness: u32,
    beat_ways: i32,
    last_ways: i32,
    /// How far each way has come, of 16. 0 is all of the way.
    shares: [u8; 4],
    is_coming: [bool; 4],
    frames: u32,
}

const TOP: usize = 0;
const BOTTOM: usize = 1;
const LEFT: usize = 2;
const RIGHT: usize = 3;

impl Mirror {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        Self {
            is_on: bytes.is(true),
            ways: bytes.int(1),
            is_on_beats: bytes.is(false),
            is_smooth: bytes.is(false),
            slowness: bytes.int(4).max(1) as u32,
            beat_ways: 0,
            last_ways: 0,
            shares: [0; 4],
            is_coming: [false; 4],
            frames: 0,
        }
    }

    /// How much of the other half to take, of 16. None when this way is not on.
    fn share(&self, ways: i32, way: usize) -> Option<u32> {
        let share = u32::from(self.shares[way]);
        if self.is_smooth && share > 0 {
            Some(share)
        } else {
            (ways & (1 << way) != 0).then_some(16)
        }
    }
}

/// `share` of 16 of `from` on `to`.
fn mirrored(to: &mut u32, from: u32, share: u32) {
    *to = if share == 16 {
        from
    } else {
        coarse(*to, from, share)
    };
}

impl Effect for Mirror {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if !self.is_on {
            return;
        }
        if frame.is_beat {
            self.beat_ways = frame.random.below(16) & self.ways;
        }
        let ways = if self.is_on_beats {
            self.beat_ways
        } else {
            self.ways
        };
        for way in 0..4 {
            if (ways ^ self.last_ways) & (1 << way) != 0 {
                self.is_coming[way] = ways & (1 << way) != 0;
                if self.shares[way] == 0 {
                    self.shares[way] = if self.is_coming[way] { 1 } else { 16 };
                }
            }
        }
        self.last_ways = ways;

        let width = frame.width;
        for (way, is_left) in [(LEFT, true), (RIGHT, false)] {
            let Some(share) = self.share(ways, way) else {
                continue;
            };
            for row in frame.image.chunks_exact_mut(width) {
                let (left, right) = row.split_at_mut(width / 2);
                for (left, right) in left.iter_mut().zip(right.iter_mut().rev()) {
                    if is_left {
                        mirrored(right, *left, share);
                    } else {
                        mirrored(left, *right, share);
                    }
                }
            }
        }
        let half = frame.height / 2 * width;
        for (way, is_top) in [(TOP, true), (BOTTOM, false)] {
            let Some(share) = self.share(ways, way) else {
                continue;
            };
            let (top, bottom) = frame.image.split_at_mut(half);
            let bottom = bottom.chunks_exact_mut(width).rev();
            for (top, bottom) in top.chunks_exact_mut(width).zip(bottom) {
                for (top, bottom) in top.iter_mut().zip(bottom) {
                    if is_top {
                        mirrored(bottom, *top, share);
                    } else {
                        mirrored(top, *bottom, share);
                    }
                }
            }
        }
        self.frames += 1;
        if self.is_smooth && self.frames >= self.slowness {
            self.frames = 0;
            for (share, is_coming) in self.shares.iter_mut().zip(self.is_coming) {
                if *share > 0 {
                    *share = if is_coming { *share + 1 } else { *share - 1 } % 16;
                }
            }
        }
    }
}

/// Large pixels.
pub(crate) struct Mosaic {
    is_on: bool,
    count: i32,
    beat_count: i32,
    mix: Mix,
    is_on_beats: bool,
    frames: i32,
    count_now: i32,
    frames_left: i32,
}

impl Mosaic {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let is_on = bytes.is(true);
        let count = bytes.int(50).clamp(1, 100);
        Self {
            is_on,
            count,
            beat_count: bytes.int(50).clamp(1, 100),
            mix: Mix::of_switches(bytes.is(false), bytes.is(false)),
            is_on_beats: bytes.is(false),
            frames: bytes.int(15).max(1),
            count_now: count,
            frames_left: 0,
        }
    }
}

/// Which pixel each of a side is taken from when there are only `count` of them.
struct Larger {
    step: usize,
    from: usize,
    gone: usize,
}

impl Larger {
    fn new(side: usize, count: i32) -> Self {
        let step = (side << 16) / count.max(1) as usize;
        Self {
            step,
            from: step >> 17,
            gone: 0,
        }
    }

    #[inline(always)]
    fn next(&mut self) {
        self.gone += 1 << 16;
        if self.gone >= self.step {
            self.from += self.gone >> 16;
            self.gone -= self.step;
        }
    }
}

impl Effect for Mosaic {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if !self.is_on {
            return;
        }
        if self.is_on_beats && frame.is_beat {
            self.count_now = self.beat_count;
            self.frames_left = self.frames;
        } else if self.frames_left == 0 {
            self.count_now = self.count;
        }
        if self.count_now < 100 {
            let (width, height) = frame.size();
            let mut rows = Larger::new(height, self.count_now);
            for to in frame.spare.chunks_exact_mut(width) {
                let from = &frame.image[rows.from.min(height - 1) * width..][..width];
                let mut columns = Larger::new(width, self.count_now);
                for to in to {
                    *to = from[columns.from.min(width - 1)];
                    columns.next();
                }
                rows.next();
            }
            if self.mix == Mix::Replace {
                frame.turn();
            } else {
                self.mix.image(frame.image, frame.spare, width);
            }
        }
        if self.frames_left > 0 {
            self.frames_left -= 1;
            if self.frames_left > 0 {
                let step = (self.count - self.beat_count).abs() / self.frames;
                let is_more = self.beat_count > self.count;
                self.count_now += if is_more { -step } else { step };
                self.count_now = self.count_now.max(1);
            }
        }
    }
}

/// Drops that fall in water at a beat.
pub(crate) struct WaterDrops {
    is_on: bool,
    density: u32,
    depth: i32,
    is_random: bool,
    place: (i32, i32),
    radius: i32,
    /// How high the water is, now and a frame ago.
    heights: [Vec<i16>; 2],
    size: (usize, usize),
}

impl WaterDrops {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        Self {
            is_on: bytes.is(true),
            density: bytes.int(6).clamp(0, 31) as u32,
            depth: bytes.int(600).clamp(-10_000, 10_000),
            is_random: bytes.is(false),
            place: (bytes.int(1).clamp(0, 2), bytes.int(1).clamp(0, 2)),
            radius: bytes.int(40).clamp(1, 4096),
            heights: [Vec::new(), Vec::new()],
            size: (0, 0),
        }
    }

    fn drop(&mut self, frame: &mut Frame<'_>) {
        let (width, height) = frame.sides();
        let (radius, x, y);
        if self.is_random {
            radius = (self.radius * width.max(height) / 100).max(1);
            x = 1 + radius + frame.random.below(width - 2 * radius - 1);
            y = 1 + radius + frame.random.below(height - 2 * radius - 1);
        } else {
            radius = self.radius;
            x = width * (self.place.0 + 1) / 4;
            y = height * (self.place.1 + 1) / 4;
        }
        let scale = 1024.0 / f64::from(radius);
        for row in (y - radius).max(1)..(y + radius).min(height - 1) {
            for column in (x - radius).max(1)..(x + radius).min(width - 1) {
                let away = (column - x).pow(2) + (row - y).pow(2);
                if away < radius * radius {
                    let wave = (f64::from(away).sqrt() * scale).cos() + 65535.0;
                    let deeper = (wave * f64::from(-self.depth)) as i32 >> 19;
                    let height = &mut self.heights[0][(row * width + column) as usize];
                    *height = height.saturating_add(deeper as i16);
                }
            }
        }
    }

    /// Lets the waves go on for a frame.
    fn flow(&mut self) {
        let width = self.size.0;
        let [now, last] = &mut self.heights;
        for start in (width..now.len() - width).step_by(width) {
            let row = |start: usize, off: usize| &now[start + off..start + off + width - 2];
            let (above, below) = (start - width, start + width);
            let sides = [row(start, 0), row(start, 2)];
            let above = [row(above, 0), row(above, 1), row(above, 2)];
            let below = [row(below, 0), row(below, 1), row(below, 2)];
            for (x, height) in last[start + 1..start + width - 1].iter_mut().enumerate() {
                let sum =
                    |rows: &[&[i16]]| -> i32 { rows.iter().map(|row| i32::from(row[x])).sum() };
                let all = sum(&sides) + sum(&above) + sum(&below);
                let next = (all >> 2) - i32::from(*height);
                let next = next - (next >> self.density);
                *height = next.clamp(-32768, 32767) as i16;
            }
        }
        self.heights.swap(0, 1);
    }
}

impl Effect for WaterDrops {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if !self.is_on {
            return;
        }
        if self.size != frame.size() {
            self.size = frame.size();
            for heights in &mut self.heights {
                heights.clear();
                heights.resize(self.size.0 * self.size.1, 0);
            }
        }
        if frame.is_beat {
            self.drop(frame);
        }
        let width = self.size.0;
        frame.spare.copy_from_slice(frame.image);
        let heights = &self.heights[0];
        for start in (width..heights.len() - width).step_by(width) {
            let row = &heights[start..start + width];
            let below = &heights[start + width..start + 2 * width];
            for x in 1..width - 1 {
                let across = (i32::from(row[x]) - i32::from(row[x + 1])) >> 3;
                let down = (i32::from(row[x]) - i32::from(below[x])) >> 3;
                if across | down != 0 {
                    let from = (start + x) as i64 + i64::from(down) * width as i64;
                    let from = usize::try_from(from + i64::from(across)).unwrap_or(usize::MAX);
                    if let Some(pixel) = frame.image.get(from) {
                        frame.spare[start + x] = *pixel;
                    }
                }
            }
        }
        self.flow();
        frame.turn();
    }
}
