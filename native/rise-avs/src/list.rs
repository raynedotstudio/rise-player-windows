//! Lists of effects, which can be in each other.

use rise_eel::Name;

use crate::blend::{self, depth, Mix};
use crate::bytes::Bytes;
use crate::code::{Code, Texts};
use crate::effects::{self, Effect};
use crate::frame::{part, resize, Frame};

/// The number that says an entry is a list.
const LIST: i32 = -2;

/// The entry with the scripts of the list it is in.
const LIST_CODE: &str = "AVS 2.8+ Effect List Config";

/// A damaged file could go on with lists in lists for ever.
const DEEPEST: usize = 32;

const ADJUSTABLE: i32 = 10;
const BUFFER: i32 = 12;

/// How the image goes in or out of a list.
struct Way {
    mix: i32,
    share: u32,
    buffer: usize,
    is_inverted: bool,
}

impl Way {
    /// The ways are the same for in and out. Two of them only change places in the file.
    fn put(&self, under: &mut [u32], over: &[u32], frame: &Frame<'_>) {
        let mix = match self.mix {
            1 => Mix::Replace,
            2 => Mix::Average,
            3 => Mix::Max,
            4 => Mix::Add,
            5 => Mix::Subtract,
            6 => Mix::SubtractFrom,
            7 => Mix::EveryOtherLine,
            8 => Mix::EveryOtherPixel,
            9 => Mix::Xor,
            ADJUSTABLE if self.share >= 255 => Mix::Replace,
            ADJUSTABLE => Mix::Adjust(self.share),
            11 => Mix::Multiply,
            BUFFER => {
                if let Some(shares) = frame.buffers.get(self.buffer, frame.size()) {
                    let flip = if self.is_inverted { 0xFF } else { 0 };
                    for ((under, over), share) in under.iter_mut().zip(over).zip(shares) {
                        *under = blend::adjust(*over, *under, depth(*share) ^ flip);
                    }
                }
                return;
            }
            13 => Mix::Min,
            _ => return,
        };
        mix.image(under, over, frame.width);
    }
}

pub(crate) struct List {
    is_first: bool,
    clears: bool,
    is_on: bool,
    way_in: Way,
    way_out: Way,
    beat_frames: i32,
    is_on_beats: bool,
    frames_left: i32,
    code: Option<(Code, [Name; 7])>,
    effects: Vec<Box<dyn Effect>>,
    /// What the list has drawn, which is there again in the next frame.
    image: Vec<u32>,
    size: (usize, usize),
}

impl List {
    pub fn read(bytes: Bytes<'_>) -> Self {
        Self::read_at(bytes, 0)
    }

    fn read_at(mut bytes: Bytes<'_>, deep: usize) -> Self {
        let mut mode = i32::from(bytes.take(1).map_or(0, |byte| byte[0]));
        if mode & 0x80 != 0 {
            mode = mode & !0x80 | bytes.int(0);
        }
        // The length that is given there is four more than there are.
        let length = (mode as u32 >> 24).saturating_sub(4) as usize;
        let mut more = Bytes(bytes.take(length.min(bytes.len())).unwrap_or_default());
        let mut share = || more.int(128).clamp(0, 255) as u32;
        let shares = (share(), share());
        let buffers = (more.int(0), more.int(0));
        let inverted = (more.is(false), more.is(false));
        let is_on_beats = more.is(false);
        let way = |mix: i32, share: u32, buffer: i32, is_inverted: bool| Way {
            mix,
            share,
            buffer: usize::try_from(buffer).unwrap_or(usize::MAX),
            is_inverted,
        };
        let mut list = Self {
            is_first: deep == 0,
            clears: mode & 1 != 0,
            is_on: mode & 2 == 0,
            way_in: way(mode >> 8 & 31, shares.0, buffers.0, inverted.0),
            way_out: way(mode >> 16 & 31 ^ 1, shares.1, buffers.1, inverted.1),
            beat_frames: more.int(1),
            is_on_beats,
            frames_left: 0,
            code: None,
            effects: Vec::new(),
            image: Vec::new(),
            size: (0, 0),
        };
        while let Some(number) = bytes.next() {
            let name = if number >= effects::FIRST_NAMED {
                bytes.fixed_text(32)
            } else {
                String::new()
            };
            let length = usize::try_from(bytes.int(0)).unwrap_or(0);
            let Some(entry) = bytes.take(length.min(bytes.len())).map(Bytes) else {
                break;
            };
            list.add(number, &name, entry, deep);
        }
        list
    }

    fn add(&mut self, number: i32, name: &str, mut entry: Bytes<'_>, deep: usize) {
        if name == LIST_CODE {
            if entry.is(false) && !self.is_first {
                let (init, frame) = (entry.text(), entry.text());
                let mut code = Code::new(Texts {
                    init: &init,
                    frame: &frame,
                    ..Texts::default()
                });
                let names = ["beat", "alphain", "alphaout", "enabled", "clear", "w", "h"];
                let names = code.names(names);
                self.code = Some((code, names));
            }
        } else if number == LIST {
            if deep < DEEPEST {
                let list = Self::read_at(entry, deep + 1);
                self.effects.push(Box::new(list));
            }
        } else if name.is_empty() {
            self.effects.extend(effects::numbered(number, entry));
        } else {
            self.effects.extend(effects::named(name, entry));
        }
    }

    /// Runs the scripts, which can change whether and how the list is drawn.
    fn step(&mut self, frame: &mut Frame<'_>) {
        let Some((code, [beat, share_in, share_out, is_on, clears, w, h])) = &mut self.code else {
            return;
        };
        let number = |is_so: bool| f64::from(u8::from(is_so));
        code.set(*beat, number(frame.is_beat));
        code.set(*share_in, f64::from(self.way_in.share) / 255.0);
        code.set(*share_out, f64::from(self.way_out.share) / 255.0);
        code.set(*is_on, number(self.is_on));
        code.set(*clears, number(self.clears));
        code.set(*w, frame.width as f64);
        code.set(*h, frame.height as f64);
        code.begin(frame);
        code.frame(frame);
        frame.is_beat = code.get(*beat).abs() > 0.1;
        self.way_in.share = part(code.get(*share_in));
        self.way_out.share = part(code.get(*share_out));
        self.is_on = code.get(*is_on).abs() > 0.1;
        self.clears = code.get(*clears).abs() > 0.1;
    }

    fn draw_effects(&mut self, frame: &mut Frame<'_>) {
        for effect in &mut self.effects {
            effect.draw(frame);
        }
    }

    /// Draws on an image of its own, and puts that on the one it was given.
    fn draw_apart(&mut self, frame: &mut Frame<'_>) {
        let size = frame.size();
        resize(&mut self.image, self.size, size);
        self.size = size;
        if self.clears {
            self.image.fill(0);
        }
        self.way_in.put(&mut self.image, frame.image, frame);
        // The effects may leave another of the images in the place of this one.
        std::mem::swap(&mut self.image, frame.image);
        self.draw_effects(frame);
        std::mem::swap(&mut self.image, frame.image);
        let mut image = std::mem::take(frame.image);
        self.way_out.put(&mut image, &self.image, frame);
        *frame.image = image;
    }
}

impl Effect for List {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if self.is_first {
            if self.clears {
                frame.image.fill(0);
            }
            self.draw_effects(frame);
            return;
        }
        let is_beat = frame.is_beat;
        self.step(frame);
        if frame.is_beat && self.is_on_beats {
            self.frames_left = self.beat_frames;
        }
        if self.is_on || self.frames_left > 0 {
            self.frames_left = (self.frames_left - 1).max(0);
            let pen = std::mem::take(&mut frame.pen);
            if self.way_in.mix == 1 && self.way_out.mix == 1 {
                self.draw_effects(frame);
            } else {
                self.draw_apart(frame);
            }
            frame.pen = pen;
        }
        frame.is_beat = is_beat;
    }
}
