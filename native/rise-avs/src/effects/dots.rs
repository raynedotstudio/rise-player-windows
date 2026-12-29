//! Effects that draw dots.

use crate::blend::{Mix, WHITE};
use crate::bytes::Bytes;
use crate::effects::shapes::Colours;
use crate::effects::Effect;
use crate::frame::{colour_of, place, Frame};
use crate::sound::Channel;

const ROW: usize = 64;

/// Turns and moves points of a scene, three rows of four.
struct Turn([[f32; 4]; 3]);

impl Turn {
    /// Around the upright axis, then tipped, then moved away.
    fn new(round: f32, tipped: f32, down: f32, away: f32) -> Self {
        let (round_sin, round_cos) = round.to_radians().sin_cos();
        let (tip_sin, tip_cos) = tipped.to_radians().sin_cos();
        // The first turn, as rows: about the second axis.
        let first = [
            [round_cos, 0.0, -round_sin],
            [0.0, 1.0, 0.0],
            [round_sin, 0.0, round_cos],
        ];
        let second = [
            [1.0, 0.0, 0.0],
            [0.0, tip_cos, tip_sin],
            [0.0, -tip_sin, tip_cos],
        ];
        let moved = [0.0, down, away];
        let mut rows = [[0.0; 4]; 3];
        for (row, values) in rows.iter_mut().enumerate() {
            for column in 0..3 {
                values[column] = (0..3).map(|at| second[row][at] * first[at][column]).sum();
            }
            values[3] = moved[row];
        }
        Self(rows)
    }

    fn apply(&self, x: f32, y: f32, z: f32) -> [f32; 3] {
        self.0
            .map(|row| x * row[0] + y * row[1] + z * row[2] + row[3])
    }
}

/// How large a scene is drawn, which was made for 640 by 480.
fn scene_scale(frame: &Frame<'_>) -> f32 {
    (frame.width as f32 * 440.0 / 640.0).min(frame.height as f32 * 440.0 / 480.0)
}

/// Sixty-four colours that go through the five of an effect.
fn colour_steps(colours: [u32; 5]) -> [u32; 64] {
    let mut steps = [0; 64];
    for (at, step) in steps.iter_mut().enumerate() {
        let (from, to) = (colours[at / 16], colours[at / 16 + 1]);
        let share = (at % 16) as i32;
        let part = |shift: u32| {
            let (from, to) = ((from >> shift & 0xFF) as i32, (to >> shift & 0xFF) as i32);
            (((from << 16) + (to - from) * 4096 * share) >> 16) as u32
        };
        *step = colour_of(part(16), part(8), part(0));
    }
    steps
}

/// What the dot plane and the dot fountain have in common in a preset.
struct Scene {
    turning: i32,
    colours: [u32; 64],
    tipped: i32,
    round: f32,
}

impl Scene {
    fn read(bytes: &mut Bytes<'_>) -> Self {
        let turning = bytes.int(16);
        let first = [0x1C_6B18, 0xFF_0A23, 0x2A_1D74, 0x90_36D9, 0x6B_88FF];
        let colours = colour_steps(first.map(|colour| bytes.colour(colour)));
        Self {
            turning,
            colours,
            tipped: bytes.int(-20),
            round: bytes.int(0) as f32 / 32.0,
        }
    }

    fn step(&mut self) {
        self.round = (self.round + self.turning as f32 / 5.0).rem_euclid(360.0);
    }
}

#[derive(Debug, Clone, Copy, Default)]
struct Bump {
    height: f32,
    speed: f32,
    colour: u32,
}

/// A plane of dots that the spectrum runs over.
pub(crate) struct DotPlane {
    scene: Scene,
    bumps: Vec<[Bump; ROW]>,
}

impl DotPlane {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        Self {
            scene: Scene::read(&mut bytes),
            bumps: vec![[Bump::default(); ROW]; ROW],
        }
    }

    fn step(&mut self, spectrum: &Channel) {
        let first = self.bumps[0];
        for row in (1..ROW).rev() {
            for at in 0..ROW {
                let from = self.bumps[row - 1][at];
                let height = (from.height + from.speed).max(0.0);
                self.bumps[row][at] = Bump {
                    height,
                    speed: from.speed - 0.15 * (height / 255.0),
                    colour: from.colour,
                };
            }
        }
        for (at, (bump, last)) in self.bumps[0].iter_mut().zip(first).enumerate() {
            let three = &spectrum[at * 3..at * 3 + 3];
            let value = three.iter().copied().max().unwrap_or(0);
            bump.height = f32::from(value);
            bump.speed = (bump.height - last.height) / 90.0;
            bump.colour = self.scene.colours[usize::from(value >> 2)];
        }
    }
}

impl Effect for DotPlane {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        self.step(&frame.heard.spectrum[0]);
        let round = self.scene.round;
        let turn = Turn::new(round, self.scene.tipped as f32, -20.0, 400.0);
        let scale = scene_scale(frame);
        let (width, height) = frame.sides();
        let far_first = !(90.0..=270.0).contains(&round);
        let step = 350.0 / ROW as f32;
        for row in 0..ROW {
            let row = if far_first { ROW - row - 1 } else { row };
            let z = (row as f32 - ROW as f32 / 2.0) * step;
            for at in 0..ROW {
                let at = if round < 180.0 { ROW - 1 - at } else { at };
                let bump = self.bumps[row][at];
                let x = (at as f32 - ROW as f32 / 2.0) * step;
                let [x, y, away] = turn.apply(x, 64.0 - bump.height, z);
                let near = scale / away;
                let x = place(f64::from(x * near)) + width / 2;
                let y = place(f64::from(y * near)) + height / 2;
                frame.dot(x, y, bump.colour);
            }
        }
        self.scene.step();
    }
}

const ROUND: usize = 30;
const HIGH: usize = 256;

#[derive(Debug, Clone, Copy, Default)]
struct Drop {
    radius: f32,
    speed: f32,
    height: f32,
    fall: f32,
    direction: (f32, f32),
    colour: u32,
}

/// Rings of dots that the spectrum throws up.
pub(crate) struct DotFountain {
    scene: Scene,
    drops: Vec<[Drop; ROUND]>,
}

impl DotFountain {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        Self {
            scene: Scene::read(&mut bytes),
            drops: vec![[Drop::default(); ROUND]; HIGH],
        }
    }

    fn step(&mut self, waveform: &Channel, is_beat: bool) {
        for row in (0..HIGH - 1).rev() {
            let faster = 1.3 / (row as f32 + 100.0);
            let (before, after) = self.drops.split_at_mut(row + 1);
            for (to, from) in after[0].iter_mut().zip(&before[row]) {
                *to = *from;
                to.radius += from.speed;
                to.fall += 0.05;
                to.speed += faster;
                to.height += to.fall;
            }
        }
        for (at, drop) in self.drops[0].iter_mut().enumerate() {
            let value = i32::from(waveform[at]) * 5 / 4 - 64;
            let value = if is_beat { value + 128 } else { value }.min(255);
            let angle = at as f32 * std::f32::consts::PI * 2.0 / ROUND as f32;
            let colour = (value / 4).clamp(0, 63) as usize;
            *drop = Drop {
                radius: 1.0,
                speed: 0.0,
                height: 250.0,
                fall: -((value as f32 / 200.0).abs() + 1.0) * 2.8,
                direction: angle.sin_cos(),
                colour: self.scene.colours[colour],
            };
        }
    }
}

impl Effect for DotFountain {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        self.step(&frame.heard.waveform[0], frame.is_beat);
        let turn = Turn::new(self.scene.round, self.scene.tipped as f32, -20.0, 400.0);
        let scale = scene_scale(frame);
        let (width, height) = frame.sides();
        for drop in self.drops.iter().flatten() {
            let (x, z) = drop.direction;
            let [x, y, away] = turn.apply(x * drop.radius, drop.height, z * drop.radius);
            let near = scale / away;
            if near > 0.000_000_1 {
                let x = place(f64::from(x * near)) + width / 2;
                let y = place(f64::from(y * near)) + height / 2;
                frame.dot(x, y, drop.colour);
            }
        }
        self.scene.step();
    }
}

/// Dots in rows, that move all at once.
pub(crate) struct DotGrid {
    colours: Colours,
    apart: i32,
    step: (i32, i32),
    mix: Option<Mix>,
    at: (i32, i32),
}

impl DotGrid {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        Self {
            colours: Colours::read(&mut bytes),
            apart: bytes.int(8).clamp(2, 1 << 16),
            step: (bytes.int(128), bytes.int(128)),
            mix: match bytes.int(3) {
                1 => Some(Mix::Add),
                2 => Some(Mix::Average),
                3 => None,
                _ => Some(Mix::Replace),
            },
            at: (0, 0),
        }
    }
}

impl Effect for DotGrid {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        let Some(colour) = self.colours.next() else {
            return;
        };
        let mix = self.mix.unwrap_or(frame.pen.mix);
        let first = |at: i32| (at >> 8) as usize;
        let apart = self.apart as usize;
        let rows = frame.image.chunks_exact_mut(frame.width);
        for row in rows.skip(first(self.at.1)).step_by(apart) {
            for pixel in row.iter_mut().skip(first(self.at.0)).step_by(apart) {
                *pixel = mix.one(*pixel, colour);
            }
        }
        let next = |at: i32, step: i32| at.wrapping_add(step).rem_euclid(self.apart * 256);
        self.at = (next(self.at.0, self.step.0), next(self.at.1, self.step.1));
    }
}

/// A ball on a spring.
pub(crate) struct Particle {
    bits: i32,
    colour: u32,
    far: i32,
    size: i32,
    beat_size: i32,
    mix: Option<Mix>,
    size_now: i32,
    drawn_to: (f64, f64),
    speed: (f64, f64),
    at: (f64, f64),
}

impl Particle {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let bits = bytes.int(1);
        let colour = bytes.colour(WHITE);
        let far = bytes.int(16);
        let size = bytes.int(8).clamp(0, 128);
        Self {
            bits,
            colour,
            far,
            size,
            beat_size: bytes.int(8).clamp(0, 128),
            mix: match bytes.int(1) {
                0 => Some(Mix::Replace),
                2 => Some(Mix::Average),
                3 => None,
                _ => Some(Mix::Add),
            },
            size_now: size,
            drawn_to: (0.0, 0.0),
            speed: (-0.01551, 0.0),
            at: (-0.6, 0.3),
        }
    }
}

impl Effect for Particle {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if self.bits & 1 == 0 {
            return;
        }
        if frame.is_beat {
            let mut near = || f64::from(frame.random.below(33) - 16) / 48.0;
            self.drawn_to = (near(), near());
            if self.bits & 2 != 0 {
                self.size_now = self.beat_size;
            }
        }
        self.speed.0 -= 0.004 * (self.at.0 - self.drawn_to.0);
        self.speed.1 -= 0.004 * (self.at.1 - self.drawn_to.1);
        self.at.0 += self.speed.0;
        self.at.1 += self.speed.1;
        self.speed.0 *= 0.991;
        self.speed.1 *= 0.991;

        let (width, height) = frame.sides();
        let far = f64::from((height / 2).min(width * 3 / 8)) * f64::from(self.far) / 32.0;
        let x = place(self.at.0 * far) + width / 2;
        let y = place(self.at.1 * far) + height / 2;
        let size = self.size_now;
        self.size_now = (self.size_now + self.size) / 2;
        let mix = self.mix.unwrap_or(frame.pen.mix);
        if size <= 1 {
            frame.mixed_dot(x, y, self.colour, mix);
            return;
        }
        let half = f64::from(size) * 0.5;
        for row in 0..size {
            let down = f64::from(row) - half;
            let wide = ((half * half - down * down).sqrt() + 0.99) as i32;
            let wide = wide.max(1);
            frame.row(y - size / 2 + row, x - wide, x + wide, self.colour, mix);
        }
    }
}

#[derive(Debug, Clone, Copy)]
struct Star {
    x: i32,
    y: i32,
    away: f32,
    speed: f32,
}

/// A flight through stars.
pub(crate) struct Starfield {
    is_on: bool,
    colour: u32,
    mix: Mix,
    speed: f32,
    count: i32,
    is_on_beats: bool,
    beat_speed: f32,
    frames: i32,
    speed_now: f32,
    slower: f32,
    frames_left: i32,
    stars: Vec<Star>,
    size: (i32, i32),
}

impl Starfield {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let is_on = bytes.is(true);
        let colour = bytes.colour(WHITE);
        let mix = Mix::of_switches(bytes.is(false), bytes.is(false));
        let speed = bytes.float(6.0);
        Self {
            is_on,
            colour,
            mix,
            speed,
            count: bytes.int(350).clamp(0, 4095),
            is_on_beats: bytes.is(false),
            beat_speed: bytes.float(4.0),
            frames: bytes.int(15).max(1),
            speed_now: speed,
            slower: 0.0,
            frames_left: 0,
            stars: Vec::new(),
            size: (0, 0),
        }
    }

    fn fit(&mut self, frame: &mut Frame<'_>) {
        self.size = frame.sides();
        let (width, height) = self.size;
        let count = i64::from(self.count) * i64::from(width) * i64::from(height) / (512 * 384);
        self.stars.clear();
        for _ in 0..count.min(4095) {
            self.stars.push(Star {
                x: frame.random.below(width) - width / 2,
                y: frame.random.below(height) - height / 2,
                away: frame.random.below(255) as f32,
                speed: (frame.random.below(9) + 1) as f32 / 10.0,
            });
        }
    }
}

/// So many of 16 of `b`, and the rest of `a`, with 16 steps for each part of the colours.
pub(crate) fn coarse(a: u32, b: u32, share: u32) -> u32 {
    ((a >> 4) & 0x000F_0F0F) * (16 - share) + ((b >> 4) & 0x000F_0F0F) * share
}

impl Effect for Starfield {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if !self.is_on {
            return;
        }
        if self.is_on_beats && frame.is_beat {
            self.speed_now = self.beat_speed;
            self.slower = (self.speed - self.speed_now) / self.frames as f32;
            self.frames_left = self.frames;
        }
        if self.size != frame.sides() {
            self.fit(frame);
        }
        let (width, height) = self.size;
        for star in &mut self.stars {
            let away = star.away as i32;
            let (x, y) = if away > 0 {
                (
                    star.x * 128 / away + width / 2,
                    star.y * 128 / away + height / 2,
                )
            } else {
                (0, 0)
            };
            if x > 0 && y > 0 && x < width && y < height {
                let light = (((255 - away) as f32 * star.speed) as u32).min(255);
                let grey = colour_of(light, light, light);
                let colour = if self.colour == WHITE {
                    grey
                } else {
                    coarse(grey, self.colour, light >> 4)
                };
                frame.mixed_dot(x, y, colour, self.mix);
                star.away -= star.speed * self.speed_now;
            } else {
                star.x = frame.random.below(width) - width / 2;
                star.y = frame.random.below(height) - height / 2;
                star.away = 255.0;
            }
        }
        if self.frames_left == 0 {
            self.speed_now = self.speed;
        } else {
            self.speed_now = (self.speed_now + self.slower).max(0.0);
            self.frames_left -= 1;
        }
    }
}
