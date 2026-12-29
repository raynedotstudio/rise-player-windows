//! Effects that change the colour of each pixel by itself.

use rise_eel::Name;

use crate::blend::{self, add, average, depth, max, min, multiply, subtract, Mix, WHITE};
use crate::bytes::Bytes;
use crate::code::{Code, Texts};
use crate::effects::Effect;
use crate::frame::{colour_of, Frame};

/// The same value for all three parts of a colour.
const GREY: u32 = 0x0001_0101;

/// Goes some steps towards a colour.
pub(crate) struct FadeOut {
    step: u32,
    colour: u32,
}

impl FadeOut {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        Self {
            step: bytes.int(16).clamp(0, 255) as u32 * GREY,
            colour: bytes.colour(0),
        }
    }
}

impl Effect for FadeOut {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        let (step, colour) = (self.step, self.colour);
        if colour == 0 {
            blend::every(frame.image, |pixel| subtract(pixel, step));
        } else {
            blend::every(frame.image, |pixel| {
                min(add(pixel, step), max(subtract(pixel, step), colour))
            });
        }
    }
}

/// One colour on all, at every so many beats.
pub(crate) struct BeatClear {
    colour: u32,
    mix: Mix,
    beats: i32,
    count: i32,
}

impl BeatClear {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        Self {
            colour: bytes.colour(WHITE),
            mix: Mix::of_switches(false, bytes.is(false)),
            beats: bytes.int(1),
            count: 0,
        }
    }
}

impl Effect for BeatClear {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if frame.is_beat && self.beats != 0 {
            self.count += 1;
            if self.count >= self.beats {
                self.count = 0;
                self.mix.colour(frame.image, self.colour);
            }
        }
    }
}

/// One colour on all.
pub(crate) struct Clear {
    is_on: bool,
    colour: u32,
    mix: Option<Mix>,
    only_first: bool,
    is_done: bool,
}

impl Clear {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let is_on = bytes.is(true);
        let colour = bytes.colour(0);
        let (blend, averages) = (bytes.int(0), bytes.is(false));
        Self {
            is_on,
            colour,
            mix: (blend != 2).then(|| Mix::of_switches(blend != 0, averages)),
            only_first: bytes.is(false),
            is_done: false,
        }
    }
}

impl Effect for Clear {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if self.is_on && !(self.only_first && self.is_done) {
            self.is_done = true;
            let mix = self.mix.unwrap_or(frame.pen.mix);
            mix.colour(frame.image, self.colour);
        }
    }
}

/// Moves the strongest part of each colour, the weakest and the one between by their own steps.
pub(crate) struct ColourFade {
    bits: i32,
    steps: [i32; 3],
    beat_steps: [i32; 3],
    now: [i32; 3],
}

impl ColourFade {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let mut three =
            |otherwise: [i32; 3]| otherwise.map(|step| bytes.int(step).clamp(-255, 255));
        let bits = three([1, 8, -8]);
        let last = three([-8, bits[1], bits[2]]);
        let steps = [bits[1], bits[2], last[0]];
        let beat_steps = [last[1], last[2], bytes.int(last[0]).clamp(-255, 255)];
        Self {
            bits: bits[0],
            steps,
            beat_steps,
            now: steps,
        }
    }
}

impl Effect for ColourFade {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if self.bits == 0 {
            return;
        }
        // The second and the third go back to each other's step, as they did in AVS.
        let [first, second, third] = self.steps;
        for (now, to) in self.now.iter_mut().zip([first, third, second]) {
            *now += (to - *now).signum();
        }
        if self.bits & 4 == 0 {
            self.now = self.steps;
        } else if frame.is_beat && self.bits & 2 != 0 {
            let middle = frame.random.below(64) - 32;
            let middle = match middle {
                -15..=-1 => -32,
                0..=15 => 32,
                other => other,
            };
            self.now = [
                frame.random.below(32) - 6,
                middle,
                frame.random.below(32) - 6,
            ];
        } else if frame.is_beat {
            self.now = self.beat_steps;
        }
        let [first, second, third] = self.now;
        // For each kind of colour what is added to and taken from blue, green and red.
        let change = |blue: i32, green: i32, red: i32| {
            let part = |sign: i32| {
                let part = |step: i32| (step * sign).max(0) as u32;
                colour_of(part(red), part(green), part(blue))
            };
            (part(1), part(-1))
        };
        let kinds = [
            change(third, second, first),
            change(second, first, third),
            change(first, third, second),
            change(third, third, third),
        ];
        blend::every(frame.image, |pixel| {
            let blue = (pixel & 0xFF) as i32;
            let green = (pixel >> 8 & 0xFF) as i32;
            let red = (pixel >> 16 & 0xFF) as i32;
            // Named as in AVS, which took blue for red here.
            let (over, under) = (green - red, red - blue);
            let kind = if over > 0 && over > -under {
                0
            } else if under < 0 && over < -under {
                1
            } else if over < 0 && under > 0 {
                2
            } else {
                3
            };
            let (more, less) = kinds[kind];
            subtract(add(pixel, more), less)
        });
    }
}

/// Changes colours that are darker than, lighter than or near to one to another one.
pub(crate) struct ColourClip {
    kind: i32,
    colour: u32,
    to: u32,
    distance: i32,
}

impl ColourClip {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let kind = bytes.int(1);
        let colour = bytes.colour(0x20_2020);
        Self {
            kind,
            colour,
            to: bytes.colour(colour),
            distance: bytes.int(10).clamp(0, 255),
        }
    }
}

impl Effect for ColourClip {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        let (colour, to) = (self.colour, self.to);
        let change = |is_so: bool, pixel: u32| if is_so { to } else { pixel };
        match self.kind {
            0 => {}
            1 => blend::every(frame.image, |pixel| {
                change(subtract(pixel, colour) == 0, pixel)
            }),
            2 => blend::every(frame.image, |pixel| {
                change(subtract(colour, pixel) == 0, pixel)
            }),
            _ => {
                let far = (self.distance * 2).pow(2);
                blend::every(frame.image, |pixel| {
                    let part = |shift: u32| {
                        let off = (pixel >> shift & 0xFF) as i32 - (colour >> shift & 0xFF) as i32;
                        off * off
                    };
                    change(part(0) + part(8) + part(16) <= far, pixel)
                });
            }
        }
    }
}

/// More or less of red, green and blue.
pub(crate) struct Brightness {
    is_on: bool,
    mix: Mix,
    /// In parts of 65536.
    scales: [u32; 3],
    /// A colour that stays as it is, and how far others may be from it.
    keeps: Option<(u32, u32)>,
}

impl Brightness {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let is_on = bytes.is(true);
        let mix = Mix::of_switches(bytes.is(false), bytes.is(true));
        let scales = [0; 3].map(|step| {
            let step = bytes.int(step).clamp(-4096, 4096) as f32;
            let steps = if step < 0.0 { 1.0 } else { 16.0 };
            ((1.0 + steps * step / 4096.0) * 65536.0) as u32
        });
        bytes.int(0);
        let colour = bytes.colour(0);
        let keeps = bytes.is(false);
        let distance = bytes.int(16).clamp(0, 255) as u32 * GREY;
        Self {
            is_on,
            mix,
            scales,
            keeps: keeps.then_some((colour, distance)),
        }
    }
}

impl Effect for Brightness {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if !self.is_on {
            return;
        }
        let [red, green, blue] = self.scales;
        let scaled = |pixel: u32| {
            let part = |shift: u32, scale: u32| (((pixel >> shift & 0xFF) * scale) >> 16).min(255);
            colour_of(part(16, red), part(8, green), part(0, blue))
        };
        if let Some((colour, distance)) = self.keeps {
            let mix = self.mix;
            blend::every(frame.image, |pixel| {
                let off = subtract(pixel, colour) | subtract(colour, pixel);
                if subtract(off, distance) == 0 {
                    pixel
                } else {
                    mix.one(pixel, scaled(pixel))
                }
            });
            return;
        }
        match self.mix {
            Mix::Add => blend::every(frame.image, |pixel| add(pixel, scaled(pixel))),
            Mix::Average => blend::every(frame.image, |pixel| average(pixel, scaled(pixel))),
            _ => blend::every(frame.image, scaled),
        }
    }
}

/// Twice as light, or half.
pub(crate) struct FastBrightness {
    kind: i32,
}

impl FastBrightness {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        Self { kind: bytes.int(0) }
    }
}

impl Effect for FastBrightness {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        match self.kind {
            0 => blend::every(frame.image, |pixel| add(pixel, pixel)),
            1 => blend::every(frame.image, |pixel| pixel >> 1 & 0x007F_7F7F),
            _ => {}
        }
    }
}

pub(crate) struct Invert {
    is_on: bool,
}

impl Invert {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        Self {
            is_on: bytes.is(true),
        }
    }
}

impl Effect for Invert {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if self.is_on {
            blend::every(frame.image, |pixel| pixel ^ WHITE);
        }
    }
}

/// All in shades of one colour.
pub(crate) struct UniqueTone {
    is_on: bool,
    mix: Mix,
    tones: Box<[u32; 256]>,
}

impl UniqueTone {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let is_on = bytes.is(true);
        let colour = bytes.colour(WHITE);
        let mix = Mix::of_switches(bytes.is(false), bytes.is(false));
        let is_inverted = bytes.is(false);
        let mut tones = Box::new([0; 256]);
        for (at, tone) in tones.iter_mut().enumerate() {
            let light = if is_inverted { 255 - at } else { at } as f64 / 255.0;
            let part = |shift: u32| (light * f64::from(colour >> shift & 0xFF)) as u32;
            *tone = colour_of(part(16), part(8), part(0));
        }
        Self { is_on, mix, tones }
    }
}

impl Effect for UniqueTone {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if !self.is_on {
            return;
        }
        let tone = |pixel: u32| self.tones[(depth(pixel) & 0xFF) as usize];
        match self.mix {
            Mix::Add => blend::every(frame.image, |pixel| add(pixel, tone(pixel))),
            Mix::Average => blend::every(frame.image, |pixel| average(pixel, tone(pixel))),
            _ => blend::every(frame.image, tone),
        }
    }
}

/// Every value of red, green and blue goes to what a script says.
pub(crate) struct ColourModifier {
    code: Code,
    names: [Name; 4],
    is_always: bool,
    /// For red, green and blue, each in its place in a colour.
    tables: Box<[[u32; 256]; 3]>,
    is_made: bool,
}

impl ColourModifier {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let scripts = bytes.scripts().unwrap_or_default();
        let mut code = Code::new(Texts::point_first(&scripts));
        Self {
            names: code.names(["red", "green", "blue", "beat"]),
            code,
            is_always: bytes.is(true),
            tables: Box::new([[0; 256]; 3]),
            is_made: false,
        }
    }
}

impl Effect for ColourModifier {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        let beat = f64::from(u8::from(frame.is_beat));
        self.code.set(self.names[3], beat);
        self.code.step(frame);
        if self.is_always || !self.is_made {
            self.is_made = true;
            for at in 0..256 {
                for name in &self.names[..3] {
                    self.code.set(*name, at as f64 / 255.0);
                }
                self.code.point(frame);
                for (table, (name, shift)) in self
                    .tables
                    .iter_mut()
                    .zip(self.names.iter().zip([16, 8, 0]))
                {
                    let value = (self.code.get(*name) * 255.0 + 0.5).clamp(0.0, 255.0);
                    table[at] = (value as u32) << shift;
                }
            }
        }
        let [red, green, blue] = &*self.tables;
        blend::every(frame.image, |pixel| {
            red[(pixel >> 16 & 0xFF) as usize]
                | green[(pixel >> 8 & 0xFF) as usize]
                | blue[(pixel & 0xFF) as usize]
        });
    }
}

/// Swaps red, green and blue.
pub(crate) struct ChannelShift {
    order: Order,
    is_on_beats: bool,
}

#[derive(Debug, Clone, Copy)]
enum Order {
    Rgb,
    Rbg,
    Gbr,
    Grb,
    Brg,
    Bgr,
}

impl ChannelShift {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        Self {
            // The numbers are those of the buttons in its window.
            order: match bytes.int(1020) {
                1018 => Order::Gbr,
                1019 => Order::Brg,
                1020 => Order::Rbg,
                1021 => Order::Bgr,
                1022 => Order::Grb,
                _ => Order::Rgb,
            },
            is_on_beats: bytes.is(true),
        }
    }
}

impl Effect for ChannelShift {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if frame.is_beat && self.is_on_beats {
            self.order = match frame.random.below(6) {
                0 => Order::Rgb,
                1 => Order::Rbg,
                2 => Order::Gbr,
                3 => Order::Grb,
                4 => Order::Brg,
                _ => Order::Bgr,
            };
        }
        let image = &mut frame.image[..];
        match self.order {
            Order::Rgb => {}
            Order::Rbg => blend::every(image, |pixel| {
                pixel & 0x00FF_0000 | (pixel & 0xFF) << 8 | pixel >> 8 & 0xFF
            }),
            Order::Gbr => blend::every(image, |pixel| {
                (pixel << 8 & 0x00FF_FF00) | pixel >> 16 & 0xFF
            }),
            Order::Grb => blend::every(image, |pixel| {
                (pixel & 0xFF00) << 8 | pixel >> 8 & 0xFF00 | pixel & 0xFF
            }),
            Order::Brg => blend::every(image, |pixel| (pixel & 0xFF) << 16 | pixel >> 8 & 0xFFFF),
            Order::Bgr => blend::every(image, |pixel| {
                (pixel & 0xFF) << 16 | pixel & 0xFF00 | pixel >> 16 & 0xFF
            }),
        }
    }
}

/// Leaves only the top bits of each part of a colour.
pub(crate) struct ColourReduction {
    mask: u32,
}

impl ColourReduction {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        // Without the whole of its setting it left no bits at all.
        let levels = match bytes.take(260) {
            Some(_) => bytes.int(0).clamp(0, 8),
            None => 0,
        };
        Self {
            mask: (0xFF << (8 - levels) & 0xFF) * GREY,
        }
    }
}

impl Effect for ColourReduction {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        let mask = self.mask;
        blend::every(frame.image, |pixel| pixel & mask);
    }
}

/// So many times as light.
pub(crate) struct Multiplier {
    kind: i32,
}

impl Multiplier {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        Self { kind: bytes.int(0) }
    }
}

impl Effect for Multiplier {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        let image = &mut frame.image[..];
        let twice = |pixel: u32| add(pixel, pixel);
        match self.kind {
            0 => blend::every(image, |pixel| if pixel == 0 { 0 } else { WHITE }),
            1 => blend::every(image, |pixel| twice(twice(twice(pixel)))),
            2 => blend::every(image, |pixel| twice(twice(pixel))),
            3 => blend::every(image, twice),
            4 => blend::every(image, |pixel| pixel >> 1 & 0x007F_7F7F),
            5 => blend::every(image, |pixel| pixel >> 2 & 0x003F_3F3F),
            6 => blend::every(image, |pixel| pixel >> 3 & 0x001F_1F1F),
            7 => blend::every(image, |pixel| if pixel == WHITE { WHITE } else { 0 }),
            _ => {}
        }
    }
}

/// Middle tones become the lightest, or outlines.
pub(crate) struct MultiFilter {
    is_on: bool,
    kind: i32,
    toggles: bool,
    is_shown: bool,
}

impl MultiFilter {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        Self {
            is_on: bytes.is(true),
            kind: bytes.int(0),
            toggles: bytes.is(false),
            is_shown: true,
        }
    }
}

impl Effect for MultiFilter {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if self.toggles && frame.is_beat {
            self.is_shown = !self.is_shown;
        }
        if !self.is_on || (self.toggles && !self.is_shown) {
            return;
        }
        let chrome = |pixel: u32| {
            let half = subtract(add(pixel, pixel), pixel);
            add(half, half)
        };
        let image = &mut frame.image[..];
        match self.kind {
            0 => blend::every(image, chrome),
            1 => blend::every(image, |pixel| chrome(chrome(pixel))),
            2 => blend::every(image, |pixel| chrome(chrome(chrome(pixel)))),
            3 => {
                for at in 0..image.len() {
                    if image[at] != 0 {
                        image[at] = WHITE;
                        if at >= frame.width {
                            image[at - frame.width] = WHITE;
                        }
                        if at % frame.width > 0 {
                            image[at - 1] = WHITE;
                        }
                    }
                }
            }
            _ => {}
        }
    }
}

/// Makes the darkest value black and the lightest one full.
pub(crate) struct Normalise {
    is_on: bool,
}

impl Normalise {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        Self {
            is_on: bytes.is(true),
        }
    }
}

impl Effect for Normalise {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if !self.is_on {
            return;
        }
        let image = &mut frame.image[..];
        let all = image.iter();
        let (dark, light) = all.fold((WHITE, 0), |(dark, light), pixel| {
            (min(dark, *pixel), max(light, *pixel))
        });
        let (dark, light) = (WHITE - dark, depth(light));
        let dark = 255 - depth(dark);
        if light <= dark || (dark == 0 && light == 255) {
            return;
        }
        let scale = (255 << 16) / (light - dark) + 1;
        blend::every(image, |pixel| {
            let part = |shift: u32| (((pixel >> shift & 0xFF) - dark) * scale) >> 16;
            colour_of(part(16), part(8), part(0))
        });
    }
}

/// Noise that only darkens.
pub(crate) struct Grain {
    is_on: bool,
    mix: Mix,
    most: u32,
    is_still: bool,
    noise: Vec<u16>,
}

impl Grain {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        Self {
            is_on: bytes.is(true),
            mix: Mix::of_switches(bytes.is(false), bytes.is(false)),
            most: bytes.int(100).clamp(0, 100) as u32 * 255 / 100,
            is_still: bytes.is(false),
            noise: Vec::new(),
        }
    }
}

impl Effect for Grain {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if !self.is_on {
            return;
        }
        let (most, mix) = (self.most, self.mix);
        let grain = |pixel: u32, noise: u32| {
            let part = if noise >> 8 < most { noise & 0xFF } else { 0 };
            let dark = multiply(pixel, part * GREY);
            mix.one(pixel, if pixel == 0 { 0 } else { dark })
        };
        if self.is_still {
            if self.noise.len() != frame.image.len() {
                self.noise.clear();
                for _ in 0..frame.image.len() {
                    let noise = frame.random.next();
                    let (above, part) = ((noise >> 4) % 100, (noise >> 16) % 255);
                    self.noise.push((above << 8 | part) as u16);
                }
            }
            for (pixel, noise) in frame.image.iter_mut().zip(&self.noise) {
                *pixel = grain(*pixel, u32::from(*noise));
            }
        } else {
            for pixel in frame.image.iter_mut() {
                *pixel = grain(*pixel, frame.random.next() >> 9 & 0xFFFF);
            }
        }
    }
}

/// A grid of bars in one colour.
pub(crate) struct Interleave {
    is_on: bool,
    size: (i32, i32),
    colour: u32,
    mix: Mix,
    is_on_beats: bool,
    beat_size: (i32, i32),
    slowness: i32,
    now: (f64, f64),
}

impl Interleave {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let is_on = bytes.is(true);
        let size = (bytes.int(1), bytes.int(1));
        Self {
            is_on,
            size,
            colour: bytes.colour(0),
            mix: Mix::of_switches(bytes.is(false), bytes.is(false)),
            is_on_beats: bytes.is(false),
            beat_size: (bytes.int(1), bytes.int(1)),
            slowness: bytes.int(4).clamp(0, 64),
            now: (f64::from(size.0), f64::from(size.1)),
        }
    }
}

impl Effect for Interleave {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if !self.is_on {
            return;
        }
        let keeps = (f64::from(self.slowness) + 448.0) / 512.0;
        let next = |now: f64, to: i32| now * keeps + f64::from(to) * (1.0 - keeps);
        self.now = (next(self.now.0, self.size.0), next(self.now.1, self.size.1));
        if frame.is_beat && self.is_on_beats {
            self.now = (f64::from(self.beat_size.0), f64::from(self.beat_size.1));
        }
        let (Ok(wide), Ok(high)) = (
            usize::try_from(self.now.0 as i32),
            usize::try_from(self.now.1 as i32),
        ) else {
            return;
        };
        let (width, height) = frame.size();
        // The first bar is shorter, so that the grid is in the middle.
        let first = if wide > 0 { wide - width % wide / 2 } else { 0 };
        let mut is_open = high == 0;
        let mut row_of_bar = if high > 0 { height % high / 2 } else { 0 };
        for row in frame.image.chunks_exact_mut(width) {
            if high > 0 {
                row_of_bar += 1;
                if row_of_bar >= high {
                    is_open = !is_open;
                    row_of_bar = 0;
                }
            }
            if !is_open {
                self.mix.colour(row, self.colour);
            } else if wide > 0 {
                let mut at = 0;
                let mut end = first.min(width);
                while at < width {
                    self.mix.colour(&mut row[at..end], self.colour);
                    at = end + wide;
                    end = (at + wide).min(width);
                }
            }
        }
    }
}

/// Eight tables of colours, one of which is used by how light a pixel is.
pub(crate) struct ColourMap {
    key: i32,
    mix: Mix,
    cycles: i32,
    skips_fast_beats: bool,
    speed: i32,
    maps: Vec<[u32; 256]>,
    from: usize,
    to: usize,
    step: i32,
}

impl ColourMap {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let (key, mix, cycles) = (bytes.int(0), bytes.int(0), bytes.int(0));
        let [share, _, keeps_beats, speed] = bytes.int(0).to_le_bytes();
        let mix = match mix {
            0 => Mix::Replace,
            1 => Mix::Add,
            2 => Mix::Max,
            3 => Mix::Min,
            4 => Mix::Average,
            5 => Mix::Subtract,
            6 => Mix::SubtractFrom,
            7 => Mix::Multiply,
            8 => Mix::Xor,
            _ => Mix::Adjust(u32::from(share)),
        };
        let mut heads = Vec::new();
        for _ in 0..8 {
            let (is_on, count) = (bytes.is(false), bytes.int(0));
            bytes.take(4 + 48);
            heads.push((is_on, count.clamp(0, 256)));
        }
        let mut maps = Vec::new();
        for (is_on, count) in heads {
            let mut colours = Vec::new();
            for _ in 0..count {
                if bytes.len() >= 12 {
                    colours.push((bytes.int(0).clamp(0, 255) as usize, bytes.colour(0)));
                    bytes.int(0);
                }
            }
            if is_on && !colours.is_empty() {
                colours.sort_by_key(|colour| colour.0);
                maps.push(baked(&colours));
            }
        }
        Self {
            key,
            mix,
            cycles,
            skips_fast_beats: keeps_beats == 0,
            speed: i32::from(speed),
            maps,
            from: 0,
            to: 0,
            step: 256,
        }
    }
}

/// All 256 colours of a table that has some of them.
fn baked(colours: &[(usize, u32)]) -> [u32; 256] {
    let mut map = [0; 256];
    for (at, colour) in map.iter_mut().enumerate() {
        let next = colours.iter().position(|(place, _)| *place > at);
        *colour = match next {
            Some(0) => colours[0].1,
            None => colours[colours.len() - 1].1,
            Some(next) => {
                let ((from, before), (to, after)) = (colours[next - 1], colours[next]);
                let share = (at - from) * 255 / (to - from);
                blend::adjust(after, before, share as u32)
            }
        };
        if let Some((_, exact)) = colours.iter().rev().find(|(place, _)| *place == at) {
            *colour = *exact;
        }
    }
    map
}

impl Effect for ColourMap {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        let count = self.maps.len();
        if count == 0 {
            return;
        }
        self.step = (self.step + self.speed.max(1)).min(256);
        if self.cycles == 0 {
            self.to = 0;
            self.from = 0;
        } else if frame.is_beat && (self.step == 256 || !self.skips_fast_beats) {
            self.from = self.to;
            self.step = 0;
            self.to = if self.cycles == 1 {
                frame.random.below(count as i32) as usize
            } else {
                (self.to + 1) % count
            };
        }
        let mut map = self.maps[self.to];
        if self.step < 256 && self.from != self.to {
            let share = self.step.min(255) as u32;
            for (to, from) in map.iter_mut().zip(self.maps[self.from].iter()) {
                *to = blend::adjust(*to, *from, share);
            }
        }
        let image = &mut frame.image[..];
        let mix = self.mix;
        let mapped = |pixel: u32, key: u32| mix.one(pixel, map[(key & 0xFF) as usize]);
        match self.key {
            0 => blend::every(image, |pixel| mapped(pixel, pixel >> 16)),
            1 => blend::every(image, |pixel| mapped(pixel, pixel >> 8)),
            2 => blend::every(image, |pixel| mapped(pixel, pixel)),
            4 => blend::every(image, |pixel| mapped(pixel, depth(pixel))),
            key => {
                let share = if key == 3 { 2 } else { 3 };
                blend::every(image, |pixel| {
                    let sum = (pixel & 0xFF) + (pixel >> 8 & 0xFF) + (pixel >> 16 & 0xFF);
                    mapped(pixel, (sum / share).min(255))
                });
            }
        }
    }
}
