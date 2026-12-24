//! What the visualiser draws on. Pixels are opaque `0xAARRGGBB`, and black is the background.

use std::f64::consts::TAU;

pub const WIDTH: usize = 640;
pub const HEIGHT: usize = 360;
pub(super) const W: i32 = WIDTH as i32;
pub(super) const H: i32 = HEIGHT as i32;

pub(super) const BLACK: u32 = 0xFF00_0000;
/// Far enough off screen not to change a visible line, near enough to step along one.
const FARTHEST: i32 = 16_000;

/// How the last frame is moved before the next is drawn over it.
#[derive(Debug, Clone, Copy)]
pub(super) struct Warp {
    pub zoom: f32,
    pub turn: f32,
    pub dx: f32,
    pub dy: f32,
    pub sx: f32,
    pub sy: f32,
    pub cx: f32,
    pub cy: f32,
    pub fade: f32,
}

impl Default for Warp {
    fn default() -> Self {
        Self {
            zoom: 1.0,
            turn: 0.0,
            dx: 0.0,
            dy: 0.0,
            sx: 1.0,
            sy: 1.0,
            cx: 0.5,
            cy: 0.5,
            fade: 1.0,
        }
    }
}

/// How a line of a preset is drawn.
#[derive(Debug, Clone, Copy, Default)]
pub(super) struct Pen {
    pub colour: u32,
    /// Adds to what is there, rather than covering it.
    pub additive: bool,
    pub thick: bool,
}

#[derive(Debug)]
pub(super) struct Canvas {
    pub pixels: Vec<u32>,
    last: Vec<u32>,
}

fn channels(colour: u32) -> [u32; 3] {
    [colour >> 16 & 0xFF, colour >> 8 & 0xFF, colour & 0xFF]
}

fn opaque([r, g, b]: [u32; 3]) -> u32 {
    BLACK | r << 16 | g << 8 | b
}

/// `factor` is in 256ths.
fn dimmed(colour: u32, factor: u32) -> u32 {
    if colour == BLACK {
        return BLACK;
    }
    opaque(channels(colour).map(|c| (c * factor) >> 8))
}

fn factor(fade: f32) -> u32 {
    (fade * 256.0) as u32
}

/// The place in the picture, when it is in it.
fn place(x: i32, y: i32) -> Option<usize> {
    let (x, y) = (usize::try_from(x).ok()?, usize::try_from(y).ok()?);
    (x < WIDTH && y < HEIGHT).then_some(y * WIDTH + x)
}

impl Canvas {
    pub fn new() -> Self {
        Self {
            pixels: vec![BLACK; WIDTH * HEIGHT],
            last: vec![BLACK; WIDTH * HEIGHT],
        }
    }

    pub fn clear(&mut self) {
        self.pixels.fill(BLACK);
    }

    pub fn fade(&mut self, fade: f32) {
        let factor = factor(fade);
        for pixel in &mut self.pixels {
            *pixel = dimmed(*pixel, factor);
        }
    }

    /// Moves the picture away from its middle.
    pub fn zoom(&mut self, zoom: f32, fade: f32) {
        self.last.copy_from_slice(&self.pixels);
        let (scale, factor) = (1.0 / zoom, factor(fade));
        let (cx, cy) = (WIDTH as f32 * 0.5, HEIGHT as f32 * 0.5);
        let columns: Vec<_> = (0..WIDTH)
            .map(|x| ((x as f32 - cx) * scale + cx) as i32)
            .map(|x| usize::try_from(x).ok().filter(|x| *x < WIDTH))
            .collect();
        for (y, row) in self.pixels.chunks_exact_mut(WIDTH).enumerate() {
            let from = ((y as f32 - cy) * scale + cy) as i32;
            let Some(from) = place(0, from) else {
                row.fill(BLACK);
                continue;
            };
            let from = &self.last[from..from + WIDTH];
            for (pixel, column) in row.iter_mut().zip(&columns) {
                *pixel = column.map_or(BLACK, |x| dimmed(from[x], factor));
            }
        }
    }

    pub fn warp(&mut self, warp: &Warp) {
        self.last.copy_from_slice(&self.pixels);
        let (cx, cy) = (warp.cx * WIDTH as f32, warp.cy * HEIGHT as f32);
        let scale_x = 1.0 / (warp.zoom * warp.sx);
        let scale_y = 1.0 / (warp.zoom * warp.sy);
        let (sin, cos) = (warp.turn.sin(), warp.turn.cos());
        let (move_x, move_y) = (warp.dx * WIDTH as f32, warp.dy * HEIGHT as f32);
        let factor = factor(warp.fade);
        for (y, row) in self.pixels.chunks_exact_mut(WIDTH).enumerate() {
            let py = (y as f32 - cy - move_y) * scale_y;
            for (x, pixel) in row.iter_mut().enumerate() {
                let px = (x as f32 - cx - move_x) * scale_x;
                let from_x = (px * cos - py * sin + cx) as i32;
                let from_y = (px * sin + py * cos + cy) as i32;
                *pixel =
                    place(from_x, from_y).map_or(BLACK, |from| dimmed(self.last[from], factor));
            }
        }
    }

    pub fn blur(&mut self) {
        self.last.copy_from_slice(&self.pixels);
        for y in 1..HEIGHT - 1 {
            for x in 1..WIDTH - 1 {
                let at = y * WIDTH + x;
                let own = channels(self.last[at]);
                let around =
                    [at - 1, at + 1, at - WIDTH, at + WIDTH].map(|at| channels(self.last[at]));
                let mixed = [0, 1, 2].map(|c| {
                    let sum: u32 = around.iter().map(|near| near[c]).sum();
                    (own[c] * 2 + sum) / 6
                });
                self.pixels[at] = opaque(mixed);
            }
        }
    }

    /// Adds light to a pixel.
    pub fn glow(&mut self, x: i32, y: i32, colour: u32, alpha: f32) {
        let Some(at) = place(x, y) else { return };
        let alpha = alpha.clamp(0.0, 1.0);
        let (light, under) = (channels(colour), channels(self.pixels[at]));
        self.pixels[at] =
            opaque([0, 1, 2].map(|c| (under[c] + (light[c] as f32 * alpha) as u32).min(0xFF)));
    }

    pub fn glow_line(&mut self, from: (f64, f64), to: (f64, f64), colour: u32, alpha: f32) {
        let end = |v: f64| (v as i32).clamp(-FARTHEST, FARTHEST);
        let (mut x, mut y) = (end(from.0), end(from.1));
        let (end_x, end_y) = (end(to.0), end(to.1));
        let (dx, dy) = ((end_x - x).abs(), -(end_y - y).abs());
        let step_x = if x < end_x { 1 } else { -1 };
        let step_y = if y < end_y { 1 } else { -1 };
        let mut error = dx + dy;
        loop {
            self.glow(x, y, colour, alpha);
            if x == end_x && y == end_y {
                return;
            }
            let twice = error * 2;
            if twice >= dy {
                error += dy;
                x += step_x;
            }
            if twice <= dx {
                error += dx;
                y += step_y;
            }
        }
    }

    /// A round light, brightest in its middle.
    pub fn glow_circle(&mut self, (cx, cy): (f64, f64), radius: f64, colour: u32, alpha: f32) {
        let reach = radius.ceil() as i32;
        let most = radius * radius;
        for dy in -reach..=reach {
            for dx in -reach..=reach {
                let distance = f64::from(dx * dx + dy * dy);
                if distance <= most {
                    let alpha = alpha * (1.0 - distance / most) as f32;
                    self.glow(cx as i32 + dx, cy as i32 + dy, colour, alpha);
                }
            }
        }
    }

    pub fn plot(&mut self, x: i32, y: i32, pen: Pen) {
        let Some(at) = place(x, y) else { return };
        let alpha = (pen.colour >> 24) as f32 / 255.0;
        let left = if pen.additive { 1.0 } else { 1.0 - alpha };
        let (over, under) = (channels(pen.colour), channels(self.pixels[at]));
        self.pixels[at] = opaque([0, 1, 2].map(|c| {
            let sum = (under[c] as f32 * left) as u32 + (over[c] as f32 * alpha) as u32;
            sum.min(0xFF)
        }));
    }

    pub fn line(&mut self, from: (i32, i32), to: (i32, i32), pen: Pen) {
        let near = |v: i32| v.clamp(-FARTHEST, FARTHEST);
        let (x0, y0, x1, y1) = (near(from.0), near(from.1), near(to.0), near(to.1));
        let steps = (x1 - x0).abs().max((y1 - y0).abs());
        if steps == 0 {
            self.plot(x0, y0, pen);
            return;
        }
        for i in 0..=steps {
            let x = x0 + (x1 - x0) * i / steps;
            let y = y0 + (y1 - y0) * i / steps;
            self.plot(x, y, pen);
            if pen.thick {
                self.plot(x + 1, y, pen);
                self.plot(x, y + 1, pen);
            }
        }
    }

    pub fn polygon(&mut self, centre: (f64, f64), radius: f64, sides: i32, turn: f64, pen: Pen) {
        let corner = |i: i32| {
            let angle = turn + f64::from(i) * TAU / f64::from(sides);
            let x = centre.0 + angle.cos() * radius;
            let y = centre.1 + angle.sin() * radius;
            (x as i32, y as i32)
        };
        let mut last = corner(0);
        for i in 1..=sides {
            let next = corner(i);
            self.line(last, next, pen);
            last = next;
        }
    }

    /// A frame around the picture. `size` is a part of it, not pixels.
    pub fn border(&mut self, size: f64, colour: u32) {
        let pen = Pen {
            colour,
            ..Pen::default()
        };
        for inset in 0..((size * 40.0) as i32).clamp(1, 16) {
            let (right, bottom) = (W - 1 - inset, H - 1 - inset);
            self.line((inset, inset), (right, inset), pen);
            self.line((inset, bottom), (right, bottom), pen);
            self.line((inset, inset), (inset, bottom), pen);
            self.line((right, inset), (right, bottom), pen);
        }
    }
}

/// A colour of parts from 0 to 1.
pub(super) fn colour_of(r: f64, g: f64, b: f64, a: f64) -> u32 {
    let [a, r, g, b] = [a, r, g, b].map(|part| (part * 255.0).clamp(0.0, 255.0) as u32);
    a << 24 | r << 16 | g << 8 | b
}
