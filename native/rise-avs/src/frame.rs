//! What an effect works on.

use rise_eel::Shared;

use crate::blend::Mix;
use crate::sound::Heard;

/// The memory that delays may use, in pixels: 32 MB for each.
const MOST_DELAYED: usize = 8 << 20;

/// A quick source of numbers that need not be good.
#[derive(Debug)]
pub(crate) struct Random(u32);

impl Random {
    pub fn new() -> Self {
        Self(0x9E37_79B9)
    }

    #[inline(always)]
    pub fn next(&mut self) -> u32 {
        self.0 ^= self.0 << 13;
        self.0 ^= self.0 >> 17;
        self.0 ^= self.0 << 5;
        self.0
    }

    /// From 0 up to `end`, which is left out.
    #[inline(always)]
    pub fn below(&mut self, end: i32) -> i32 {
        ((self.next() >> 4) % end.max(1) as u32) as i32
    }
}

/// An image that is kept, and its size.
#[derive(Debug, Default)]
pub(crate) struct Kept {
    pub image: Vec<u32>,
    size: (usize, usize),
}

/// The eight images that all effects can keep things in.
#[derive(Debug, Default)]
pub(crate) struct Buffers([Kept; 8]);

impl Kept {
    /// The image, which is black when the size is new.
    pub fn fit(&mut self, size: (usize, usize)) -> &mut Vec<u32> {
        if self.size != size || self.image.is_empty() {
            self.size = size;
            self.image.clear();
            self.image.resize(size.0 * size.1, 0);
        }
        &mut self.image
    }
}

impl Buffers {
    /// None when nothing was kept there in this size.
    pub fn get(&self, which: usize, size: (usize, usize)) -> Option<&[u32]> {
        let kept = self.0.get(which)?;
        (kept.size == size && !kept.image.is_empty()).then_some(&kept.image)
    }

    pub fn make(&mut self, which: usize, size: (usize, usize)) -> &mut Vec<u32> {
        self.0[which.min(7)].fit(size)
    }
}

/// The last images in a ring.
#[derive(Debug, Default)]
pub(crate) struct Delay {
    frames: Vec<Vec<u32>>,
    at: usize,
}

impl Delay {
    /// Makes room for `count` images of so many pixels.
    fn fit(&mut self, count: usize, pixels: usize) -> bool {
        let count = count.min(MOST_DELAYED / pixels.max(1));
        if self
            .frames
            .first()
            .is_some_and(|first| first.len() != pixels)
        {
            self.frames.clear();
        }
        if self.frames.len() != count {
            // Puts the oldest first, so that the ring can be cut or made longer at its end.
            let at = self.at.min(self.frames.len());
            self.frames.rotate_left(at);
            let extra = self.frames.len().saturating_sub(count);
            self.frames.drain(..extra);
            let missing = count - self.frames.len();
            let oldest = self.frames.first().cloned();
            let oldest = oldest.unwrap_or_else(|| vec![0; pixels]);
            self.frames
                .splice(..0, std::iter::repeat(oldest).take(missing));
            self.at = 0;
        }
        self.at %= count.max(1);
        count > 0
    }

    /// Gives the image of `count` frames ago and keeps this one in its place.
    pub fn exchange(&mut self, count: usize, image: &mut Vec<u32>) {
        if self.fit(count, image.len()) {
            std::mem::swap(&mut self.frames[self.at], image);
            self.at = (self.at + 1) % self.frames.len();
        }
    }
}

/// A delay that some effects write to and others read from.
#[derive(Debug, Default)]
pub(crate) struct SharedDelay {
    delay: Delay,
    pub on_beats: bool,
    pub frames: usize,
    /// How many frames ago what is read was written.
    count: usize,
}

/// The six delays of the multi delay effect.
#[derive(Debug, Default)]
pub(crate) struct Delays {
    pub all: [SharedDelay; 6],
    since_beat: usize,
    pub is_used: bool,
}

impl Delays {
    pub fn next_frame(&mut self, is_beat: bool) {
        if !self.is_used {
            return;
        }
        let last = self.since_beat;
        if is_beat {
            self.since_beat = 0;
        }
        self.since_beat += 1;
        for delay in &mut self.all {
            if !delay.on_beats {
                delay.count = delay.frames;
            } else if is_beat {
                delay.count = last.min(400);
            }
            let frames = delay.delay.frames.len();
            if frames > 0 {
                delay.delay.at = (delay.delay.at + 1) % frames;
            }
        }
    }

    pub fn write(&mut self, which: usize, image: &[u32]) {
        let delay = &mut self.all[which.min(5)];
        if delay.count > 0 && delay.delay.fit(delay.count + 1, image.len()) {
            let at = delay.delay.at;
            delay.delay.frames[at].copy_from_slice(image);
        }
    }

    pub fn read(&mut self, which: usize, image: &mut [u32]) {
        let delay = &mut self.all[which.min(5)];
        if delay.count > 0 && delay.delay.fit(delay.count + 1, image.len()) {
            // The one after the newest is the oldest.
            let oldest = (delay.delay.at + 1) % delay.delay.frames.len();
            image.copy_from_slice(&delay.delay.frames[oldest]);
        }
    }
}

/// How points and lines go on the image.
#[derive(Debug, Clone, Copy, Default)]
pub(crate) struct Pen {
    pub mix: Mix,
    pub width: i32,
}

pub(crate) struct Frame<'a> {
    pub image: &'a mut Vec<u32>,
    /// As large as the image, with anything in it. An effect that cannot work in place draws here,
    /// and then calls `turn`.
    pub spare: &'a mut Vec<u32>,
    pub width: usize,
    pub height: usize,
    pub heard: &'a Heard,
    pub shared: &'a mut Shared,
    pub buffers: &'a mut Buffers,
    pub delays: &'a mut Delays,
    pub random: &'a mut Random,
    pub pen: Pen,
    pub is_beat: bool,
    pub seconds: f64,
    /// How many pixels lines, triangles and pictures may still draw in this frame. A script can ask
    /// for so many that it would take minutes.
    pub pixels_left: usize,
}

impl Frame<'_> {
    /// Makes what was drawn on the spare image the image.
    pub fn turn(&mut self) {
        std::mem::swap(self.image, self.spare);
    }

    pub fn size(&self) -> (usize, usize) {
        (self.width, self.height)
    }

    /// Takes this from the pixels that are left. False when there are none.
    pub fn may_draw(&mut self, pixels: usize) -> bool {
        self.pixels_left = self.pixels_left.saturating_sub(pixels);
        self.pixels_left > 0
    }

    /// The size, to work out places that can be outside of it.
    pub fn sides(&self) -> (i32, i32) {
        (self.width as i32, self.height as i32)
    }

    #[inline]
    pub fn dot(&mut self, x: i32, y: i32, colour: u32) {
        let mix = self.pen.mix;
        self.mixed_dot(x, y, colour, mix);
    }

    #[inline]
    pub fn mixed_dot(&mut self, x: i32, y: i32, colour: u32, mix: Mix) {
        if x >= 0 && y >= 0 && (x as usize) < self.width && (y as usize) < self.height {
            let at = y as usize * self.width + x as usize;
            self.image[at] = mix.one(self.image[at], colour);
        }
    }

    pub fn line(&mut self, from: (i32, i32), to: (i32, i32), colour: u32) {
        self.wide_line(from, to, colour, self.pen.width);
    }

    pub fn wide_line(&mut self, from: (i32, i32), to: (i32, i32), colour: u32, line_width: i32) {
        crate::line::draw(self, from, to, colour, line_width);
    }

    /// Pixels `from` up to `to` of a row, as far as they are on the image.
    #[inline]
    pub fn row(&mut self, y: i32, from: i32, to: i32, colour: u32, mix: Mix) {
        let (width, height) = self.sides();
        let (from, to) = (from.max(0), to.min(width));
        if y < 0 || y >= height || from >= to {
            return;
        }
        let start = y as usize * self.width;
        let row = &mut self.image[start + from as usize..start + to as usize];
        mix.colour(row, colour);
    }
}

/// A place on the image that a script gave, which can be anything.
#[inline]
pub(crate) fn place(value: f64) -> i32 {
    const FAR: f64 = 100_000.0;
    if value.is_nan() {
        -100_000
    } else {
        value.clamp(-FAR, FAR) as i32
    }
}

/// A part of a colour that a script gave, from 0 to 1.
#[inline]
pub(crate) fn part(value: f64) -> u32 {
    (value.clamp(0.0, 1.0) * 255.0) as u32
}

#[inline]
pub(crate) fn colour_of(red: u32, green: u32, blue: u32) -> u32 {
    red << 16 | green << 8 | blue
}

/// The same image in another size.
pub(crate) fn resize(image: &mut Vec<u32>, from: (usize, usize), to: (usize, usize)) {
    if from == to && image.len() == to.0 * to.1 {
        return;
    }
    if image.len() != from.0 * from.1 || image.is_empty() {
        image.clear();
        image.resize(to.0 * to.1, 0);
        return;
    }
    let mut resized = Vec::with_capacity(to.0 * to.1);
    for y in 0..to.1 {
        let row = &image[y * from.1 / to.1 * from.0..][..from.0];
        resized.extend((0..to.0).map(|x| row[x * from.0 / to.0]));
    }
    *image = resized;
}
