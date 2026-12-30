//! Puts pictures together without a graphics card, on systems whose shell shows them itself. It gets
//! each finished one with [`Surface::read`], and blurs what is behind its own panels. Only presets of
//! `MilkDrop` are drawn by the graphics card, out of sight, and read back.

use std::cell::OnceCell;
use std::ffi::c_void;
use std::process::Command;
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
use std::time::{Duration, Instant};

use rise_core::visualiser::see_through;
use rise_eel::Sound;
use rise_milk::gl::Card;

use crate::easel::{Backdrop, Look};
pub(crate) use crate::shared::Shared;
use crate::tint::Tint;
use crate::{Panel, Picture, Size};

/// Nothing here fails, unlike on a graphics card.
pub(crate) type Result<T> = std::result::Result<T, String>;

/// How long the screen shows a picture.
const FRAME: Duration = Duration::from_micros(16_667);

/// The newest finished picture, which the shell and the thread that draws share.
#[derive(Debug, Clone)]
pub(crate) struct Surface(Arc<Mutex<Picture>>);

pub(crate) type Stage = Surface;

impl Surface {
    pub fn open() -> Result<Self> {
        Ok(Self(Arc::new(Mutex::new(Picture {
            width: 0,
            height: 0,
            pixels: Vec::new(),
        }))))
    }

    #[cfg(test)]
    pub fn for_tests() -> Self {
        Self::open().expect("a surface")
    }

    pub fn stage(&self) -> Stage {
        self.clone()
    }

    /// There is nothing that a page could show by itself.
    pub fn address(&self) -> *mut c_void {
        std::ptr::null_mut()
    }

    /// Shows what the page is to look like to `take`: rows of `0xAARRGGBB` from the top down, whose
    /// colours are already as dark as they are clear. The page is filled with them.
    pub fn read<T>(&self, take: impl FnOnce(&Picture) -> T) -> Option<T> {
        let picture = self.picture();
        (!picture.pixels.is_empty()).then(|| take(&picture))
    }

    fn picture(&self) -> MutexGuard<'_, Picture> {
        self.0.lock().unwrap_or_else(PoisonError::into_inner)
    }
}

/// A preset of `MilkDrop`, and what it is drawn on.
pub(crate) struct Milk {
    /// None on computers without OpenGL, which leave the page empty.
    renderer: Option<rise_milk::Renderer<Card>>,
    canvas: Option<rise_milk::Canvas<Card>>,
    pixels: Vec<u32>,
}

struct Sheet {
    size: (u32, u32),
    pixels: Vec<u32>,
}

pub(crate) struct Easel {
    stage: Stage,
    /// The last two pictures, the newest second.
    sheets: [Option<Sheet>; 2],
    tint: Option<Tint>,
    /// OpenGL, once a preset needed it. It stays, as it takes a moment to open.
    card: OnceCell<Option<Card>>,
    /// The finished picture, and its size.
    page: Vec<u32>,
    size: (u32, u32),
    /// How large the part of it is that fits the page.
    part: (u32, u32),
    shown: Instant,
}

impl Easel {
    pub fn new(stage: Stage) -> Self {
        Self {
            stage,
            sheets: [None, None],
            tint: None,
            card: OnceCell::new(),
            page: Vec::new(),
            size: (0, 0),
            part: (0, 0),
            shown: Instant::now(),
        }
    }

    #[allow(clippy::unused_self)]
    pub fn give_way(&self) {}

    pub fn set_tint(&mut self, tint: Option<Tint>) {
        self.tint = tint;
    }

    #[allow(clippy::unused_self, clippy::needless_pass_by_value)]
    pub fn set_panels(&mut self, _: Vec<Panel>) {}

    #[allow(clippy::unnecessary_wraps)]
    pub fn fit(&mut self, picture: (u32, u32), _: (u32, u32)) -> Result<()> {
        if self.size != picture {
            self.size = picture;
            self.part = picture;
            self.page = vec![0; picture.0 as usize * picture.1 as usize];
        }
        Ok(())
    }

    /// Unless all of the picture is to be seen, what is of another shape is cut off at the sides.
    pub fn place(&mut self, size: Size, is_whole: bool) {
        self.part = self.size;
        let (width, height) = (self.size.0 as f32, self.size.1 as f32);
        let scale = (size.width / width).max(size.height / height);
        if !is_whole && scale > 0.0 && scale.is_finite() {
            let fits = |length: f32, most: u32| ((length / scale).round() as u32).clamp(1, most);
            self.part = (
                fits(size.width, self.size.0),
                fits(size.height, self.size.1),
            );
        }
    }

    pub fn has(&self, size: (u32, u32)) -> bool {
        self.sheets[1]
            .as_ref()
            .is_some_and(|sheet| sheet.size == size)
    }

    pub fn forget(&mut self) {
        self.sheets = [None, None];
    }

    /// Has these pixels be the newest picture. The one before is kept if it `turns_into` this one.
    #[allow(clippy::unnecessary_wraps)]
    pub fn put(&mut self, size: (u32, u32), pixels: &[u32], turns_into: bool) -> Result<()> {
        if turns_into {
            self.sheets.swap(0, 1);
        }
        let empty = || Sheet {
            size,
            pixels: Vec::new(),
        };
        let sheet = self.sheets[1].get_or_insert_with(empty);
        sheet.size = size;
        pixels.clone_into(&mut sheet.pixels);
        Ok(())
    }

    pub fn milk(&self, preset: rise_milk::Preset) -> Result<Milk> {
        let card = self.card.get_or_init(|| Card::open().ok()).as_ref();
        let mut renderer = card.map(rise_milk::Renderer::<Card>::new).transpose()?;
        if let Some(renderer) = &mut renderer {
            renderer.load(preset);
        }
        Ok(Milk {
            renderer,
            canvas: None,
            pixels: Vec::new(),
        })
    }

    /// Draws so many pictures of a preset, each `seconds` after the one before.
    #[allow(clippy::too_many_arguments)]
    pub fn draw_milk(
        &mut self,
        milk: &mut Milk,
        size: (u32, u32),
        adjust: rise_milk::Adjust,
        is_new: bool,
        steps: u32,
        sound: &Sound,
        seconds: f32,
    ) -> Result<()> {
        let card = self.card.get().cloned().flatten();
        let (Some(card), Some(renderer)) = (card, &mut milk.renderer) else {
            self.forget();
            return self.clear(false);
        };
        let (width, height) = size;
        if width == 0 || height == 0 {
            return Ok(());
        }
        let canvas = match milk.canvas.take() {
            Some(canvas) if canvas.size() == [width, height] => canvas,
            _ => card.canvas([width, height])?,
        };
        let canvas = milk.canvas.insert(canvas);
        if is_new {
            renderer.warm_up(canvas.target(), width, height)?;
        }
        renderer.adjust(adjust);
        // Both have something on them before they are shown.
        let is_empty = !self.has(size) || self.sheets[0].is_none();
        let steps = steps.max(if is_empty { 2 } else { 0 });
        for step in 0..steps {
            renderer.draw(sound, seconds, canvas.target(), width, height)?;
            // Only the last two are shown, and reading them takes a moment.
            if step + 2 >= steps {
                card.read(canvas, &mut milk.pixels);
                self.put(size, &milk.pixels, true)?;
            }
        }
        Ok(())
    }

    #[allow(clippy::unnecessary_wraps)]
    pub fn draw(&mut self, look: &Look) -> Result<()> {
        let [before, Some(now)] = &self.sheets else {
            return Ok(());
        };
        if now.size != self.size {
            return Ok(());
        }
        let before = before.as_ref().filter(|before| before.size == now.size);
        let before = before.unwrap_or(now);
        let tint = self.tint.as_ref().filter(|_| look.is_tinted);
        let part = (look.part.clamp(0.0, 1.0) * 256.0).round() as u32;
        let light = (look.brightness.clamp(0.0, 1.0) * 256.0).round() as u32;
        let width = self.size.0 as usize;
        let rows = self.size.1 as usize;
        for (n, row) in self.page.chunks_exact_mut(width).enumerate() {
            let from = if look.is_upside_down { rows - 1 - n } else { n } * width;
            let pairs = before.pixels[from..from + width]
                .iter()
                .zip(&now.pixels[from..from + width]);
            for (pixel, (one, other)) in row.iter_mut().zip(pairs) {
                *pixel = between(*one, *other, part);
            }
            if look.backdrop != Backdrop::Own {
                if let Some(tint) = tint {
                    row.iter_mut().for_each(|pixel| *pixel = tint.apply(*pixel));
                }
            }
            match look.backdrop {
                Backdrop::ByBrightness => {
                    row.iter_mut()
                        .for_each(|pixel| *pixel = between(0, see_through(*pixel), light));
                }
                Backdrop::Own if light < 256 => {
                    row.iter_mut()
                        .for_each(|pixel| *pixel = between(0, *pixel, light));
                }
                Backdrop::Own => {}
                Backdrop::Black => {
                    row.iter_mut()
                        .for_each(|pixel| *pixel = between(0, *pixel, light) | 0xFF00_0000);
                }
            }
        }
        Ok(())
    }

    /// Leaves nothing in the picture.
    #[allow(clippy::unnecessary_wraps)]
    pub fn clear(&mut self, is_transparent: bool) -> Result<()> {
        if self.page.is_empty() {
            self.size = (1, 1);
            self.part = self.size;
            self.page = vec![0];
        }
        self.page.fill(if is_transparent { 0 } else { 0xFF00_0000 });
        Ok(())
    }

    #[allow(clippy::unnecessary_wraps, clippy::unused_self)]
    pub fn draw_panels(&mut self, _: Size, _: bool) -> Result<()> {
        Ok(())
    }

    /// Gives the shell the page, and waits for as long as a screen would show it.
    #[allow(clippy::unnecessary_wraps)]
    pub fn show(&mut self, interval: u32) -> Result<()> {
        let (width, height) = self.part;
        let left = (self.size.0 - width) as usize / 2;
        let top = (self.size.1 - height) as usize / 2;
        {
            let mut picture = self.stage.picture();
            picture.width = width;
            picture.height = height;
            picture.pixels.clear();
            let rows = self.page.chunks_exact(self.size.0.max(1) as usize);
            for row in rows.skip(top).take(height as usize) {
                let row = &row[left..left + width as usize];
                picture.pixels.extend_from_slice(row);
            }
        }
        std::thread::sleep((FRAME * interval).saturating_sub(self.shown.elapsed()));
        self.shown = Instant::now();
        Ok(())
    }

    /// The finished picture.
    #[allow(clippy::unnecessary_wraps)]
    pub fn page(&self) -> Result<Picture> {
        Ok(Picture {
            width: self.size.0,
            height: self.size.1,
            pixels: self.page.clone(),
        })
    }
}

/// How one pixel looks on its way to another, of 256 parts.
fn between(one: u32, other: u32, part: u32) -> u32 {
    const HALF: u32 = 0x0080_0080;
    const PAIR: u32 = 0x00FF_00FF;
    let mixed = |one: u32, other: u32| ((one * (256 - part) + other * part + HALF) >> 8) & PAIR;
    mixed(one & PAIR, other & PAIR) | mixed(one >> 8 & PAIR, other >> 8 & PAIR) << 8
}

pub(crate) fn leave_out_window(command: &mut Command) -> &mut Command {
    command
}
