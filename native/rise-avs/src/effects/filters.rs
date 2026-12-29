//! Effects that look at the pixels around each pixel.

use crate::blend::{self, depth, Mix, WHITE};
use crate::bytes::Bytes;
use crate::code::{Code, Texts};
use crate::effects::Effect;
use crate::frame::{place, Frame, Kept};
use rise_eel::Name;

/// A half, a quarter and so on of each part of a colour: `shift` times halved.
#[inline(always)]
fn halved<const SHIFT: u32>(colour: u32) -> u32 {
    (colour >> SHIFT) & (0x0101_0101 * (0xFF >> SHIFT))
}

/// A pixel and those left, right, above and below it. At an edge the one that is missing is None.
struct Around {
    pixel: u32,
    beside: [Option<u32>; 2],
    over: [Option<u32>; 2],
}

/// Calls `middle` for each pixel that has all four around it, and `edge` for the others.
fn each_around(
    image: &[u32],
    to: &mut [u32],
    width: usize,
    middle: impl Fn(u32, u32, u32, u32, u32) -> u32,
    edge: impl Fn(&Around) -> u32,
) {
    let height = image.len() / width;
    let around = |x: usize, y: usize| {
        let at = y * width + x;
        edge(&Around {
            pixel: image[at],
            beside: [
                (x > 0).then(|| image[at - 1]),
                (x + 1 < width).then(|| image[at + 1]),
            ],
            over: [
                (y > 0).then(|| image[at - width]),
                (y + 1 < height).then(|| image[at + width]),
            ],
        })
    };
    for (y, to) in to.chunks_exact_mut(width).enumerate() {
        if y == 0 || y + 1 == height {
            for (x, to) in to.iter_mut().enumerate() {
                *to = around(x, y);
            }
            continue;
        }
        let start = y * width;
        let row = &image[start..start + width];
        let above = &image[start - width + 1..start - 1];
        let below = &image[start + width + 1..start + 2 * width - 1];
        let sides = row[..width - 2].iter().zip(&row[2..]);
        let pixels = row[1..width - 1].iter().zip(sides);
        let pixels = pixels.zip(above.iter().zip(below));
        for (to, ((pixel, (left, right)), (above, below))) in
            to[1..width - 1].iter_mut().zip(pixels)
        {
            *to = middle(*pixel, *left, *right, *above, *below);
        }
        to[0] = around(0, y);
        to[width - 1] = around(width - 1, y);
    }
}

/// Smears each pixel into those around it.
pub(crate) struct Blur {
    strength: i32,
    /// Adds what is lost in the sums, so that the image stays as light.
    round: u32,
}

impl Blur {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        Self {
            strength: bytes.int(1),
            round: u32::from(bytes.is(false)) * 0x0001_0101,
        }
    }
}

/// The sum of the pixels that are there, each halved `shift` times. A side that has no other gets
/// twice as much.
fn sum<const ONE: u32, const TWO: u32>(sides: [Option<u32>; 2]) -> u32 {
    match sides {
        [Some(one), Some(other)] => halved::<TWO>(one) + halved::<TWO>(other),
        [Some(one), None] | [None, Some(one)] => halved::<ONE>(one),
        [None, None] => 0,
    }
}

impl Effect for Blur {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        let (image, to, width) = (&frame.image[..], &mut frame.spare[..], frame.width);
        let round = self.round;
        let is_corner =
            |around: &Around| around.beside.contains(&None) && around.over.contains(&None);
        match self.strength {
            0 => return,
            2 => each_around(
                image,
                to,
                width,
                |pixel, left, right, above, below| {
                    let sides = halved::<4>(left) + halved::<4>(right);
                    let others = halved::<4>(above) + halved::<4>(below);
                    halved::<1>(pixel) + halved::<2>(pixel) + sides + others + round * 5
                },
                |around| {
                    let sides = sum::<3, 3>(around.beside) + sum::<3, 3>(around.over);
                    if is_corner(around) {
                        halved::<1>(around.pixel) + halved::<2>(around.pixel) + sides + round * 3
                    } else {
                        halved::<1>(around.pixel) + halved::<3>(around.pixel) + sides + round * 4
                    }
                },
            ),
            3 => each_around(
                image,
                to,
                width,
                |_, left, right, above, below| {
                    let sides = halved::<2>(left) + halved::<2>(right);
                    sides + halved::<2>(above) + halved::<2>(below) + round * 3
                },
                |around| {
                    let sides = sum::<1, 2>(around.beside) + sum::<1, 2>(around.over);
                    sides + round * if is_corner(around) { 1 } else { 2 }
                },
            ),
            _ => each_around(
                image,
                to,
                width,
                |pixel, left, right, above, below| {
                    let sides = halved::<3>(left) + halved::<3>(right);
                    let others = halved::<3>(above) + halved::<3>(below);
                    halved::<1>(pixel) + sides + others + round * 4
                },
                |around| {
                    let sides = sum::<2, 2>(around.beside) + sum::<2, 2>(around.over);
                    if is_corner(around) {
                        halved::<1>(around.pixel) + sides + round * 2
                    } else {
                        halved::<2>(around.pixel) + sides + round * 3
                    }
                },
            ),
        }
        frame.turn();
    }
}

/// Ripples: half of the four pixels around, less what was there a frame ago.
pub(crate) struct Water {
    is_on: bool,
    last: Kept,
}

impl Water {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        Self {
            is_on: bytes.is(true),
            last: Kept::default(),
        }
    }
}

/// Two parts of a colour, with room for sums.
#[inline(always)]
fn lanes(colour: u32) -> [u32; 2] {
    [colour & 0x00FF_00FF, (colour >> 8) & 0x00FF_00FF]
}

/// `sum - last` for two parts, kept in 0 to 255. A sum can be 510 at most.
#[inline(always)]
fn less(sum: u32, last: u32) -> u32 {
    let value = (sum | 0x0200_0200) - last;
    let is_positive = (value >> 9) & 0x0001_0001;
    let is_over = (value >> 8) & 0x0001_0001;
    (value | ((is_over << 8) - is_over)) & ((is_positive << 8) - is_positive)
}

impl Effect for Water {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if !self.is_on {
            return;
        }
        let size = frame.size();
        let last = self.last.fit(size);
        water(frame.image, frame.spare, last, size.0);
        last.copy_from_slice(frame.image);
        frame.turn();
    }
}

fn water(image: &[u32], to: &mut [u32], last: &[u32], width: usize) {
    let height = image.len() / width;
    for y in 0..height {
        let start = y * width;
        let row = &image[start..start + width];
        let above = (y > 0).then(|| &image[start - width..start]);
        let below = (y + 1 < height).then(|| &image[start + width..start + 2 * width]);
        let (to, last) = (&mut to[start..start + width], &last[start..start + width]);
        if let (Some(above), Some(below)) = (above, below) {
            let sides = row[..width - 2].iter().zip(&row[2..]);
            let others = above[1..width - 1].iter().zip(&below[1..width - 1]);
            let pixels = to[1..width - 1].iter_mut().zip(&last[1..width - 1]);
            for ((to, last), ((a, b), (c, d))) in pixels.zip(sides.zip(others)) {
                let [a, b, c, d] = [lanes(*a), lanes(*b), lanes(*c), lanes(*d)];
                let last = lanes(*last);
                let one = ((a[0] + b[0] + c[0] + d[0]) >> 1) & 0x01FF_01FF;
                let other = ((a[1] + b[1] + c[1] + d[1]) >> 1) & 0x01FF_01FF;
                *to = less(one, last[0]) | less(other, last[1]) << 8;
            }
        }
        let is_edge = above.is_none() || below.is_none();
        let mut edge = |x: usize| {
            let neighbours = [
                (x > 0).then(|| row[x - 1]),
                (x + 1 < width).then(|| row[x + 1]),
                above.map(|above| above[x]),
                below.map(|below| below[x]),
            ];
            let mut sums = [0; 2];
            for neighbour in neighbours.into_iter().flatten().map(lanes) {
                sums[0] += neighbour[0];
                sums[1] += neighbour[1];
            }
            // A corner has two, and gets all of both.
            if neighbours.iter().flatten().count() > 2 {
                sums = sums.map(|sum| (sum >> 1) & 0x01FF_01FF);
            }
            let last = lanes(last[x]);
            to[x] = less(sums[0], last[0]) | less(sums[1], last[1]) << 8;
        };
        if is_edge {
            (0..width).for_each(edge);
        } else {
            edge(0);
            edge(width - 1);
        }
    }
}

/// Lights the image from a place that a script moves, as if light pixels were higher.
pub(crate) struct Bump {
    is_on: bool,
    is_on_beats: bool,
    frames: i32,
    depth: i32,
    beat_depth: i32,
    mix: Mix,
    code: Code,
    names: [Name; 5],
    shows_light: bool,
    is_inverted: bool,
    is_old: bool,
    /// Which of the shared images has the heights, or 0 for the image itself.
    buffer: usize,
    depth_now: i32,
    frames_left: i32,
    heights: Vec<u8>,
}

impl Bump {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let is_on = bytes.is(true);
        let is_on_beats = bytes.is(false);
        let frames = bytes.int(15).max(1);
        let depth = bytes.int(30).clamp(0, 1000);
        let beat_depth = bytes.int(100).clamp(0, 1000);
        let mix = Mix::of_switches(bytes.is(false), bytes.is(false));
        let [frame, beat, init] = [bytes.text(), bytes.text(), bytes.text()];
        let mut code = Code::new(Texts {
            init: &init,
            frame: &frame,
            beat: &beat,
            point: "",
        });
        let names = code.names(["x", "y", "isbeat", "islbeat", "bi"]);
        code.set(names[4], 1.0);
        Self {
            is_on,
            is_on_beats,
            frames,
            depth,
            beat_depth,
            mix,
            code,
            names,
            shows_light: bytes.is(false),
            is_inverted: bytes.is(false),
            is_old: bytes.is(true),
            buffer: usize::try_from(bytes.int(0)).unwrap_or(0),
            depth_now: depth,
            frames_left: 0,
            heights: Vec::new(),
        }
    }
}

impl Effect for Bump {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if !self.is_on {
            return;
        }
        let size = frame.size();
        let heights_of = |pixels: &[u32], heights: &mut Vec<u8>, flip: u8| {
            heights.clear();
            heights.extend(pixels.iter().map(|pixel| depth(*pixel) as u8 ^ flip));
        };
        let flip = if self.is_inverted { 0xFF } else { 0 };
        if self.buffer == 0 {
            heights_of(frame.image, &mut self.heights, flip);
        } else {
            let Some(pixels) = frame.buffers.get(self.buffer - 1, size) else {
                return;
            };
            heights_of(pixels, &mut self.heights, flip);
        }
        self.code.step(frame);
        let [x, y, is_beat, is_long_beat, amount] = self.names;
        let sign = |is_so: bool| if is_so { -1.0 } else { 1.0 };
        self.code.set(is_beat, sign(frame.is_beat));
        self.code.set(is_long_beat, sign(self.frames_left > 0));
        if self.is_on_beats && frame.is_beat {
            self.depth_now = self.beat_depth;
            self.frames_left = self.frames;
        } else if self.frames_left == 0 {
            self.depth_now = self.depth;
        }

        let (width, height) = size;
        let scale = if self.is_old { 0.01 } else { 1.0 };
        let light =
            |value: f64, side: usize| place(value * scale * side as f64).clamp(0, side as i32);
        let light = (
            light(self.code.get(x), width),
            light(self.code.get(y), height),
        );
        frame.spare.fill(0);
        if self.shows_light && light.0 < width as i32 && light.1 < height as i32 {
            frame.spare[light.1 as usize * width + light.0 as usize] = WHITE;
        }
        let part = self.code.get(amount).clamp(0.0, 1.0);
        self.code.set(amount, part);
        self.depth_now = (f64::from(self.depth_now) * part) as i32;
        let depth = (self.depth_now << 8) / 100;

        // Black that is all alone in the image itself stays as it was cleared.
        let flat = if self.buffer == 0 { flip } else { 0 };
        let skips = self.buffer == 0;
        for y in 1..height - 1 {
            let start = y * width;
            let rows = Rows {
                above: &self.heights[start - width + 1..start - 1],
                row: &self.heights[start..start + width],
                below: &self.heights[start + width + 1..start + 2 * width - 1],
                pixels: &frame.image[start + 1..start + width - 1],
            };
            let to = &mut frame.spare[start + 1..start + width - 1];
            let from_light = (1 - light.0, y as i32 - light.1);
            let mix = self.mix;
            let keeps = skips.then_some(flat);
            match mix {
                Mix::Add => rows.light(to, from_light, depth, keeps, blend::add),
                Mix::Average => rows.light(to, from_light, depth, keeps, blend::average),
                _ => rows.light(to, from_light, depth, keeps, |_, lit| lit),
            }
        }
        if self.frames_left > 0 {
            self.frames_left -= 1;
            if self.frames_left > 0 {
                let step = (self.depth - self.beat_depth).abs() / self.frames;
                let is_deeper = self.beat_depth > self.depth;
                self.depth_now += if is_deeper { -step } else { step };
            }
        }
        frame.turn();
    }
}

struct Rows<'a> {
    above: &'a [u8],
    row: &'a [u8],
    below: &'a [u8],
    pixels: &'a [u32],
}

impl Rows<'_> {
    #[inline(always)]
    fn light(
        &self,
        to: &mut [u32],
        from_light: (i32, i32),
        depth: i32,
        keeps: Option<u8>,
        mix: impl Fn(u32, u32) -> u32,
    ) {
        const MOST: u32 = 0x00FE_FEFE;
        let count = to.len();
        let (above, below) = (&self.above[..count], &self.below[..count]);
        let (left, right) = (&self.row[..count], &self.row[2..count + 2]);
        let pixels = &self.pixels[..count];
        let (flat, skips) = (keeps.unwrap_or(0), keeps.is_some());
        for x in 0..count {
            let across = i32::from(right[x]) - i32::from(left[x]) - from_light.0 - x as i32;
            let down = i32::from(below[x]) - i32::from(above[x]) - from_light.1;
            let across = (127 - across.abs()).max(0);
            let down = (127 - down.abs()).max(0);
            let light = ((across * down * depth) >> 14).min(255) as u32;
            let lit = blend::min(blend::add(pixels[x], light * 0x0001_0101), MOST);
            let around =
                (above[x] ^ flat) | (below[x] ^ flat) | (left[x] ^ flat) | (right[x] ^ flat);
            let value = mix(pixels[x], lit);
            to[x] = if skips && around == 0 { 0 } else { value };
        }
    }
}
