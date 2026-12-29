//! Words on the image. AVS drew them with any font of Windows. Here there is one, made of strokes.

use crate::blend::{Mix, WHITE};
use crate::bytes::Bytes;
use crate::effects::Effect;
use crate::frame::Frame;

/// Letters from the space to `~`, five columns each with the top in the lowest of seven bits.
const LETTERS: [[u8; 5]; 95] = [
    [0x00, 0x00, 0x00, 0x00, 0x00],
    [0x00, 0x00, 0x5F, 0x00, 0x00],
    [0x00, 0x07, 0x00, 0x07, 0x00],
    [0x14, 0x7F, 0x14, 0x7F, 0x14],
    [0x24, 0x2A, 0x7F, 0x2A, 0x12],
    [0x23, 0x13, 0x08, 0x64, 0x62],
    [0x36, 0x49, 0x55, 0x22, 0x50],
    [0x00, 0x05, 0x03, 0x00, 0x00],
    [0x00, 0x1C, 0x22, 0x41, 0x00],
    [0x00, 0x41, 0x22, 0x1C, 0x00],
    [0x08, 0x2A, 0x1C, 0x2A, 0x08],
    [0x08, 0x08, 0x3E, 0x08, 0x08],
    [0x00, 0x50, 0x30, 0x00, 0x00],
    [0x08, 0x08, 0x08, 0x08, 0x08],
    [0x00, 0x60, 0x60, 0x00, 0x00],
    [0x20, 0x10, 0x08, 0x04, 0x02],
    [0x3E, 0x51, 0x49, 0x45, 0x3E],
    [0x00, 0x42, 0x7F, 0x40, 0x00],
    [0x42, 0x61, 0x51, 0x49, 0x46],
    [0x21, 0x41, 0x45, 0x4B, 0x31],
    [0x18, 0x14, 0x12, 0x7F, 0x10],
    [0x27, 0x45, 0x45, 0x45, 0x39],
    [0x3C, 0x4A, 0x49, 0x49, 0x30],
    [0x01, 0x71, 0x09, 0x05, 0x03],
    [0x36, 0x49, 0x49, 0x49, 0x36],
    [0x06, 0x49, 0x49, 0x29, 0x1E],
    [0x00, 0x36, 0x36, 0x00, 0x00],
    [0x00, 0x56, 0x36, 0x00, 0x00],
    [0x08, 0x14, 0x22, 0x41, 0x00],
    [0x14, 0x14, 0x14, 0x14, 0x14],
    [0x00, 0x41, 0x22, 0x14, 0x08],
    [0x02, 0x01, 0x51, 0x09, 0x06],
    [0x32, 0x49, 0x79, 0x41, 0x3E],
    [0x7E, 0x11, 0x11, 0x11, 0x7E],
    [0x7F, 0x49, 0x49, 0x49, 0x36],
    [0x3E, 0x41, 0x41, 0x41, 0x22],
    [0x7F, 0x41, 0x41, 0x22, 0x1C],
    [0x7F, 0x49, 0x49, 0x49, 0x41],
    [0x7F, 0x09, 0x09, 0x09, 0x01],
    [0x3E, 0x41, 0x49, 0x49, 0x7A],
    [0x7F, 0x08, 0x08, 0x08, 0x7F],
    [0x00, 0x41, 0x7F, 0x41, 0x00],
    [0x20, 0x40, 0x41, 0x3F, 0x01],
    [0x7F, 0x08, 0x14, 0x22, 0x41],
    [0x7F, 0x40, 0x40, 0x40, 0x40],
    [0x7F, 0x02, 0x0C, 0x02, 0x7F],
    [0x7F, 0x04, 0x08, 0x10, 0x7F],
    [0x3E, 0x41, 0x41, 0x41, 0x3E],
    [0x7F, 0x09, 0x09, 0x09, 0x06],
    [0x3E, 0x41, 0x51, 0x21, 0x5E],
    [0x7F, 0x09, 0x19, 0x29, 0x46],
    [0x46, 0x49, 0x49, 0x49, 0x31],
    [0x01, 0x01, 0x7F, 0x01, 0x01],
    [0x3F, 0x40, 0x40, 0x40, 0x3F],
    [0x1F, 0x20, 0x40, 0x20, 0x1F],
    [0x3F, 0x40, 0x38, 0x40, 0x3F],
    [0x63, 0x14, 0x08, 0x14, 0x63],
    [0x07, 0x08, 0x70, 0x08, 0x07],
    [0x61, 0x51, 0x49, 0x45, 0x43],
    [0x00, 0x7F, 0x41, 0x41, 0x00],
    [0x02, 0x04, 0x08, 0x10, 0x20],
    [0x00, 0x41, 0x41, 0x7F, 0x00],
    [0x04, 0x02, 0x01, 0x02, 0x04],
    [0x40, 0x40, 0x40, 0x40, 0x40],
    [0x00, 0x01, 0x02, 0x04, 0x00],
    [0x20, 0x54, 0x54, 0x54, 0x78],
    [0x7F, 0x48, 0x44, 0x44, 0x38],
    [0x38, 0x44, 0x44, 0x44, 0x20],
    [0x38, 0x44, 0x44, 0x48, 0x7F],
    [0x38, 0x54, 0x54, 0x54, 0x18],
    [0x08, 0x7E, 0x09, 0x01, 0x02],
    [0x0C, 0x52, 0x52, 0x52, 0x3E],
    [0x7F, 0x08, 0x04, 0x04, 0x78],
    [0x00, 0x44, 0x7D, 0x40, 0x00],
    [0x20, 0x40, 0x44, 0x3D, 0x00],
    [0x7F, 0x10, 0x28, 0x44, 0x00],
    [0x00, 0x41, 0x7F, 0x40, 0x00],
    [0x7C, 0x04, 0x18, 0x04, 0x78],
    [0x7C, 0x08, 0x04, 0x04, 0x78],
    [0x38, 0x44, 0x44, 0x44, 0x38],
    [0x7C, 0x14, 0x14, 0x14, 0x08],
    [0x08, 0x14, 0x14, 0x18, 0x7C],
    [0x7C, 0x08, 0x04, 0x04, 0x08],
    [0x48, 0x54, 0x54, 0x54, 0x20],
    [0x04, 0x3F, 0x44, 0x40, 0x20],
    [0x3C, 0x40, 0x40, 0x20, 0x7C],
    [0x1C, 0x20, 0x40, 0x20, 0x1C],
    [0x3C, 0x40, 0x30, 0x40, 0x3C],
    [0x44, 0x28, 0x10, 0x28, 0x44],
    [0x0C, 0x50, 0x50, 0x50, 0x3C],
    [0x44, 0x64, 0x54, 0x4C, 0x44],
    [0x00, 0x08, 0x36, 0x41, 0x00],
    [0x00, 0x00, 0x7F, 0x00, 0x00],
    [0x00, 0x41, 0x36, 0x08, 0x00],
    [0x08, 0x04, 0x08, 0x10, 0x08],
];

/// How wide a letter is with the space after it, in dots.
const PITCH: f32 = 6.0;

/// No colour: nothing is drawn there.
const CLEAR: u32 = u32::MAX;

pub(crate) struct Text {
    is_on: bool,
    colour: u32,
    mix: Mix,
    is_on_beats: bool,
    has_gaps: bool,
    is_anywhere: bool,
    is_random: bool,
    upright: i32,
    level: i32,
    beat_frames: i32,
    frames: i32,
    size: i32,
    is_bold: bool,
    words: Vec<String>,
    edge: Edge,
    edge_colour: u32,
    edge_size: i32,
    now: Now,
    drawn: Drawn,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Edge {
    None,
    Around,
    Shadow,
}

/// Which word is shown, and where.
struct Now {
    word: usize,
    is_word: bool,
    frames: i32,
    beat_left: i32,
    is_moved: bool,
    shift: (i32, i32),
}

/// The words as they were drawn last.
#[derive(Debug, Default)]
struct Drawn {
    words: String,
    pixels: Vec<u32>,
    width: usize,
}

impl Text {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let is_on = bytes.is(true);
        let colour = bytes.colour(WHITE);
        let mix = Mix::of_switches(bytes.is(false), bytes.is(false));
        let [is_on_beats, has_gaps, is_anywhere] = [(); 3].map(|()| bytes.is(false));
        let (upright, level) = (bytes.int(4), bytes.int(1));
        let (beat_frames, frames) = (bytes.int(15), bytes.int(15));
        bytes.take(60);
        let mut font = Bytes(bytes.take(60).unwrap_or_default());
        let size = match font.int(0).unsigned_abs() {
            0 => 16,
            size => size.min(1000) as i32,
        };
        font.take(12);
        let is_bold = font.int(400) > 500;
        let text = bytes.text();
        let edges = bytes.is(false);
        let edge_colour = bytes.colour(0);
        let shift = (bytes.int(0), bytes.int(0));
        let shift = (shift.0.clamp(-200, 200), shift.1.clamp(-200, 200));
        let edge_size = bytes.int(1).clamp(0, 64);
        let is_random = bytes.is(false);
        let has_shadow = bytes.is(false);
        Self {
            is_on,
            colour,
            mix,
            is_on_beats,
            has_gaps,
            is_anywhere,
            is_random,
            upright,
            level,
            beat_frames,
            frames,
            size,
            is_bold,
            words: text.split(';').map(str::to_owned).collect(),
            edge: match (edges, has_shadow) {
                (true, _) => Edge::Around,
                (_, true) => Edge::Shadow,
                _ => Edge::None,
            },
            edge_colour,
            edge_size,
            now: Now {
                word: 0,
                is_word: false,
                frames: 0,
                beat_left: 0,
                is_moved: false,
                shift,
            },
            drawn: Drawn::default(),
        }
    }

    /// Goes on to the next word when it is time. Says whether it did.
    fn step(&mut self, frame: &mut Frame<'_>) -> bool {
        let now = &mut self.now;
        now.frames += 1;
        let is_next = if self.is_on_beats {
            frame.is_beat && now.beat_left == 0
        } else {
            now.frames > self.frames
        };
        if self.is_on_beats && now.beat_left > 0 {
            now.beat_left -= 1;
        }
        if is_next {
            now.frames = 0;
            if self.is_on_beats {
                now.beat_left = self.beat_frames.max(1);
            }
            if !self.has_gaps || now.is_word {
                now.word = if self.is_random {
                    frame.random.below(self.words.len() as i32) as usize
                } else {
                    (now.word + 1) % self.words.len()
                };
            }
            now.is_word = !now.is_word;
        }
        is_next
    }

    /// The word with what stands for a value replaced by it.
    fn word(&self, frame: &Frame<'_>) -> String {
        let mut rest = self.words[self.now.word].as_str();
        let mut word = String::new();
        while let Some(at) = rest.find("$(") {
            word.push_str(&rest[..at]);
            rest = &rest[at..];
            let Some(end) = rest.find(')') else {
                break;
            };
            let name = &rest[2..end];
            if name.starts_with("playpos") {
                let seconds = frame.seconds.max(0.0) as u64;
                word.push_str(&format!("{}:{:02}", seconds / 60, seconds % 60));
            } else if let Some(value) = name.strip_prefix("reg") {
                word.push_str(&register(value, &frame.shared.registers));
            } else if !name.starts_with("playlen") && !name.starts_with("title") {
                word.push_str(&rest[..=end]);
            }
            rest = &rest[end + 1..];
        }
        word.push_str(rest);
        word.truncate(
            word.char_indices()
                .nth(255)
                .map_or(word.len(), |(at, _)| at),
        );
        word
    }

    /// Draws the words with their edge, unless they are there already.
    fn fit(&mut self, words: String) {
        if self.drawn.words == words && self.drawn.width > 0 {
            return;
        }
        let mask = Mask::new(&words, self.size as f32, self.is_bold);
        let edge = self.edge_size as usize;
        let width = mask.width + 2 * edge;
        let mut pixels = vec![CLEAR; width * (mask.height + 2 * edge)];
        let mut put = |x: usize, y: usize, colour: u32| {
            for (row, dots) in mask.dots.chunks_exact(mask.width).enumerate() {
                let to = &mut pixels[(y + row) * width + x..];
                for (to, dot) in to.iter_mut().zip(dots) {
                    if *dot {
                        *to = colour;
                    }
                }
            }
        };
        let ends = [0, edge, 2 * edge];
        match self.edge {
            Edge::None => {}
            Edge::Shadow => put(2 * edge, 2 * edge, self.edge_colour),
            Edge::Around => {
                for (x, y) in ends.into_iter().flat_map(|x| ends.map(|y| (x, y))) {
                    put(x, y, self.edge_colour);
                }
            }
        }
        put(edge, edge, self.colour);
        self.drawn = Drawn {
            words,
            pixels,
            width,
        };
    }
}

/// A register as `$(reg00:4.2)` wants it: `format` is what comes after "reg".
fn register(format: &str, registers: &[f64]) -> String {
    let (number, format) = format.split_once(':').unwrap_or((format, ""));
    let value = number.trim().parse().ok();
    let value = value.and_then(|number: usize| registers.get(number));
    let (width, digits) = format.split_once('.').unwrap_or((format, "6"));
    let width = width.parse().unwrap_or(0).min(40);
    let digits = digits.parse().unwrap_or(6).min(20);
    let value = value.copied().unwrap_or(0.0).clamp(-1e15, 1e15);
    format!("{value:width$.digits$}")
}

/// Which pixels letters cover.
struct Mask {
    dots: Vec<bool>,
    width: usize,
    height: usize,
}

impl Mask {
    fn new(words: &str, size: f32, is_bold: bool) -> Self {
        // Large letters of a common font are seven tenths of its size, and seven dots here.
        let high = size * 0.72 / 7.0;
        let wide = high * 0.82;
        let thick = high * if is_bold { 0.85 } else { 0.55 };
        let count = words.chars().count().max(1);
        let width = ((count as f32 * PITCH * wide).ceil() as usize).clamp(1, 8192);
        let height = ((size * 1.15).ceil() as usize).max(1);
        let mut mask = Self {
            dots: vec![false; width * height],
            width,
            height,
        };
        let top = size * 0.2 + high * 0.5;
        for (at, letter) in words.chars().enumerate() {
            let letter = (letter as usize).wrapping_sub(' ' as usize);
            let Some(columns) = LETTERS.get(letter) else {
                continue;
            };
            let left = (at as f32 * PITCH + 1.0) * wide;
            let is_dot = |x: usize, y: usize| {
                y < 7 && columns.get(x).is_some_and(|column| column >> y & 1 != 0)
            };
            for (x, y) in (0..5).flat_map(|x| (0..7).map(move |y| (x, y))) {
                if !is_dot(x, y) {
                    continue;
                }
                let place = |x: usize, y: usize| (left + x as f32 * wide, top + y as f32 * high);
                let from = place(x, y);
                mask.stroke(from, from, thick);
                if is_dot(x + 1, y) {
                    mask.stroke(from, place(x + 1, y), thick);
                }
                if is_dot(x, y + 1) {
                    mask.stroke(from, place(x, y + 1), thick);
                }
                // Dots that only touch at a corner make a slope.
                if is_dot(x + 1, y + 1) && !is_dot(x + 1, y) && !is_dot(x, y + 1) {
                    mask.stroke(from, place(x + 1, y + 1), thick);
                }
                if y > 0 && is_dot(x + 1, y - 1) && !is_dot(x + 1, y) && !is_dot(x, y - 1) {
                    mask.stroke(from, place(x + 1, y - 1), thick);
                }
            }
        }
        mask
    }

    fn stroke(&mut self, from: (f32, f32), to: (f32, f32), thick: f32) {
        let half = (thick / 2.0).max(0.5);
        let low = |a: f32, b: f32| (a.min(b) - half).floor().max(0.0) as usize;
        let high = |a: f32, b: f32, end: usize| ((a.max(b) + half).ceil() as usize + 1).min(end);
        let line = (to.0 - from.0, to.1 - from.1);
        let length = (line.0 * line.0 + line.1 * line.1).max(1e-6);
        for y in low(from.1, to.1)..high(from.1, to.1, self.height) {
            for x in low(from.0, to.0)..high(from.0, to.0, self.width) {
                let off = (x as f32 + 0.5 - from.0, y as f32 + 0.5 - from.1);
                let along = ((off.0 * line.0 + off.1 * line.1) / length).clamp(0.0, 1.0);
                let away = (off.0 - line.0 * along).hypot(off.1 - line.1 * along);
                if away <= half {
                    self.dots[y * self.width + x] = true;
                }
            }
        }
    }
}

impl Effect for Text {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if !self.is_on {
            return;
        }
        let is_next = self.step(frame);
        let is_gap = self.has_gaps && !self.now.is_word;
        if (self.is_on_beats && self.now.beat_left == 0) || is_gap {
            return;
        }
        let words = self.word(frame);
        if words.trim().is_empty() {
            return;
        }
        self.fit(words);
        let edge = self.edge_size;
        let width = self.drawn.width as i32;
        let height = (self.drawn.pixels.len() / self.drawn.width) as i32;
        let sides = frame.sides();
        if is_next && self.is_anywhere {
            let mut shift =
                |side: i32, taken: i32| frame.random.below(((side - taken) * 100 / side).max(1));
            self.now.shift = (shift(sides.0, width), shift(sides.1, height));
            self.now.is_moved = true;
        }
        let (across, down) = if self.now.is_moved {
            (0, 0)
        } else {
            (self.level, self.upright)
        };
        let inner = (width - 2 * edge, height - 2 * edge);
        let left = match across {
            1 => (sides.0 - inner.0) / 2,
            2 => sides.0 - inner.0,
            _ => 0,
        };
        let top = match down {
            4 => (sides.1 - inner.1) / 2,
            8 => sides.1 - inner.1,
            _ => 0,
        };
        let left = left + self.now.shift.0 * sides.0 / 100 - edge;
        let top = top + self.now.shift.1 * sides.1 / 100 - edge;
        let mix = self.mix;
        for (y, row) in self.drawn.pixels.chunks_exact(self.drawn.width).enumerate() {
            let y = top + y as i32;
            if y < 0 || y >= sides.1 {
                continue;
            }
            let from = (-left).max(0) as usize;
            let start = y as usize * frame.width;
            let to = &mut frame.image[start..start + frame.width];
            let to = to.iter_mut().skip(left.max(0) as usize);
            for (to, colour) in to.zip(row.iter().skip(from)) {
                if *colour != CLEAR {
                    *to = mix.one(*to, *colour);
                }
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn registers_are_written_as_asked() {
        let registers = [1.5, -2.25];
        assert_eq!(register("00:6.2", &registers), "  1.50");
        assert_eq!(register("01:.1", &registers), "-2.2");
        assert_eq!(register("77:9999999.99999", &registers).len(), 40);
    }
}
