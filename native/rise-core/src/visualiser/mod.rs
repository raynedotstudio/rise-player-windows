//! The visualiser: draws what is playing, in one of its own effects or an imported preset.
//!
//! It is given the player's picture of the frequencies, and answers with a picture of
//! [`WIDTH`] by [`HEIGHT`] in BGRA.

mod avs;
mod canvas;
mod effects;
mod milk;
pub mod palette;
mod preset;
mod random;
mod script;

pub use canvas::{HEIGHT, WIDTH};

use serde::Deserialize;

use crate::colour::Colour;
use canvas::{Canvas, BLACK};
use effects::Effects;
use preset::Presets;

const BANDS: usize = 24;
/// The effect that shows the cover, which the player does without the visualiser.
const ALBUM_ART: &str = "AlbumArt";
const CUSTOM: &str = "Custom";

/// How many bytes a drawn picture has.
pub const FRAME_BYTES: usize = WIDTH * HEIGHT * 4;

/// Whether an effect is drawn here.
pub fn is_drawn(effect: &str) -> bool {
    !effect.is_empty() && effect != ALBUM_ART
}

/// The player's picture of the frequencies: a bar for each, growing from the bottom, in BGRA.
#[derive(Debug, Clone, Copy)]
pub struct Frequencies<'a> {
    pub pixels: &'a [u8],
    pub width: usize,
    pub height: usize,
    /// How many bytes each row takes.
    pub stride: usize,
}

impl Frequencies<'_> {
    /// How high the bars of a band reach, from 0 to 1.
    fn level(&self, band: usize) -> f32 {
        const LIT: u8 = 64;
        let start = band * self.width / BANDS;
        let end = ((band + 1) * self.width / BANDS).max(start + 1);
        let is_lit = |x: usize, y: usize| {
            let green = self.pixels.get(y * self.stride + x * 4 + 1);
            green.is_some_and(|green| *green >= LIT)
        };
        let top = (0..self.height).find(|y| (start..end).any(|x| is_lit(x, *y)));
        top.map_or(0.0, |y| (self.height - y) as f32 / self.height as f32)
    }
}

/// How loud each band is, falling slowly after a sound ends.
#[derive(Debug, Clone, Default)]
struct Levels {
    now: [f32; BANDS],
    peaks: [f32; BANDS],
}

impl Levels {
    fn follow(&mut self, frequencies: &Frequencies<'_>) {
        for (band, (now, peak)) in self.now.iter_mut().zip(&mut self.peaks).enumerate() {
            *now = frequencies.level(band).max(*now - 0.042);
            *peak = now.max(*peak - 0.011);
        }
    }

    fn mean(&self, bands: std::ops::Range<usize>) -> f32 {
        let count = bands.len() as f32;
        self.now[bands].iter().sum::<f32>() / count
    }

    /// The level between two bands. `t` goes from 0 to 1 over all of them.
    fn at(&self, t: f64) -> f32 {
        let place = t.clamp(0.0, 1.0) * (BANDS - 1) as f64;
        let low = place as usize;
        let high = (low + 1).min(BANDS - 1);
        self.now[low] + (self.now[high] - self.now[low]) * (place - low as f64) as f32
    }
}

/// What a frame is drawn from.
struct Sound<'a> {
    levels: &'a Levels,
    /// Grows a little each frame.
    phase: f64,
    bass: f32,
    mid: f32,
    treble: f32,
}

/// What to change. What is absent stays.
#[derive(Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Changes {
    /// Leaves the background clear, so that what is behind it shows.
    pub transparent_background: Option<bool>,
    /// Draws in the palette rather than in the colours of the effect.
    pub use_palette: Option<bool>,
    /// The colours as `0xRRGGBB`.
    pub palette: Option<Vec<u32>>,
    /// The file of the preset that the custom effect draws. None when empty.
    pub preset: Option<String>,
    /// Reads the preset again, for when its file has changed.
    pub reload: bool,
}

#[derive(Debug)]
pub struct Visualiser {
    canvas: Canvas,
    levels: Levels,
    phase: f64,
    effect: String,
    effects: Effects,
    presets: Presets,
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
            presets: Presets::default(),
            palette: Vec::new(),
            use_palette: false,
            is_transparent: false,
        }
    }
}

impl Visualiser {
    pub fn change(&mut self, changes: Changes) {
        if let Some(is_transparent) = changes.transparent_background {
            self.is_transparent = is_transparent;
        }
        if let Some(use_palette) = changes.use_palette {
            self.use_palette = use_palette;
        }
        if let Some(palette) = changes.palette {
            self.palette = palette.into_iter().map(Colour::from).collect();
        }
        if let Some(path) = changes.preset {
            self.presets.choose(&path);
        }
        if changes.reload {
            self.presets.reload();
        }
    }

    /// Draws the next frame into `output`. Returns whether there was one, and room for it.
    pub fn draw(&mut self, effect: &str, frequencies: &Frequencies<'_>, output: &mut [u8]) -> bool {
        let Some(output) = output.get_mut(..FRAME_BYTES) else {
            return false;
        };
        if !is_drawn(effect) {
            return false;
        }
        if effect != self.effect {
            effect.clone_into(&mut self.effect);
            self.levels = Levels::default();
            self.effects = Effects::default();
            self.canvas.clear();
            self.phase = 0.0;
        }
        self.levels.follow(frequencies);
        let sound = Sound {
            levels: &self.levels,
            phase: self.phase,
            bass: self.levels.mean(0..4),
            mid: self.levels.mean(6..12),
            treble: self.levels.mean(16..21),
        };
        let palette = if self.use_palette {
            &self.palette[..]
        } else {
            &[]
        };
        if effect == CUSTOM {
            self.presets.draw(&mut self.canvas, &sound);
        } else {
            self.effects.draw(effect, &mut self.canvas, &sound, palette);
        }
        self.phase += 0.032;
        let background = if self.is_transparent {
            0
        } else {
            background(palette)
        };
        self.show(background, output);
        true
    }

    fn show(&self, background: u32, output: &mut [u8]) {
        for (output, pixel) in output.chunks_exact_mut(4).zip(&self.canvas.pixels) {
            let shown = if self.is_transparent {
                let brightest = pixel.to_le_bytes()[..3].iter().copied().max().unwrap_or(0);
                if brightest <= 2 {
                    0
                } else {
                    u32::from(brightest.saturating_mul(2)) << 24 | pixel & 0xFF_FFFF
                }
            } else if *pixel == BLACK {
                background
            } else {
                *pixel
            };
            output.copy_from_slice(&shown.to_le_bytes());
        }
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

    /// A picture whose bars all reach `height` of 10.
    fn bars(height: usize) -> Vec<u8> {
        let row = |y: usize| [if y >= 10 - height { 255 } else { 0 }; 48 * 4];
        (0..10).flat_map(row).collect()
    }

    fn frequencies(pixels: &[u8]) -> Frequencies<'_> {
        Frequencies {
            pixels,
            width: 48,
            height: 10,
            stride: 48 * 4,
        }
    }

    #[test]
    fn levels_rise_at_once_and_fall_slowly() {
        let mut levels = Levels::default();
        levels.follow(&frequencies(&bars(5)));
        assert!(levels.now.iter().all(|level| (level - 0.5).abs() < 1e-6));
        levels.follow(&frequencies(&bars(0)));
        assert!((levels.now[3] - 0.458).abs() < 1e-6 && (levels.peaks[3] - 0.489).abs() < 1e-6);
    }

    #[test]
    fn every_effect_draws_something() {
        let sound = bars(8);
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
            CUSTOM,
        ] {
            let mut visualiser = Visualiser::default();
            let mut output = vec![0; FRAME_BYTES];
            for _ in 0..5 {
                assert!(visualiser.draw(effect, &frequencies(&sound), &mut output));
            }
            assert!(output.chunks_exact(4).all(|p| p[3] == 255), "{effect}");
            assert!(output.chunks_exact(4).any(|p| p[..3] != [0; 3]), "{effect}");
        }
    }

    #[test]
    fn the_background_is_clear_or_from_the_palette() {
        let sound = bars(0);
        let mut visualiser = Visualiser::default();
        let mut output = vec![9; FRAME_BYTES];
        visualiser.change(Changes {
            use_palette: Some(true),
            palette: Some(vec![0xFF_FFFF, 0x30_0000]),
            ..Changes::default()
        });
        assert!(visualiser.draw("Bars", &frequencies(&sound), &mut output));
        assert_eq!(output[..4], [12, 12, 28, 255]);
        visualiser.change(Changes {
            transparent_background: Some(true),
            ..Changes::default()
        });
        assert!(visualiser.draw("Bars", &frequencies(&sound), &mut output));
        assert_eq!(output[..4], [0; 4]);
    }

    #[test]
    fn what_cannot_be_drawn_is_refused() {
        let mut visualiser = Visualiser::default();
        let none = frequencies(&[]);
        assert!(!visualiser.draw("AlbumArt", &none, &mut vec![0; FRAME_BYTES]));
        assert!(!visualiser.draw("", &none, &mut vec![0; FRAME_BYTES]));
        assert!(!visualiser.draw("Bars", &none, &mut [0; 8]));
        assert!(visualiser.draw("Bars", &none, &mut vec![0; FRAME_BYTES]));
    }
}
