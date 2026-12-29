//! Effects that draw what scripts say.

use rise_eel::Name;

use crate::blend::{Mix, WHITE};
use crate::bytes::Bytes;
use crate::code::{Code, Texts};
use crate::effects::grids::colour_from;
use crate::effects::shapes::Colours;
use crate::effects::Effect;
use crate::frame::{colour_of, place, Frame};
use crate::sound::Heard;

const SAMPLES: usize = rise_eel::Sound::SAMPLES;

/// Points or lines along the sound, placed by a script.
pub(crate) struct SuperScope {
    code: Code,
    names: Names,
    source: i32,
    colours: Colours,
    draws_lines: bool,
}

struct Names {
    place: [Name; 2],
    colour: [Name; 3],
    count: Name,
    beat: Name,
    index: Name,
    value: Name,
    size: [Name; 2],
    line_size: Name,
    skip: Name,
    draw_mode: Name,
}

impl SuperScope {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let scripts = bytes.scripts().unwrap_or_default();
        let mut code = Code::new(Texts::point_first(&scripts));
        let [count, beat, index, value] = code.names(["n", "b", "i", "v"]);
        let [line_size, skip, draw_mode] = code.names(["linesize", "skip", "drawmode"]);
        code.set(count, 100.0);
        Self {
            names: Names {
                place: code.names(["x", "y"]),
                colour: code.names(["red", "green", "blue"]),
                count,
                beat,
                index,
                value,
                size: code.names(["w", "h"]),
                line_size,
                skip,
                draw_mode,
            },
            code,
            source: bytes.int(2),
            colours: Colours::read(&mut bytes),
            draws_lines: bytes.is(false),
        }
    }
}

impl Effect for SuperScope {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        let Some(colour) = self.colours.next() else {
            return;
        };
        let names = &self.names;
        let (width, height) = (frame.width as f64, frame.height as f64);
        self.code.set(names.size[0], width);
        self.code.set(names.size[1], height);
        self.code
            .set(names.beat, f64::from(u8::from(frame.is_beat)));
        for (name, shift) in names.colour.iter().zip([16, 8, 0]) {
            self.code
                .set(*name, f64::from(colour >> shift & 0xFF) / 255.0);
        }
        self.code.set(names.skip, 0.0);
        self.code.set(names.line_size, f64::from(frame.pen.width));
        self.code
            .set(names.draw_mode, f64::from(u8::from(self.draws_lines)));
        self.code.step(frame);
        if !self.code.has_points() {
            return;
        }

        let channel = (self.source & 3).min(2) as usize;
        let channel = if self.source & 4 == 0 {
            &frame.heard.waveform[channel]
        } else {
            &frame.heard.spectrum[channel]
        };
        let count = self.code.get(names.count).clamp(0.0, 131_072.0) as usize;
        let last = count.saturating_sub(1).max(1) as f64;
        let mut from = None;
        for at in 0..count {
            let value = Heard::at(channel, (at * SAMPLES) as f32 / count as f32);
            self.code.set(names.value, f64::from(value) / 128.0 - 1.0);
            self.code.set(names.index, at as f64 / last);
            self.code.set(names.skip, 0.0);
            self.code.point(frame);
            let to = (
                place((self.code.get(names.place[0]) + 1.0) * width * 0.5),
                place((self.code.get(names.place[1]) + 1.0) * height * 0.5),
            );
            if self.code.get(names.skip) < 0.00001 {
                let colour = colour_from(&self.code, names.colour);
                if self.code.get(names.draw_mode) < 0.00001 {
                    frame.dot(to.0, to.1, colour);
                } else if let Some(from) = from {
                    if colour != 0 || frame.pen.mix != Mix::Add {
                        let wide = place(self.code.get(names.line_size) + 0.5);
                        frame.wide_line(from, to, colour, wide);
                    }
                }
            }
            from = Some(to);
        }
    }
}

/// The spectrum as a line from top to bottom, one more to the right each frame.
pub(crate) struct TimeScope {
    is_on: bool,
    colour: u32,
    mix: Option<Mix>,
    bands: usize,
    x: usize,
}

impl TimeScope {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let is_on = bytes.is(true);
        let colour = bytes.colour(WHITE);
        let blend = bytes.int(2);
        let averages = bytes.is(false);
        bytes.int(2);
        Self {
            is_on,
            colour,
            mix: (blend != 2).then(|| Mix::of_switches(blend == 1, averages)),
            bands: bytes.int(576).clamp(0, SAMPLES as i32) as usize,
            x: 0,
        }
    }
}

impl Effect for TimeScope {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if !self.is_on {
            return;
        }
        let mix = self.mix.unwrap_or(frame.pen.mix);
        self.x = (self.x + 1) % frame.width;
        let height = frame.height;
        for (y, row) in frame.image.chunks_exact_mut(frame.width).enumerate() {
            let light = u32::from(frame.heard.spectrum[0][y * self.bands / height]);
            let part = |shift: u32| (self.colour >> shift & 0xFF) * light / 256;
            let colour = colour_of(part(16), part(8), part(0));
            row[self.x] = mix.one(row[self.x], colour);
        }
    }
}

/// Triangles whose corners a script gives.
pub(crate) struct Triangles {
    code: Code,
    count: Name,
    index: Name,
    size: [Name; 2],
    places: [Name; 6],
    colour: [Name; 3],
    others: [Name; 6],
    skip: Name,
    depth: [Name; 3],
    /// How near what was drawn in each pixel is. Only made when a script asks for it.
    near: Vec<f32>,
}

impl Triangles {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let scripts = [(); 4].map(|()| bytes.ended_text());
        let mut code = Code::new(Texts::point_last(&scripts));
        let [count, index, skip] = code.names(["n", "i", "skip"]);
        Self {
            count,
            index,
            size: code.names(["w", "h"]),
            places: code.names(["x1", "y1", "x2", "y2", "x3", "y3"]),
            colour: code.names(["red1", "green1", "blue1"]),
            others: code.names(["red2", "green2", "blue2", "red3", "green3", "blue3"]),
            skip,
            depth: code.names(["z1", "zbuf", "zbclear"]),
            near: Vec::new(),
            code,
        }
    }

    fn triangle(&mut self, frame: &mut Frame<'_>, mut corners: [(i32, i32); 3], colour: u32) {
        corners.sort_by_key(|corner| corner.1);
        let [top, middle, bottom] = corners;
        let along = |from: (i32, i32), to: (i32, i32), y: i32| {
            let down = i64::from(to.1 - from.1).max(1);
            from.0 + (i64::from(to.0 - from.0) * i64::from(y - from.1) / down) as i32
        };
        let uses_depth = self.code.get(self.depth[1]) != 0.0;
        let near = self.code.get(self.depth[0]).clamp(0.0, 40_000.0) as f32;
        let mix = frame.pen.mix;
        for y in (top.1 + 1).max(0)..bottom.1.min(frame.height as i32) {
            let one = if y <= middle.1 {
                along(top, middle, y)
            } else {
                along(middle, bottom, y)
            };
            let other = along(top, bottom, y);
            let (from, to) = (one.min(other), one.max(other));
            if !uses_depth {
                frame.row(y, from, to, colour, mix);
                continue;
            }
            for x in from.max(0)..to.min(frame.width as i32) {
                let at = y as usize * frame.width + x as usize;
                if near >= self.near[at] {
                    self.near[at] = near;
                    frame.image[at] = colour;
                }
            }
        }
    }
}

impl Effect for Triangles {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        self.code.begin(frame);
        let (width, height) = frame.size();
        self.code.set(self.size[0], width as f64);
        self.code.set(self.size[1], height as f64);
        for name in self.places {
            self.code.set(name, 0.0);
        }
        for name in self.colour.into_iter().chain(self.others) {
            self.code.set(name, 1.0);
        }
        self.code.step(frame);
        let clears = self.code.get(self.depth[2]) != 0.0;
        if clears || self.near.len() != width * height {
            self.near.clear();
            self.near.resize(width * height, 0.0);
        }
        let count = self.code.get(self.count).round().clamp(0.0, 65_536.0) as usize;
        let last = count.saturating_sub(1).max(1) as f64;
        let half = ((width as f64 - 1.0) / 2.0, (height as f64 - 1.0) / 2.0);
        for at in 0..count {
            self.code.set(self.index, at as f64 / last);
            self.code.set(self.skip, 0.0);
            self.code.point(frame);
            if self.code.get(self.skip) != 0.0 {
                continue;
            }
            let corner = |at: usize| {
                (
                    place((self.code.get(self.places[at]) + 1.0) * half.0),
                    place((self.code.get(self.places[at + 1]) + 1.0) * half.1),
                )
            };
            let corners = [corner(0), corner(2), corner(4)];
            let colour = colour_from(&self.code, self.colour);
            self.triangle(frame, corners, colour);
        }
    }
}
