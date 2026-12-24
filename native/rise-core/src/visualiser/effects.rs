//! The visualiser's own effects, after those of Windows Media Player 10.

use std::f64::consts::{PI, TAU};

use super::canvas::{Canvas, BLACK, H, HEIGHT, W, WIDTH};
use super::palette::from_hsv;
use super::random::Random;
use super::{Sound, BANDS};
use crate::colour::Colour;

const MIDDLE: (f64, f64) = (WIDTH as f64 / 2.0, HEIGHT as f64 / 2.0);
const MOST_SPARKS: usize = 220;

#[derive(Debug, Clone, Copy, Default)]
struct Spark {
    x: f32,
    y: f32,
    move_x: f32,
    move_y: f32,
    /// From 1 down to 0, when it is gone.
    life: f32,
    colour: u32,
}

/// What stays from frame to frame, besides the picture.
#[derive(Debug, Default)]
pub(super) struct Effects {
    sparks: Vec<Spark>,
    /// The spark the next one replaces, once there are too many.
    oldest: usize,
    random: Random,
}

/// The columns of a band, with a gap at each side.
fn columns(band: usize, gap: i32) -> std::ops::Range<i32> {
    let edge = |band: usize| (band * WIDTH / BANDS) as i32;
    edge(band) + gap..edge(band + 1) - gap
}

fn hue(degrees: f64, saturation: f64) -> u32 {
    let colour = from_hsv((degrees % 360.0 + 360.0) % 360.0, saturation, 1.0);
    BLACK | u32::from(Colour(colour))
}

/// One frame of an effect.
struct Frame<'a> {
    canvas: &'a mut Canvas,
    sound: &'a Sound<'a>,
    palette: &'a [Colour],
}

impl Effects {
    pub fn draw(
        &mut self,
        effect: &str,
        canvas: &mut Canvas,
        sound: &Sound<'_>,
        palette: &[Colour],
    ) {
        let bass = sound.bass;
        let mut frame = Frame {
            canvas,
            sound,
            palette,
        };
        match effect {
            "Alchemy" => {
                frame.canvas.zoom(1.030 + bass * 0.045, 0.88);
                frame.alchemy();
            }
            "Bars" => {
                frame.canvas.clear();
                frame.bars();
            }
            "Scope" => {
                frame.canvas.fade(0.68);
                frame.scope();
            }
            "OceanMist" => {
                frame.canvas.zoom(1.012, 0.80);
                frame.ocean_mist();
            }
            "FireStorm" => {
                frame.canvas.fade(0.76);
                self.fire_storm(&mut frame);
            }
            "Battery" => {
                frame.canvas.zoom(1.036 + bass * 0.05, 0.86);
                frame.battery();
            }
            "Ambience" => {
                frame.canvas.zoom(1.014 + bass * 0.02, 0.88);
                frame.ambience();
            }
            "Particle" => {
                frame.canvas.fade(0.84);
                self.fountain(&mut frame);
            }
            "Plenoptic" => {
                frame.canvas.zoom(1.028 + bass * 0.04, 0.86);
                frame.plenoptic();
            }
            _ => {}
        }
    }

    fn add(&mut self, spark: Spark) {
        if self.sparks.len() < MOST_SPARKS {
            self.sparks.push(spark);
        } else {
            self.sparks[self.oldest] = spark;
            self.oldest = (self.oldest + 1) % MOST_SPARKS;
        }
    }

    /// Flames of the frequencies, with embers.
    fn fire_storm(&mut self, frame: &mut Frame<'_>) {
        const BOTTOM: i32 = H - 10;
        const MOST: i32 = H - 40;
        for (band, level) in frame.sound.levels.now.into_iter().enumerate() {
            let height = (level * MOST as f32) as i32;
            for y in BOTTOM - height..BOTTOM {
                let ratio = (BOTTOM - y) as f32 / height.max(1) as f32;
                let colour = frame.colour(band, || match ratio {
                    r if r > 0.72 => 0xFFFF_3010,
                    r if r > 0.35 => 0xFFFF_8810,
                    _ => 0xFFFF_E840,
                });
                for x in columns(band, 2) {
                    frame.canvas.glow(x, y, colour, 0.72);
                }
            }
            if level > 0.45 {
                self.add(Spark {
                    x: middle(band),
                    y: (BOTTOM - height) as f32,
                    move_x: (self.random.unit() as f32 - 0.5) * 2.5,
                    move_y: -(2.0 + level * 5.0),
                    life: 1.0,
                    colour: frame.colour(band, || 0xFFFF_C030),
                });
            }
        }
        for spark in self.sparks.iter_mut().filter(|spark| spark.life > 0.0) {
            spark.x += spark.move_x;
            spark.y += spark.move_y;
            spark.life -= 0.035;
            if spark.life > 0.0 {
                let place = (f64::from(spark.x), f64::from(spark.y));
                frame
                    .canvas
                    .glow_circle(place, 2.0, spark.colour, spark.life);
            }
        }
    }

    /// Sparks that jump from the bands, and fall.
    fn fountain(&mut self, frame: &mut Frame<'_>) {
        let phase = frame.sound.phase;
        for (band, level) in frame.sound.levels.now.into_iter().enumerate() {
            if level > 0.30 && (self.random.unit() as f32) < level {
                self.add(Spark {
                    x: middle(band),
                    y: (H - 18) as f32,
                    move_x: (self.random.unit() as f32 - 0.5) * 3.5,
                    move_y: -(3.5 + level * 9.5 + frame.sound.bass * 2.0),
                    life: 1.0,
                    colour: frame.colour(band, || hue(band as f64 * 15.0 + phase * 40.0, 0.9)),
                });
            }
        }
        for spark in self.sparks.iter_mut().filter(|spark| spark.life > 0.0) {
            let from = (f64::from(spark.x), f64::from(spark.y));
            spark.x += spark.move_x;
            spark.y += spark.move_y;
            spark.move_y += 0.22;
            spark.life -= 0.022;
            if spark.life > 0.0 {
                let to = (f64::from(spark.x), f64::from(spark.y));
                frame.canvas.glow_line(from, to, spark.colour, spark.life);
                frame.canvas.glow_circle(to, 2.2, spark.colour, spark.life);
            }
        }
    }
}

fn middle(band: usize) -> f32 {
    (band as f32 + 0.5) * WIDTH as f32 / BANDS as f32
}

impl Frame<'_> {
    /// The palette's colour for a part of the picture, or else its own.
    fn colour(&self, part: usize, own: impl FnOnce() -> u32) -> u32 {
        match self.palette {
            [] => own(),
            palette => BLACK | u32::from(palette[part % palette.len()]),
        }
    }

    /// The level at a column.
    fn level_at(&self, x: i32) -> f32 {
        let levels = &self.sound.levels.now;
        let place = x as f32 * (BANDS - 1) as f32 / WIDTH as f32;
        let low = place as usize;
        let high = (low + 1).min(BANDS - 1);
        levels[low] + (levels[high] - levels[low]) * (place - low as f32)
    }

    /// Curling ribbons in six directions, with a light in the middle.
    fn alchemy(&mut self) {
        const FOLDS: usize = 6;
        let (cx, cy) = MIDDLE;
        let (bass, phase) = (self.sound.bass, self.sound.phase);
        for fold in 0..FOLDS {
            let base = fold as f64 * TAU / FOLDS as f64 + phase * 0.55;
            let mut last = MIDDLE;
            for step in 1..=26_usize {
                let t = step as f64 / 26.0;
                let level = self.sound.levels.now[(fold * 3 + step) % BANDS];
                let radius = t * f64::from(145.0 + level * 75.0 + bass * 35.0);
                let angle = base + (t * PI * 2.0 + phase * 2.1).sin() * 0.55;
                let at = |angle: f64| {
                    let y = cy + angle.sin() * radius * 0.80;
                    (cx + angle.cos() * radius, y)
                };
                let colour = self.colour(fold, || {
                    hue((fold * 55 + step * 9) as f64 + phase * 55.0, 0.92)
                });
                let next = at(angle);
                self.canvas.glow_line(last, next, colour, 0.85);
                let mirrored = at(base - (angle - base));
                self.canvas.glow_line(last, mirrored, colour, 0.40);
                last = next;
            }
        }
        let colour = self.colour(0, || hue(phase * 85.0, 0.85));
        let radius = f64::from(12.0 + bass * 32.0);
        self.canvas.glow_circle(MIDDLE, radius, colour, 0.78);
    }

    /// Bars of green, yellow and red lights, with white caps that fall slowly.
    fn bars(&mut self) {
        const BOTTOM: i32 = H - 16;
        const MOST: f32 = (H - 36) as f32;
        let fill = |canvas: &mut Canvas, y: i32, columns: std::ops::Range<i32>, colour| {
            let row = y as usize * WIDTH;
            canvas.pixels[row + columns.start as usize..row + columns.end as usize].fill(colour);
        };
        for band in 0..BANDS {
            let height = (self.sound.levels.now[band] * MOST) as i32;
            for up in (1..=height).filter(|up| up % 6 < 4) {
                let ratio = up as f32 / MOST;
                let colour = self.colour(band, || match ratio {
                    r if r > 0.75 => 0xFFFF_3020,
                    r if r > 0.45 => 0xFFFF_E020,
                    _ => 0xFF20_E840,
                });
                fill(self.canvas, BOTTOM - up, columns(band, 4), colour);
            }
            let peak = (self.sound.levels.peaks[band] * MOST) as i32;
            fill(self.canvas, BOTTOM - peak, columns(band, 4), 0xFFFF_FFFF);
        }
    }

    /// The green line of an oscilloscope.
    fn scope(&mut self) {
        let (bass, phase) = (self.sound.bass, self.sound.phase);
        let bright = self.colour(0, || 0xFF28_FF50);
        let dim = self.colour(0, || 0xFF10_9028);
        let mut last = None;
        for x in (0..W).step_by(3) {
            let level = self.level_at(x);
            let across = f64::from(x);
            let y = MIDDLE.1
                + (across * 0.032 + phase * 5.0).sin()
                    * f64::from(14.0 + level * 115.0 + bass * 28.0)
                + (across * 0.075 - phase * 3.4).cos() * f64::from(level * 35.0);
            if let Some((last_x, last_y)) = last {
                let (from, to) = ((last_x, last_y), (across, y));
                self.canvas.glow_line(from, to, bright, 0.95);
                let (from, to) = ((last_x, last_y + 1.0), (across, y + 1.0));
                self.canvas.glow_line(from, to, dim, 0.55);
            }
            last = Some((across, y));
        }
    }

    /// Misty blue bars, and a wave of water.
    fn ocean_mist(&mut self) {
        const BOTTOM: i32 = H - 24;
        const MOST: f32 = (H - 60) as f32;
        let (bass, phase) = (self.sound.bass, self.sound.phase);
        for band in 0..BANDS {
            let height = (self.sound.levels.now[band] * MOST) as i32;
            let colour = self.colour(band, || {
                hue(185.0 + band as f64 * 2.5 + phase.sin() * 12.0, 0.85)
            });
            for y in BOTTOM - height..BOTTOM {
                let alpha = 0.25 + 0.55 * ((BOTTOM - y) as f32 / height.max(1) as f32);
                for x in columns(band, 3) {
                    self.canvas.glow(x, y, colour, alpha);
                }
            }
        }
        let colour = self.colour(1, || 0xFF80_F0FF);
        let mut last = None;
        for x in (0..W).step_by(5).map(f64::from) {
            let height = f64::from(18.0 + bass * 65.0);
            let y = HEIGHT as f64 * 0.55 + (x * 0.018 + phase * 2.6).sin() * height;
            if let Some(last) = last {
                self.canvas.glow_line(last, (x, y), colour, 0.85);
            }
            last = Some((x, y));
        }
    }

    /// Neon rings and curved arms around a core.
    fn battery(&mut self) {
        const PARTS: i32 = 180;
        const ARMS: usize = 6;
        let (cx, cy) = MIDDLE;
        let (bass, phase) = (self.sound.bass, self.sound.phase);
        for ring in 0..4_usize {
            let grown = (phase * 48.0 + (ring * 45) as f64) % 180.0;
            let radius = grown + f64::from(bass * 24.0);
            let colour = self.colour(ring, || hue((195 + ring * 38) as f64 + phase * 35.0, 0.9));
            let alpha = (1.0 - radius / 200.0) as f32 * 0.75;
            let at = |part: i32| {
                let angle = f64::from(part) * TAU / f64::from(PARTS);
                (cx + angle.cos() * radius, cy + angle.sin() * radius * 0.78)
            };
            for part in (0..PARTS).step_by(2) {
                self.canvas.glow_line(at(part), at(part + 1), colour, alpha);
            }
        }
        for arm in 0..ARMS {
            let base = arm as f64 * TAU / ARMS as f64 + phase * 1.5;
            let mut last = MIDDLE;
            for step in 1..=24_usize {
                let t = step as f64 / 24.0;
                let level = self.sound.levels.now[(arm * 4 + step) % BANDS];
                let radius = t * f64::from(155.0 + level * 55.0 + bass * 25.0);
                let angle = base + t * 3.4;
                let next = (cx + angle.cos() * radius, cy + angle.sin() * radius * 0.78);
                let colour = self.colour(arm, || {
                    hue((arm * 60 + step * 8) as f64 + phase * 55.0, 0.92)
                });
                self.canvas.glow_line(last, next, colour, 0.88);
                last = next;
            }
        }
        let colour = self.colour(0, || hue(phase * 80.0, 0.8));
        let radius = f64::from(12.0 + bass * 24.0);
        self.canvas.glow_circle(MIDDLE, radius, colour, 0.78);
    }

    /// Soft waves that change colour.
    fn ambience(&mut self) {
        let (bass, phase) = (self.sound.bass, self.sound.phase);
        for layer in 0..5_usize {
            let colour = self.colour(layer, || {
                hue((140 + layer * 42) as f64 + phase * 18.0, 0.85)
            });
            let layer = layer as f64;
            let mut last = None;
            for x in (0..W).step_by(6) {
                let level = self.level_at(x);
                let across = f64::from(x);
                let turn = across * 0.011 + phase * (1.0 + layer * 0.25) + layer * 1.2;
                let height = f64::from(24.0 + level * 110.0 + bass * 22.0);
                let y = MIDDLE.1 + turn.sin() * height;
                if let Some(last) = last {
                    self.canvas.glow_line(last, (across, y), colour, 0.8);
                    for up in (4..32).step_by(4) {
                        let alpha = 0.14 * (1.0 - up as f32 / 32.0);
                        self.canvas.glow(x, y as i32 - up, colour, alpha);
                    }
                }
                last = Some((across, y));
            }
        }
    }

    /// Polygons that turn inside each other.
    fn plenoptic(&mut self) {
        let (cx, cy) = MIDDLE;
        let (bass, phase) = (self.sound.bass, self.sound.phase);
        for layer in 0..4_usize {
            let sides = 5 + layer;
            let level = self.sound.levels.now[layer * 5];
            let radius = f64::from((34 + layer * 34) as f32 + level * 45.0 + bass * 24.0);
            let speed = if layer % 2 == 0 { 1.1 } else { -0.9 };
            let turn = phase * speed + layer as f64 * 0.5;
            let colour = self.colour(layer, || hue((layer * 75) as f64 + phase * 45.0, 0.9));
            let corner = |side: usize| {
                let angle = side as f64 * TAU / sides as f64 + turn;
                (cx + angle.cos() * radius, cy + angle.sin() * radius * 0.85)
            };
            for side in 0..sides {
                self.canvas
                    .glow_line(corner(side), corner(side + 1), colour, 0.88);
            }
            // The corner where it began is as bright as the others.
            self.canvas
                .glow_line(corner(sides), corner(0), colour, 0.88);
        }
    }
}
