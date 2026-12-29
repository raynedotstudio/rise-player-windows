//! Draws Winamp AVS presets.
//!
//! A preset is a list of effects that all draw on the same image, and that image is there again in
//! the next frame. The effects do the same sums as those of AVS, so that the trails, colours and
//! movements of a preset are the same as they were in Winamp.

mod blend;
mod bytes;
mod code;
mod effects;
mod frame;
mod line;
mod list;
mod sound;

use std::fmt;

use rise_eel::{Shared, Sound};

use crate::bytes::Bytes;
use crate::effects::Effect;
use crate::frame::{resize, Buffers, Delays, Frame, Pen, Random};
use crate::list::List;
use crate::sound::{Beats, Heard};

/// All presets begin with this, then a digit for the version and a byte that ends the text.
const BEGINNING: &[u8] = b"Nullsoft AVS Preset 0.";

/// Effects may count on so many pixels each way. Of a smaller image only a part is given.
const LEAST: usize = 16;

/// More pixels each way do not fit in the numbers that the effects work with.
const MOST: usize = 8192;

/// A preset that is being drawn.
pub struct Avs {
    list: List,
    shared: Shared,
    heard: Heard,
    beats: Beats,
    random: Random,
    buffers: Buffers,
    delays: Delays,
    image: Vec<u32>,
    spare: Vec<u32>,
    /// Only used when the image that is asked for is smaller than the one that is drawn.
    part: Vec<u32>,
    size: (usize, usize),
}

impl fmt::Debug for Avs {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        let mut debug = formatter.debug_struct("Avs");
        debug.field("size", &self.size).finish_non_exhaustive()
    }
}

impl Avs {
    /// None when it is not an AVS preset.
    pub fn read(file: &[u8]) -> Option<Self> {
        let rest = file.strip_prefix(BEGINNING)?;
        let (version, rest) = rest.split_first_chunk::<2>()?;
        if !matches!(version, [b'1' | b'2', 0x1A]) {
            return None;
        }
        let mut shared = Shared::default();
        shared.whole_random = true;
        Some(Self {
            list: List::read(Bytes(rest)),
            shared,
            heard: Heard::default(),
            beats: Beats::default(),
            random: Random::new(),
            buffers: Buffers::default(),
            delays: Delays::default(),
            image: Vec::new(),
            spare: Vec::new(),
            part: Vec::new(),
            size: (0, 0),
        })
    }

    /// Draws the next frame and gives its pixels, 0x00RRGGBB, `width * height` of them. `seconds`
    /// is the time since the preset began.
    ///
    /// The speeds in presets are for each frame, so this is to be called 30 to 60 times a second.
    pub fn draw(&mut self, sound: &Sound, seconds: f64, width: usize, height: usize) -> &[u32] {
        if width == 0 || height == 0 {
            return &[];
        }
        let size = (width.clamp(LEAST, MOST), height.clamp(LEAST, MOST));
        resize(&mut self.image, self.size, size);
        self.spare.resize(size.0 * size.1, 0);
        self.size = size;
        self.heard.hear(sound, &mut self.shared);
        self.shared.time = seconds;
        let is_beat = self.beats.is_beat(&self.heard);
        self.delays.next_frame(is_beat);
        self.list.draw(&mut Frame {
            image: &mut self.image,
            spare: &mut self.spare,
            width: size.0,
            height: size.1,
            heard: &self.heard,
            shared: &mut self.shared,
            buffers: &mut self.buffers,
            delays: &mut self.delays,
            random: &mut self.random,
            pen: Pen::default(),
            is_beat,
            seconds,
            pixels_left: size.0 * size.1 * 100,
        });
        if size == (width, height) {
            return &self.image;
        }
        self.part.clear();
        self.part.resize(width * height, 0);
        for (to, from) in self
            .part
            .chunks_exact_mut(width)
            .zip(self.image.chunks_exact(size.0))
        {
            let count = width.min(size.0);
            to[..count].copy_from_slice(&from[..count]);
        }
        &self.part
    }
}

#[cfg(test)]
mod tests;
