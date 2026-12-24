//! `MilkDrop` presets (`.milk`): numbers by name, and lines of code for each frame and point.

use std::collections::BTreeMap;
use std::f64::consts::{E, PI, TAU};
use std::str::FromStr;

use super::canvas::{colour_of, Canvas, Pen, Warp, HEIGHT, WIDTH};
use super::script::{Name, Scope, Script};
use super::Sound;

/// How many shapes and waves of its own a preset can have.
const MOST: usize = 4;

/// The numbers of the preset that its code can change, with what they are when it does not.
const CHANGING: [(&str, f64); 15] = [
    ("zoom", 1.01),
    ("rot", 0.0),
    ("dx", 0.0),
    ("dy", 0.0),
    ("sx", 1.0),
    ("sy", 1.0),
    ("cx", 0.5),
    ("cy", 0.5),
    ("decay", 0.96),
    ("wave_r", 0.5),
    ("wave_g", 0.8),
    ("wave_b", 1.0),
    ("wave_a", 0.9),
    ("wave_x", 0.5),
    ("wave_y", 0.5),
];

/// The least and most of the first of those, when they move the picture.
const LIMITS: [(f64, f64); 9] = [
    (0.85, 1.18),
    (-0.35, 0.35),
    (-0.1, 0.1),
    (-0.1, 0.1),
    (0.85, 1.15),
    (0.85, 1.15),
    (0.0, 1.0),
    (0.0, 1.0),
    (0.55, 0.992),
];

const SOUND: [&str; 12] = [
    "bass", "mid", "treb", "bass_att", "mid_att", "treb_att", "time", "frame", "fps", "progress",
    "pi", "e",
];

/// The numbers of a shape, with what they are when the preset does not say.
const SHAPE: [(&str, f64); 12] = [
    ("x", 0.5),
    ("y", 0.5),
    ("rad", 0.1),
    ("ang", 0.0),
    ("r", 1.0),
    ("g", 1.0),
    ("b", 1.0),
    ("a", 1.0),
    ("r2", 0.0),
    ("g2", 0.0),
    ("b2", 0.0),
    ("a2", 0.0),
];

/// Lines of code in the order of their numbers, which need not be the order in the file.
type Lines<'a> = BTreeMap<i32, &'a str>;

/// A frame around the picture.
#[derive(Debug, Clone, Copy, Default)]
struct Border {
    r: f64,
    g: f64,
    b: f64,
    a: f64,
    size: f64,
}

#[derive(Debug)]
struct Shape {
    is_on: bool,
    sides: i32,
    is_additive: bool,
    values: [f64; SHAPE.len()],
    frame: Script,
}

#[derive(Debug)]
struct Wave {
    is_on: bool,
    samples: i32,
    is_additive: bool,
    is_dots: bool,
    is_thick: bool,
    scaling: f64,
    colour: [f64; 4],
    frame: Script,
    point: Script,
}

/// Where the numbers the preset works with are.
#[derive(Debug)]
struct Names {
    sound: [Name; SOUND.len()],
    changing: [Name; CHANGING.len()],
    shape: [Name; SHAPE.len()],
    colour: [Name; 4],
    sample: [Name; 3],
    at: [Name; 2],
}

#[derive(Debug)]
pub(super) struct Milk {
    scope: Scope,
    names: Names,
    frames: u32,
    values: [f64; CHANGING.len()],
    mode: i32,
    scale: f64,
    is_dots: bool,
    pen: Pen,
    outer: Border,
    inner: Border,
    init: Script,
    frame: Script,
    shapes: [Shape; MOST],
    waves: [Wave; MOST],
}

/// Whether a switch of the preset is on.
fn is_on(number: f64) -> bool {
    number > 0.5
}

/// The number after a prefix, 0 when nothing is there.
fn index(key: &str, prefix: &str) -> Option<i32> {
    match key.strip_prefix(prefix)?.trim() {
        "" => Some(0),
        number => i32::from_str(number).ok(),
    }
}

/// Splits `shape_2_per_frame1` after `shape_` into 2 and `_per_frame1`.
fn part<'a>(key: &'a str, prefix: &str) -> Option<(usize, &'a str)> {
    let rest = key.strip_prefix(prefix)?;
    let number = rest.chars().next()?.to_digit(10)? as usize;
    (number < MOST).then_some((number, &rest[1..]))
}

impl Shape {
    fn set(&mut self, key: &str, number: f64) {
        match key {
            "enabled" => self.is_on = is_on(number),
            "sides" => self.sides = (number as i32).clamp(3, 64),
            "additive" => self.is_additive = is_on(number),
            _ => {
                if let Some(place) = SHAPE.iter().position(|(name, _)| *name == key) {
                    self.values[place] = number;
                }
            }
        }
    }
}

impl Wave {
    fn set(&mut self, key: &str, number: f64) {
        match key {
            "enabled" => self.is_on = is_on(number),
            "samples" => self.samples = (number as i32).clamp(16, 512),
            "bdrawdots" | "busedots" => self.is_dots = is_on(number),
            "badditive" => self.is_additive = is_on(number),
            "thick" => self.is_thick = is_on(number),
            "scaling" => self.scaling = number,
            "r" => self.colour[0] = number,
            "g" => self.colour[1] = number,
            "b" => self.colour[2] = number,
            "a" => self.colour[3] = number,
            _ => {}
        }
    }
}

impl Border {
    fn set(&mut self, key: &str, number: f64) {
        match key {
            "r" => self.r = number,
            "g" => self.g = number,
            "b" => self.b = number,
            "a" => self.a = number,
            "size" => self.size = number,
            _ => {}
        }
    }

    fn draw(&self, canvas: &mut Canvas) {
        if self.a > 0.02 && self.size > 0.001 {
            canvas.border(self.size, colour_of(self.r, self.g, self.b, self.a));
        }
    }
}

impl Milk {
    /// Reads a preset. What is not understood is passed over, so that empty text is the plain look.
    pub fn read(text: &str) -> Self {
        let mut milk = Self::plain();
        let (mut init, mut frame) = (Lines::new(), Lines::new());
        let mut shape_frames: [Lines<'_>; MOST] = Default::default();
        let mut wave_frames: [Lines<'_>; MOST] = Default::default();
        let mut wave_points: [Lines<'_>; MOST] = Default::default();
        for line in text.trim_start_matches('\u{FEFF}').lines().map(str::trim) {
            if line.starts_with('[') || line.starts_with("//") {
                continue;
            }
            let Some((key, value)) = line.split_once('=') else {
                continue;
            };
            let (key, value) = (key.trim().to_ascii_lowercase(), value.trim());
            let code = if let Some(at) = index(&key, "per_frame_init_") {
                Some((&mut init, at))
            } else if let Some(at) = index(&key, "per_frame_") {
                Some((&mut frame, at))
            } else if let Some((shape, rest)) = part(&key, "shape_") {
                index(rest, "_per_frame").map(|at| (&mut shape_frames[shape], at))
            } else if let Some((wave, rest)) = part(&key, "wave_") {
                let frame = index(rest, "_per_frame").map(|at| (&mut wave_frames[wave], at));
                frame.or_else(|| index(rest, "_per_point").map(|at| (&mut wave_points[wave], at)))
            } else {
                None
            };
            if let Some((lines, at)) = code {
                lines.insert(at, value);
            } else if let Some(number) = value.parse().ok().filter(|n: &f64| n.is_finite()) {
                milk.set(&key, number);
            }
        }
        let scope = &mut milk.scope;
        let mut script = |lines: Lines<'_>| Script::read(lines.into_values(), scope);
        milk.init = script(init);
        milk.frame = script(frame);
        for (shape, frame) in milk.shapes.iter_mut().zip(shape_frames) {
            shape.frame = script(frame);
        }
        let code = wave_frames.into_iter().zip(wave_points);
        for (wave, (frame, point)) in milk.waves.iter_mut().zip(code) {
            (wave.frame, wave.point) = (script(frame), script(point));
        }
        milk
    }

    fn plain() -> Self {
        let mut scope = Scope::default();
        let names = Names {
            sound: scope.names(SOUND),
            changing: scope.names(CHANGING.map(|(name, _)| name)),
            shape: scope.names(SHAPE.map(|(name, _)| name)),
            colour: scope.names(["r", "g", "b", "a"]),
            sample: scope.names(["sample", "value1", "value2"]),
            at: scope.names(["x", "y"]),
        };
        Self {
            scope,
            names,
            frames: 0,
            values: CHANGING.map(|(_, value)| value),
            mode: 0,
            scale: 1.0,
            is_dots: false,
            pen: Pen::default(),
            outer: Border::default(),
            inner: Border::default(),
            init: Script::default(),
            frame: Script::default(),
            shapes: [(); MOST].map(|()| Shape {
                is_on: false,
                sides: 4,
                is_additive: false,
                values: SHAPE.map(|(_, value)| value),
                frame: Script::default(),
            }),
            waves: [(); MOST].map(|()| Wave {
                is_on: false,
                samples: 128,
                is_additive: false,
                is_dots: false,
                is_thick: false,
                scaling: 1.0,
                colour: [1.0; 4],
                frame: Script::default(),
                point: Script::default(),
            }),
        }
    }

    /// Takes a number of the preset. `key` is in lower case.
    fn set(&mut self, key: &str, number: f64) {
        if let Some((shape, rest)) = part(key, "shapecode_") {
            self.shapes[shape].set(rest.trim_start_matches('_'), number);
            return;
        }
        if let Some((wave, rest)) = part(key, "wavecode_") {
            self.waves[wave].set(rest.trim_start_matches('_'), number);
            return;
        }
        if let Some(rest) = key.strip_prefix("ob_") {
            self.outer.set(rest, number);
            return;
        }
        if let Some(rest) = key.strip_prefix("ib_") {
            self.inner.set(rest, number);
            return;
        }
        match key {
            "nwavemode" | "wave_mode" => self.mode = number as i32,
            "fwavescale" => self.scale = number.clamp(0.1, 4.0),
            "bwavedots" => self.is_dots = is_on(number),
            "bwavethick" => self.pen.thick = is_on(number),
            "badditivewaves" => self.pen.additive = is_on(number),
            // Only this name is the preset's own.
            "decay" => {}
            _ => {
                let (key, number) = match key {
                    "fdecay" => ("decay", number.clamp(0.50, 0.996)),
                    "zoom" => (key, number.clamp(0.85, 1.18)),
                    "rot" => (key, number.clamp(-0.5, 0.5)),
                    "wave_r" | "wave_g" | "wave_b" | "wave_a" => (key, number.clamp(0.0, 1.0)),
                    _ => (key, number),
                };
                if let Some(place) = CHANGING.iter().position(|(name, _)| *name == key) {
                    self.values[place] = number;
                }
            }
        }
    }

    pub fn draw(&mut self, canvas: &mut Canvas, sound: &Sound<'_>) {
        let is_first = self.frames == 0;
        self.frames = self.frames.wrapping_add(1);
        let [bass, mid, treble] = [sound.bass, sound.mid, sound.treble].map(f64::from);
        let given = [
            bass * 2.4,
            mid * 2.4,
            treble * 2.4,
            bass * 2.1,
            mid * 2.1,
            treble * 2.1,
            sound.phase * 2.0,
            f64::from(self.frames),
            30.0,
            f64::from(self.frames % 900) / 900.0,
            PI,
            E,
        ];
        self.scope.set_all(self.names.sound, given);
        self.scope.set_all(self.names.changing, self.values);
        if is_first {
            self.init.run(&mut self.scope);
        }
        self.frame.run(&mut self.scope);

        let changed = self.scope.get_all(self.names.changing);
        let mut moves = [0.0; LIMITS.len()];
        for ((to, value), (least, most)) in moves.iter_mut().zip(changed).zip(LIMITS) {
            *to = value.clamp(least, most) as f32;
        }
        let [zoom, turn, dx, dy, sx, sy, cx, cy, fade] = moves;
        canvas.warp(&Warp {
            zoom,
            turn,
            dx,
            dy,
            sx,
            sy,
            cx,
            cy,
            fade,
        });
        self.outer.draw(canvas);
        self.inner.draw(canvas);

        let [r, g, b, a, x, y] = [9, 10, 11, 12, 13, 14].map(|place: usize| changed[place]);
        if a > 0.02 {
            let centre = (x * WIDTH as f64, (1.0 - y) * HEIGHT as f64);
            self.draw_main_wave(canvas, sound, centre, colour_of(r, g, b, a));
        }
        for shape in self.shapes.iter().filter(|shape| shape.is_on) {
            shape.draw(canvas, &mut self.scope, &self.names);
        }
        for wave in self.waves.iter().filter(|wave| wave.is_on) {
            wave.draw(canvas, sound, &mut self.scope, &self.names);
        }
    }

    fn draw_main_wave(
        &self,
        canvas: &mut Canvas,
        sound: &Sound<'_>,
        (cx, cy): (f64, f64),
        colour: u32,
    ) {
        const COUNT: i32 = 160;
        let (phase, scale) = (sound.phase, self.scale);
        let pen = Pen { colour, ..self.pen };
        let around = |angle: f64, radius: f64| {
            let y = (cy + angle.sin() * radius) as i32;
            ((cx + angle.cos() * radius) as i32, y)
        };
        let mut last = None;
        for i in 0..=COUNT {
            let t = f64::from(i) / f64::from(COUNT);
            let level = sound.levels.at(t);
            let next = match self.mode % 8 {
                // A ring.
                0 => {
                    let angle = t * TAU;
                    let radius =
                        55.0 + f64::from(level * 110.0) * scale + f64::from(sound.bass * 25.0);
                    around(angle, radius * (1.0 + 0.08 * (angle * 4.0 + phase).sin()))
                }
                // A spiral.
                1 => {
                    let radius = 20.0 + t * 130.0 * scale + f64::from(level * 60.0);
                    around(t * TAU * 2.0 + phase * 1.4, radius)
                }
                // A line across.
                2 => {
                    let height = 10.0 + f64::from(level * 135.0) * scale;
                    let y = cy + (t * TAU * 6.0 + phase * 3.0).sin() * height;
                    ((t * (WIDTH as f64 - 40.0) + 20.0) as i32, y as i32)
                }
                // A flower.
                _ => {
                    let angle = t * TAU + phase * 0.4;
                    let lobes = (angle * 3.0 - phase).cos() * 28.0;
                    around(angle, 45.0 + f64::from(level * 120.0) * scale + lobes)
                }
            };
            if self.is_dots {
                canvas.plot(next.0, next.1, pen);
            } else if let Some(last) = last {
                canvas.line(last, next, pen);
            }
            last = Some(next);
        }
    }
}

impl Shape {
    fn draw(&self, canvas: &mut Canvas, scope: &mut Scope, names: &Names) {
        scope.set_all(names.shape, self.values);
        self.frame.run(scope);
        let [x, y, radius, turn, r, g, b, a, ..] = scope.get_all(names.shape);
        let centre = (x * WIDTH as f64, (1.0 - y) * HEIGHT as f64);
        let radius = radius.clamp(0.01, 0.9) * HEIGHT as f64 * 0.5;
        let pen = Pen {
            colour: colour_of(r, g, b, a.max(0.25)),
            additive: self.is_additive,
            thick: false,
        };
        canvas.polygon(centre, radius, self.sides, turn, pen);
    }
}

impl Wave {
    fn draw(&self, canvas: &mut Canvas, sound: &Sound<'_>, scope: &mut Scope, names: &Names) {
        scope.set_all(names.colour, self.colour);
        self.frame.run(scope);
        let mut last = None;
        for i in 0..self.samples {
            let t = f64::from(i) / f64::from(self.samples - 1);
            let level = f64::from(sound.levels.at(t)) * self.scaling;
            let turn = t * TAU * 2.0 + sound.phase * 2.0;
            let first = level * turn.sin();
            scope.set_all(names.sample, [t, first, level * turn.cos()]);
            scope.set_all(names.at, [t, 0.5 + first * 0.25]);
            self.point.run(scope);
            let [x, y] = scope.get_all(names.at);
            let [r, g, b, a] = scope.get_all(names.colour);
            let pen = Pen {
                colour: colour_of(r, g, b, a.max(0.25)),
                additive: self.is_additive,
                thick: self.is_thick,
            };
            let y = ((1.0 - y) * HEIGHT as f64) as i32;
            let next = ((x * WIDTH as f64) as i32, y);
            if self.is_dots {
                canvas.plot(next.0, next.1, pen);
            } else if let Some(last) = last {
                canvas.line(last, next, pen);
            }
            last = Some(next);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_preset_is_read() {
        let milk = Milk::read(
            "[preset00]\r\nfDecay=2\r\nzoom=1.1\r\nnWaveMode=2\r\nob_size=0.05\r\n\
             per_frame_2=b = a + 1;\r\nper_frame_1=a = 4\r\n// zoom=1\r\n\
             shapecode_1_enabled=1\r\nshapecode_1_sides=500\r\nshape_1_per_frame1=x = 0.2;\r\n\
             wavecode_3_enabled=1\r\nwave_3_per_point1=y = 0.1\r\nwavecode_9_enabled=1\r\nnonsense",
        );
        assert_eq!(milk.mode, 2);
        assert!((milk.values[8] - 0.996).abs() < 1e-9 && (milk.values[0] - 1.1).abs() < 1e-9);
        assert!((milk.outer.size - 0.05).abs() < 1e-9);
        assert!(milk.shapes[1].is_on && milk.shapes[1].sides == 64);
        assert!(!milk.shapes[1].frame.is_empty() && !milk.waves[3].point.is_empty());
        // Line 1 runs before line 2.
        let mut scope = milk.scope;
        milk.frame.run(&mut scope);
        let b = scope.name("b");
        assert!((scope.get(b) - 5.0).abs() < 1e-9);
    }
}
