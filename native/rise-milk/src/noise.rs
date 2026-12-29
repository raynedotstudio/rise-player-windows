//! The random pictures that shaders can read: raw, or smoothed into spots of some pixels.

use crate::random::Random;

/// A picture, or a cube of them, of 8 bit colours.
#[derive(Debug)]
pub(crate) struct Noise {
    pub(crate) size: usize,
    /// 1 for a picture, [`Noise::size`] for a cube.
    pub(crate) depth: usize,
    pub(crate) pixels: Vec<u32>,
}

/// By what follows `sampler_`: the size, how large the spots are, and whether it is a cube.
const KINDS: [(&str, usize, usize, bool); 6] = [
    ("noise_lq", 256, 1, false),
    ("noise_lq_lite", 32, 1, false),
    ("noise_mq", 256, 4, false),
    ("noise_hq", 256, 8, false),
    ("noisevol_lq", 32, 1, true),
    ("noisevol_hq", 32, 4, true),
];

/// What is shown for a picture there is no file for.
const INSTEAD: &str = "noise_hq";
const INSTEAD_OF_CUBE: &str = "noisevol_hq";

fn kind(name: &str) -> &'static (&'static str, usize, usize, bool) {
    let kind = KINDS.iter().find(|kind| kind.0 == name);
    kind.unwrap_or(&KINDS[3])
}

/// The kind of noise that is shown for a picture with this name.
pub(crate) fn known(name: &str, is_cube: bool) -> &'static str {
    let kind = kind(name);
    match (kind.3 == is_cube, is_cube) {
        (true, _) => kind.0,
        (false, true) => INSTEAD_OF_CUBE,
        (false, false) => INSTEAD,
    }
}

/// The width and height of the noise for a picture with this name.
pub(crate) fn size(name: &str) -> usize {
    kind(name).1
}

pub(crate) fn make(name: &str, random: &mut Random) -> Noise {
    let &(_, size, spot, is_cube) = kind(name);
    let depth = if is_cube { size } else { 1 };
    // Colours are added with a carry and wrap around: smooth noise is never quite dark nor bright.
    let range = if spot > 1 { 216 } else { 256 };
    let mut part = || (random.next() >> 20) as u32 % range + range / 2;
    let mut pixels: Vec<u32> = (0..size * size * depth)
        .map(|_| part() << 24 | part() << 16 | part() << 8 | part())
        .collect();
    if spot > 1 {
        let steps = [1, size, size * size];
        smoothen(
            &mut pixels,
            size,
            spot,
            steps,
            [spot, if is_cube { spot } else { 1 }],
        );
        smoothen(
            &mut pixels,
            size,
            spot,
            [size, 1, size * size],
            [1, if is_cube { spot } else { 1 }],
        );
        if is_cube {
            smoothen(&mut pixels, size, spot, [size * size, 1, size], [1, 1]);
        }
    }
    Noise {
        size,
        depth,
        pixels,
    }
}

/// Fills in the pixels between every `spot`th one along the first of `steps`. Along the other two,
/// only every so many lines need it, as the rest is filled in later.
fn smoothen(pixels: &mut [u32], size: usize, spot: usize, steps: [usize; 3], every: [usize; 2]) {
    let [along, second, third] = steps;
    let layers = if pixels.len() == size * size {
        // A picture has no third direction, whichever that is.
        [size, 1]
    } else {
        [size, size]
    };
    for far in (0..layers[1]).step_by(every[1]) {
        for near in (0..layers[0]).step_by(every[0]) {
            let line = far * third + near * second;
            for at in (0..size).filter(|at| at % spot != 0) {
                let first = at / spot * spot + size;
                let near = [first - spot, first, first + spot, first + spot * 2];
                let near = near.map(|n| pixels[line + n % size * along]);
                let part = (at % spot) as f32 / spot as f32;
                pixels[line + at * along] = between(near, part);
            }
        }
    }
}

/// The colour `part` of the way from the second to the third, on a curve through all four.
fn between(colours: [u32; 4], part: f32) -> u32 {
    let mut mixed = 0;
    for shift in [0, 8, 16, 24] {
        let [a, b, c, d] = colours.map(|colour| (colour >> shift & 0xFF) as f32 / 255.0);
        let cubic = d - c - a + b;
        let square = a - b - cubic;
        let value = ((cubic * part + square) * part + c - a) * part + b;
        mixed |= ((value.clamp(0.0, 1.0) * 255.0) as u32) << shift;
    }
    mixed
}

/// A picture at half the size, for when it is seen from far away.
pub(crate) fn half(pixels: &[u32], size: usize) -> Vec<u32> {
    let mut halved = Vec::with_capacity(pixels.len() / 4);
    for row in (0..size).step_by(2) {
        for column in (0..size).step_by(2) {
            let at = row * size + column;
            let four = [at, at + 1, at + size, at + size + 1].map(|at| pixels[at]);
            let mut mean = 0;
            for shift in [0, 8, 16, 24] {
                let sum: u32 = four.iter().map(|pixel| pixel >> shift & 0xFF).sum();
                mean |= ((sum + 2) / 4) << shift;
            }
            halved.push(mean);
        }
    }
    halved
}

#[cfg(test)]
mod tests {
    use super::*;

    fn steepest(noise: &Noise, step: usize) -> u32 {
        let red = |at: usize| noise.pixels[at] & 0xFF;
        let edge = noise.pixels.len() - step;
        let steps = (0..edge).filter(|at| at / step % noise.size != noise.size - 1);
        steps
            .map(|at| red(at).abs_diff(red(at + step)))
            .max()
            .expect("a colour")
    }

    #[test]
    fn all_kinds_are_made() {
        let mut random = Random::new(1);
        for (name, size, _, is_cube) in KINDS {
            let noise = make(name, &mut random);
            assert_eq!(known(name, is_cube), name);
            assert_eq!(noise.size, size);
            assert_eq!(noise.depth, if is_cube { size } else { 1 });
            assert_eq!(noise.pixels.len(), size * size * noise.depth);
            assert!(noise.pixels.iter().any(|pixel| *pixel != noise.pixels[0]));
        }
        assert_eq!(known("clouds", false), INSTEAD);
        assert_eq!(known("clouds", true), INSTEAD_OF_CUBE);
    }

    #[test]
    fn smooth_noise_is_smooth_in_all_directions() {
        let mut random = Random::new(7);
        let raw = make("noise_lq", &mut random);
        assert!(steepest(&raw, 1) > 200);
        let smooth = make("noise_hq", &mut random);
        assert!(steepest(&smooth, 1) < 60 && steepest(&smooth, 256) < 60);
        let cube = make("noisevol_hq", &mut random);
        for step in [1, 32, 32 * 32] {
            assert!(steepest(&cube, step) < 110);
        }
    }

    #[test]
    fn halves_are_the_mean_of_four() {
        assert_eq!(half(&[0x0004, 0x0800, 0x0000, 0x0004], 2), [0x0202]);
    }
}
