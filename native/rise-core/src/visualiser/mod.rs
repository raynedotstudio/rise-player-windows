//! The visualiser's own effects, drawn from how loud each part of the sound is. The answer is a
//! picture of [`WIDTH`] by [`HEIGHT`]. Imported presets are drawn by `rise-avs` and `rise-milk`.

mod canvas;
pub mod catalogue;
mod effects;
pub mod look;
pub mod palette;
pub mod presets;
mod random;
pub mod shelf;
pub mod tweaks;

pub use canvas::{HEIGHT, WIDTH};

use crate::colour::Colour;
use canvas::{Canvas, BLACK};
use effects::Effects;

/// How many parts the sound is given in, from the lowest notes to the highest.
pub const BANDS: usize = 24;
/// The effect that shows the cover, which the player does without the visualiser.
const ALBUM_ART: &str = "AlbumArt";
/// The effect that draws the preset the listener imported.
pub const CUSTOM: &str = "Custom";

/// Whether an effect is drawn here.
pub fn is_drawn(effect: &str) -> bool {
    !effect.is_empty() && effect != ALBUM_ART
}

/// How much of the way to a louder sound a level goes with each picture, so that it does not jump.
const RISES: f32 = 0.6;

/// How loud each band is, falling slowly after a sound ends.
#[derive(Debug, Clone, Default)]
struct Levels {
    now: [f32; BANDS],
    peaks: [f32; BANDS],
}

impl Levels {
    fn follow(&mut self, heard: &[f32; BANDS]) {
        for ((now, peak), heard) in self.now.iter_mut().zip(&mut self.peaks).zip(heard) {
            *now = if heard > now {
                *now + (heard - *now) * RISES
            } else {
                heard.max(*now - 0.042)
            };
            *peak = now.max(*peak - 0.011);
        }
    }

    fn mean(&self, bands: std::ops::Range<usize>) -> f32 {
        let count = bands.len() as f32;
        self.now[bands].iter().sum::<f32>() / count
    }
}

/// What a frame is drawn from.
struct Sound<'a> {
    levels: &'a Levels,
    /// Grows a little each frame.
    phase: f64,
    bass: f32,
}

#[derive(Debug)]
pub struct Visualiser {
    canvas: Canvas,
    levels: Levels,
    phase: f64,
    effect: String,
    effects: Effects,
    palette: Vec<Colour>,
    use_palette: bool,
    is_transparent: bool,
}

impl Default for Visualiser {
    fn default() -> Self {
        Self {
            canvas: Canvas::new(),
            levels: Levels::default(),
            phase: 0.0,
            effect: String::new(),
            effects: Effects::default(),
            palette: Vec::new(),
            use_palette: false,
            is_transparent: false,
        }
    }
}

impl Visualiser {
    /// Leaves the background clear, so that what is behind it shows.
    pub fn set_transparent(&mut self, is_transparent: bool) {
        self.is_transparent = is_transparent;
    }

    /// Draws in the palette rather than in the colours of the effect.
    pub fn use_palette(&mut self, use_palette: bool) {
        self.use_palette = use_palette;
    }

    /// The colours as `0xRRGGBB`.
    pub fn set_palette(&mut self, palette: Vec<u32>) {
        self.palette = palette.into_iter().map(Colour::from).collect();
    }

    /// Draws the next frame of an effect, of which there are to be some 30 a second, for sound whose `bands` go from 0 to 1. Pixels are
    /// `0xAARRGGBB`, with the colour already multiplied by how solid it is.
    pub fn draw(&mut self, effect: &str, bands: &[f32; BANDS], output: &mut [u32]) {
        self.canvas.prepare();
        if effect != self.effect {
            effect.clone_into(&mut self.effect);
            self.levels = Levels::default();
            self.effects = Effects::default();
            self.canvas.clear();
            self.phase = 0.0;
        }
        self.levels.follow(bands);
        let sound = Sound {
            levels: &self.levels,
            phase: self.phase,
            bass: self.levels.mean(0..4),
        };
        let palette = if self.use_palette {
            &self.palette[..]
        } else {
            &[]
        };
        self.effects.draw(effect, &mut self.canvas, &sound, palette);
        self.phase += 0.032;
        let background = if self.is_transparent {
            0
        } else {
            background(palette)
        };
        for (output, pixel) in output.iter_mut().zip(&self.canvas.pixels) {
            *output = if self.is_transparent {
                see_through(*pixel)
            } else {
                lighter(*pixel, background)
            };
        }
    }
}

/// What fades is lost in the background, rather than being darker than it.
fn lighter(pixel: u32, background: u32) -> u32 {
    if pixel == BLACK {
        return background;
    }
    let (pixel, background) = (pixel.to_le_bytes(), background.to_le_bytes());
    u32::from_le_bytes([0, 1, 2, 3].map(|c| pixel[c].max(background[c])))
}

/// The darker a pixel is, the more of what is behind it shows.
pub fn see_through(pixel: u32) -> u32 {
    let [blue, green, red, _] = pixel.to_le_bytes();
    let brightest = blue.max(green).max(red);
    if brightest <= 2 {
        0
    } else {
        u32::from(brightest.saturating_mul(2)) << 24 | pixel & 0xFF_FFFF
    }
}

/// The darkest colour of the palette, made a little lighter so that it can be told from black.
fn background(palette: &[Colour]) -> u32 {
    let brightness = |Colour(c): &&Colour| u32::from(c.r) + u32::from(c.g) + u32::from(c.b);
    palette
        .iter()
        .min_by_key(brightness)
        .map_or(BLACK, |Colour(c)| {
            let [r, g, b] = [c.r, c.g, c.b].map(|part| u32::from(part) / 3 + 12);
            BLACK | r << 16 | g << 8 | b
        })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn levels_rise_fast_and_fall_slowly() {
        let mut levels = Levels::default();
        levels.follow(&[0.5; BANDS]);
        assert!(levels.now.iter().all(|level| (level - 0.3).abs() < 1e-6));
        for _ in 0..30 {
            levels.follow(&[0.5; BANDS]);
        }
        assert!(levels.now.iter().all(|level| (level - 0.5).abs() < 1e-6));
        levels.follow(&[0.0; BANDS]);
        assert!((levels.now[3] - 0.458).abs() < 1e-6 && (levels.peaks[3] - 0.489).abs() < 1e-6);
    }

    #[test]
    fn every_effect_draws_something() {
        for effect in [
            "Alchemy",
            "Bars",
            "Scope",
            "OceanMist",
            "FireStorm",
            "Battery",
            "Ambience",
            "Particle",
            "Plenoptic",
        ] {
            let mut visualiser = Visualiser::default();
            let mut output = vec![0; WIDTH * HEIGHT];
            for _ in 0..5 {
                visualiser.draw(effect, &[0.8; BANDS], &mut output);
            }
            assert!(output.iter().all(|p| p >> 24 == 255), "{effect}");
            assert!(output.iter().any(|p| p & 0xFF_FFFF != 0), "{effect}");
        }
    }

    #[test]
    fn nothing_is_darker_than_the_background() {
        let mut visualiser = Visualiser::default();
        let mut output = vec![0; WIDTH * HEIGHT];
        visualiser.use_palette(true);
        visualiser.set_palette(vec![0xFF_FFFF, 0x30_0000]);
        for _ in 0..20 {
            visualiser.draw("Alchemy", &[0.8; BANDS], &mut output);
        }
        let is_dark = |pixel: &u32| pixel >> 16 & 0xFF < 0x1C || pixel & 0xFF < 0x0C;
        assert!(!output.iter().any(is_dark));
    }

    #[test]
    fn the_background_is_clear_or_from_the_palette() {
        let mut visualiser = Visualiser::default();
        let mut output = vec![9; WIDTH * HEIGHT];
        visualiser.use_palette(true);
        visualiser.set_palette(vec![0xFF_FFFF, 0x30_0000]);
        visualiser.draw("Bars", &[0.0; BANDS], &mut output);
        assert_eq!(output[0], 0xFF1C_0C0C);
        visualiser.set_transparent(true);
        visualiser.draw("Bars", &[0.0; BANDS], &mut output);
        assert_eq!(output[0], 0);
    }
}
