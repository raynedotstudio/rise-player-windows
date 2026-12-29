//! Each pixel becomes a weighted sum of the 49 around it.

use crate::bytes::Bytes;
use crate::effects::Effect;
use crate::frame::Frame;

const SIDE: usize = 7;

struct Weight {
    across: isize,
    down: isize,
    weight: i32,
}

pub(crate) struct Convolution {
    is_on: bool,
    wraps: bool,
    is_absolute: bool,
    /// One or two sets of weights. The second is the first one turned.
    passes: Vec<Vec<Weight>>,
    /// Whether any weight is taken away, which is when the settings above count.
    has_less: bool,
    bias: i32,
    scale: i32,
    sums: Vec<[i32; 3]>,
    others: Vec<[i32; 3]>,
}

impl Convolution {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let [is_on, wraps, is_absolute, is_twice] = [(); 4].map(|()| bytes.int(0) == 1);
        let mut weights = [0; SIDE * SIDE];
        for weight in &mut weights {
            *weight = bytes.int(0).clamp(-32_768, 32_767);
        }
        let mut bias = bytes.int(0).clamp(-127, 127) * 256;
        let mut scale = match bytes.int(1).clamp(-65_535, 65_535) {
            0 => 1,
            scale => scale,
        };
        if scale < 0 {
            scale = -scale;
            bias = -bias;
            weights = weights.map(|weight| -weight);
        }
        let pass = |place: fn(usize) -> (usize, usize)| {
            let all = weights.iter().enumerate();
            let all = all.filter(|(_, weight)| **weight != 0);
            all.map(|(at, weight)| {
                let (x, y) = place(at);
                Weight {
                    across: x as isize - 3,
                    down: y as isize - 3,
                    weight: *weight,
                }
            })
            .collect()
        };
        let mut passes: Vec<Vec<Weight>> = vec![pass(|at| (at % SIDE, at / SIDE))];
        if is_twice {
            passes.push(pass(|at| (SIDE - 1 - at / SIDE, at % SIDE)));
        }
        Self {
            is_on,
            wraps,
            is_absolute,
            passes,
            has_less: bias < 0 || weights.iter().any(|weight| *weight < 0),
            bias,
            scale,
            sums: Vec::new(),
            others: Vec::new(),
        }
    }

    /// Adds up one row for one pass, as far as it does not need numbers above 65535.
    fn sum(&mut self, frame: &Frame<'_>, y: usize, pass: usize) {
        let (width, height) = frame.size();
        self.sums.fill([self.bias; 3]);
        for Weight {
            across,
            down,
            weight,
        } in &self.passes[pass]
        {
            let row = (y as isize + down).clamp(0, height as isize - 1) as usize;
            let row = &frame.image[row * width..(row + 1) * width];
            let left = (-across).max(0) as usize;
            let right = across.max(&0).unsigned_abs();
            let add = |sums: &mut [[i32; 3]], pixels: &[u32]| {
                for (sum, pixel) in sums.iter_mut().zip(pixels) {
                    for (sum, shift) in sum.iter_mut().zip([0, 8, 16]) {
                        *sum = sum.wrapping_add((pixel >> shift & 0xFF) as i32 * weight);
                    }
                }
            };
            add(&mut self.sums[left..width - right], &row[right..]);
            // Past an end its last pixel is there again.
            for sum in &mut self.sums[..left] {
                add(std::slice::from_mut(sum), &row[..1]);
            }
            for sum in &mut self.sums[width - right..] {
                add(std::slice::from_mut(sum), &row[width - 1..]);
            }
        }
    }

    /// What is in a word of 16 bits after the sum, by the settings.
    fn word(&self, sum: i32) -> i32 {
        if !self.has_less {
            sum.min(0xFFFF)
        } else if self.is_absolute {
            // This only drops the sign, so that a little less than nothing is a lot. AVS did so.
            sum.clamp(-32_768, 32_767) & 0x7FFF
        } else if self.wraps {
            sum & 0xFFFF
        } else {
            sum.clamp(0, 0xFFFF)
        }
    }

    fn part(&self, word: i32) -> u32 {
        let value = if self.scale == 1 {
            // Above the half of the numbers it was taken for less than nothing.
            i32::from(word as i16)
        } else {
            i32::from((word / self.scale) as i16)
        };
        value.clamp(0, 255) as u32
    }
}

impl Effect for Convolution {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if !self.is_on {
            return;
        }
        let width = frame.width;
        self.sums.resize(width, [0; 3]);
        self.others.resize(width, [0; 3]);
        for y in 0..frame.height {
            self.sum(frame, y, 0);
            let is_twice = self.passes.len() > 1;
            if is_twice {
                std::mem::swap(&mut self.sums, &mut self.others);
                self.sum(frame, y, 1);
            }
            for x in 0..width {
                let mut words = self.sums[x].map(|sum| self.word(sum));
                if is_twice {
                    for (word, other) in words.iter_mut().zip(self.others[x]) {
                        *word = (*word + self.word(other)).min(0xFFFF);
                    }
                }
                let [blue, green, red] = words.map(|word| self.part(word));
                frame.spare[y * width + x] = red << 16 | green << 8 | blue;
            }
        }
        frame.turn();
    }
}
