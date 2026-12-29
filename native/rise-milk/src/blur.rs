//! The three blurred copies of the picture that shaders can read, each smaller than the one before.
//! A copy takes two passes, one across and one down.

use crate::preset::{Number, Numbers};

pub(crate) const LEVELS: usize = 3;

/// How bright and how dark each copy can get. What a copy leaves out makes the rest finer.
#[derive(Debug, Clone, Copy, PartialEq)]
pub(crate) struct Range {
    pub(crate) least: [f32; LEVELS],
    pub(crate) most: [f32; LEVELS],
}

impl Range {
    /// What the preset wants, but no copy goes beyond the one it is made from.
    pub(crate) fn of(values: &Numbers) -> Self {
        const NEAREST: f32 = 0.1;
        let least = [Number::Blur1Min, Number::Blur2Min, Number::Blur3Min];
        let most = [Number::Blur1Max, Number::Blur2Max, Number::Blur3Max];
        let mut range = Self {
            least: least.map(|number| values.get(number)),
            most: most.map(|number| values.get(number)),
        };
        for level in 0..LEVELS {
            if level > 0 {
                range.most[level] = range.most[level].min(range.most[level - 1]);
                range.least[level] = range.least[level].max(range.least[level - 1]);
            }
            if range.most[level] - range.least[level] < NEAREST {
                let middle = (range.most[level] + range.least[level]) / 2.0;
                range.least[level] = middle - NEAREST / 2.0;
                range.most[level] = middle + NEAREST / 2.0;
            }
        }
        range
    }

    /// What to multiply and to add to get from the last copy's range to that of `level`.
    fn step(&self, level: usize) -> (f32, f32) {
        let (from, span) = if level == 0 {
            (0.0, 1.0)
        } else {
            let from = self.least[level - 1];
            (from, self.most[level - 1] - from)
        };
        let least = (self.least[level] - from) / span;
        let most = (self.most[level] - from) / span;
        let scale = 1.0 / (most - least);
        (scale, -least * scale)
    }
}

/// How large the target of each pass is.
pub(crate) fn sizes(width: u32, height: u32) -> [[u32; 2]; LEVELS * 2] {
    let (mut width, mut height) = (width, height);
    std::array::from_fn(|pass| {
        if pass % 2 == 0 || pass < 2 {
            width = (width / 2).max(16);
            height = (height / 2).max(16);
        }
        [(width + 3) / 16 * 16, height.div_ceil(4) * 4]
    })
}

/// How much each pixel counts, going away from the middle.
const WEIGHTS: [f32; 8] = [4.0, 3.8, 3.5, 2.9, 1.9, 1.2, 0.7, 0.3];

/// The numbers for the shader of a pass, as `blur_across` and `blur_down` in `fixed.hlsl` have
/// them. `from` and `to` are the sizes of what is read and drawn.
pub(crate) fn constants(
    pass: usize,
    range: &Range,
    edge_darken: f32,
    from: [u32; 2],
    to: [u32; 2],
) -> [[f32; 4]; 4] {
    let w = WEIGHTS;
    let inverse = |size: [u32; 2]| [1.0 / size[0] as f32, 1.0 / size[1] as f32];
    let ([x, y], [to_x, to_y]) = (inverse(from), inverse(to));
    // Direct3D 9 had the middle of a pixel in its corner. `MilkDrop` lines the copies up for that.
    let half = [-0.5 * to_x, -0.5 * to_y];
    if pass % 2 == 0 {
        // Two pixels at a time, read from between them.
        let pairs = [0, 2, 4, 6].map(|n| w[n] + w[n + 1]);
        let places = [0, 1, 2, 3].map(|n| (n as f32 * 2.0 + 2.0 * w[n * 2 + 1] / pairs[n]) * x);
        let (scale, bias) = range.step(pass / 2);
        let divide = 0.5 / pairs.iter().sum::<f32>();
        return [
            [half[0] + x, half[1] + y, half[0], half[1]],
            pairs,
            places,
            [scale * divide, bias, 0.0, 0.0],
        ];
    }
    let near = w[0] + w[1] + w[2] + w[3];
    let far = w[4] + w[5] + w[6] + w[7];
    let places = [
        2.0 * (w[2] + w[3]) / near * y,
        (2.0 + 2.0 * (w[6] + w[7]) / far) * y,
    ];
    let divide = 1.0 / ((near + far) * 2.0);
    // Only once, or the largest blur would have black edges.
    let edge = if pass == 1 { edge_darken } else { 0.0 };
    [
        [half[0] + x, half[1], half[0], half[1]],
        [near * divide, far * divide, 0.0, 0.0],
        [places[0], places[1], 0.0, 0.0],
        [1.0 - edge, edge, 5.0, 0.0],
    ]
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::preset::Preset;

    fn range(text: &str) -> Range {
        Range::of(&Preset::read(text).numbers)
    }

    #[test]
    fn ranges_stay_inside_each_other() {
        let range = range("b1n=0.2\nb1x=0.8\nb2n=0\nb2x=1\nb3n=0.5\nb3x=0.5");
        assert_eq!(range.least[1], 0.2);
        assert_eq!(range.most[1], 0.8);
        assert!((range.most[2] - range.least[2] - 0.1).abs() < 1e-6);
    }

    #[test]
    fn steps_lead_from_range_to_range() {
        let range = range("b1n=0.2\nb1x=0.8\nb2n=0.3\nb2x=0.6");
        let mut colour = 0.45;
        for level in 0..LEVELS {
            let (scale, bias) = range.step(level);
            colour = colour * scale + bias;
            let span = range.most[level] - range.least[level];
            assert!((colour * span + range.least[level] - 0.45).abs() < 1e-6);
        }
    }

    #[test]
    fn copies_get_smaller() {
        let sizes = sizes(1024, 768);
        assert_eq!(sizes[0], [512, 384]);
        assert_eq!(sizes[1], [256, 192]);
        assert_eq!(sizes[2], [128, 96]);
        assert_eq!(sizes[3], [128, 96]);
        assert_eq!(sizes[5], [64, 48]);
        assert_eq!(super::sizes(1, 1)[5], [16, 16]);
    }

    #[test]
    fn a_pass_keeps_the_brightness() {
        let range = range("");
        let across = constants(0, &range, 0.25, [64, 64], [32, 32]);
        let sum: f32 = across[1].iter().sum();
        assert!((sum * 2.0 * across[3][0] - 1.0).abs() < 1e-6);
        let down = constants(3, &range, 0.25, [64, 64], [32, 32]);
        assert!(((down[1][0] + down[1][1]) * 2.0 - 1.0).abs() < 1e-6);
        assert_eq!(down[3][0], 1.0);
    }
}
