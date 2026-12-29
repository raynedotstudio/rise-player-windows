//! Effects that keep images for later, and those that change what comes after them.

use crate::blend::{Mix, WHITE};
use crate::bytes::Bytes;
use crate::effects::Effect;
use crate::frame::{Delay, Frame, Pen};

/// Puts the image in one of the shared images, or gets it from there.
pub(crate) struct BufferSave {
    way: i32,
    which: usize,
    mix: Mix,
    is_second: bool,
}

impl BufferSave {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let way = bytes.int(0);
        let which = bytes.int(0).clamp(0, 7) as usize;
        let mix = bytes.int(0);
        let share = bytes.int(128).clamp(0, 255) as u32;
        Self {
            way,
            which,
            mix: match mix {
                1 => Mix::Average,
                2 => Mix::Add,
                3 => Mix::EveryOtherPixel,
                4 => Mix::Subtract,
                5 => Mix::EveryOtherLine,
                6 => Mix::Xor,
                7 => Mix::Max,
                8 => Mix::Min,
                9 => Mix::SubtractFrom,
                10 => Mix::Multiply,
                11 => Mix::Adjust(share),
                _ => Mix::Replace,
            },
            is_second: false,
        }
    }
}

impl Effect for BufferSave {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        let saves = match self.way {
            0 => true,
            1 => false,
            way => (way & 1 == 0) != self.is_second,
        };
        let size = frame.size();
        if self.way != 1 {
            frame.buffers.make(self.which, size);
        }
        self.is_second = !self.is_second;
        if saves {
            let kept = frame.buffers.make(self.which, size);
            self.mix.image(kept, frame.image, size.0);
        } else if let Some(kept) = frame.buffers.get(self.which, size) {
            self.mix.image(frame.image, kept, size.0);
        }
    }
}

/// Shows what was there some frames or beats ago.
pub(crate) struct VideoDelay {
    is_on: bool,
    is_in_beats: bool,
    count: usize,
    frames: usize,
    since_beat: usize,
    delay: Delay,
}

impl VideoDelay {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let is_on = bytes.int(1) == 1;
        let is_in_beats = bytes.int(0) == 1;
        let most = if is_in_beats { 16 } else { 200 };
        let count = bytes.int(10).clamp(0, most) as usize;
        Self {
            is_on,
            is_in_beats,
            count,
            frames: if is_in_beats { 0 } else { count },
            since_beat: 0,
            delay: Delay::default(),
        }
    }
}

impl Effect for VideoDelay {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if self.is_in_beats {
            if frame.is_beat {
                self.frames = (self.since_beat * self.count).min(400);
                self.since_beat = 0;
            }
            self.since_beat += 1;
        }
        if self.is_on && self.frames > 0 {
            self.delay.exchange(self.frames, frame.image);
        }
    }
}

/// Writes to or reads from one of six delays that all of these share.
pub(crate) struct MultiDelay {
    mode: i32,
    which: usize,
    /// Whether each delay counts in beats, and its frames otherwise.
    delays: Option<[(bool, usize); 6]>,
}

impl MultiDelay {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let mode = bytes.int(0);
        let which = bytes.int(0).clamp(0, 5) as usize;
        let delays = [(); 6].map(|()| (bytes.int(0) == 1, bytes.int(0).clamp(0, 400) as usize));
        Self {
            mode,
            which,
            delays: Some(delays),
        }
    }
}

impl Effect for MultiDelay {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        // The settings of the last one that was read are those of all.
        if let Some(delays) = self.delays.take() {
            for (delay, (on_beats, frames)) in frame.delays.all.iter_mut().zip(delays) {
                delay.on_beats = on_beats;
                delay.frames = frames;
            }
            frame.delays.is_used = true;
        }
        match self.mode {
            1 => frame.delays.write(self.which, frame.image),
            2 => frame.delays.read(self.which, frame.image),
            _ => {}
        }
    }
}

/// Changes the beats for the effects after it.
pub(crate) struct CustomBeats {
    is_on: bool,
    is_timed: bool,
    skips: bool,
    is_inverted: bool,
    seconds: f64,
    skip_count: i32,
    first_beats: i32,
    last: f64,
    skipped: i32,
    heard: i32,
}

impl CustomBeats {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        Self {
            is_on: bytes.is(true),
            is_timed: bytes.is(true),
            skips: bytes.is(false),
            is_inverted: bytes.is(false),
            seconds: f64::from(bytes.int(500)) / 1000.0,
            skip_count: bytes.int(1),
            first_beats: bytes.int(0),
            last: 0.0,
            skipped: 0,
            heard: 0,
        }
    }

    fn is_beat(&mut self, is_beat: bool, seconds: f64) -> bool {
        self.heard = self.heard.saturating_add(i32::from(is_beat));
        if self.first_beats != 0 && self.heard <= self.first_beats {
            false
        } else if self.is_timed {
            // Time can go back when a song begins again.
            let is_next = seconds > self.last + self.seconds || seconds < self.last;
            if is_next {
                self.last = seconds;
            }
            is_next
        } else if self.skips {
            self.skipped += i32::from(is_beat);
            let is_next = is_beat && self.skipped > self.skip_count;
            if is_next {
                self.skipped = 0;
            }
            is_next
        } else {
            is_beat != self.is_inverted
        }
    }
}

impl Effect for CustomBeats {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if self.is_on {
            frame.is_beat = self.is_beat(frame.is_beat, frame.seconds);
        }
    }
}

/// Sets how lines and dots are drawn after it.
pub(crate) struct RenderMode {
    pen: Option<Pen>,
}

impl RenderMode {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        let bits = bytes.next().map_or(0x8001_0000, |bits| bits as u32);
        let mix = match bits & 0xFF {
            1 => Mix::Add,
            2 => Mix::Max,
            3 => Mix::Average,
            4 => Mix::Subtract,
            5 => Mix::SubtractFrom,
            6 => Mix::Multiply,
            7 => Mix::Adjust(bits >> 8 & 0xFF),
            8 => Mix::Xor,
            9 => Mix::Min,
            _ => Mix::Replace,
        };
        let pen = Pen {
            mix,
            width: (bits >> 16 & 0xFF) as i32,
        };
        Self {
            pen: (bits & 0x8000_0000 != 0).then_some(pen),
        }
    }
}

impl Effect for RenderMode {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if let Some(pen) = self.pen {
            frame.pen = pen;
        }
    }
}

/// A frame around the image.
pub(crate) struct Borders {
    is_on: bool,
    colour: u32,
    percent: usize,
}

impl Borders {
    pub fn read(mut bytes: Bytes<'_>) -> Self {
        Self {
            is_on: bytes.is(false),
            colour: bytes.colour(0) & WHITE,
            percent: bytes.int(1).clamp(0, 50) as usize,
        }
    }
}

impl Effect for Borders {
    fn draw(&mut self, frame: &mut Frame<'_>) {
        if !self.is_on {
            return;
        }
        let (width, height) = frame.size();
        let high = (height * self.percent / 100).max(1);
        let wide = (width * self.percent / 100).max(1);
        for (y, row) in frame.image.chunks_exact_mut(width).enumerate() {
            if y < high || y >= height - high {
                row.fill(self.colour);
            } else {
                row[..wide].fill(self.colour);
                row[width - wide..].fill(self.colour);
            }
        }
    }
}
