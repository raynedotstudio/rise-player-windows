//! What the visualiser draws on. Pixels are opaque `0xAARRGGBB`, and black is the background.

pub const WIDTH: usize = 640;
pub const HEIGHT: usize = 360;
pub(super) const W: i32 = WIDTH as i32;
pub(super) const H: i32 = HEIGHT as i32;

pub(super) const BLACK: u32 = 0xFF00_0000;
/// Far enough off screen not to change a visible line, near enough to step along one.
const FARTHEST: i32 = 16_000;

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
    /// Takes no memory until it is drawn on, as most presets have pictures of their own.
    pub fn new() -> Self {
        Self {
            pixels: Vec::new(),
            last: Vec::new(),
        }
    }

    /// To be called before anything is drawn.
    pub fn prepare(&mut self) {
        self.pixels.resize(WIDTH * HEIGHT, BLACK);
        self.last.resize(WIDTH * HEIGHT, BLACK);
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
}
