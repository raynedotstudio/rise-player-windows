//! The preset the user imported, of `MilkDrop` or Winamp AVS.

use std::path::Path;

use super::avs::Avs;
use super::canvas::Canvas;
use super::milk::Milk;
use super::Sound;

#[derive(Debug)]
enum Preset {
    Milk(Box<Milk>),
    Avs(Avs),
}

impl Preset {
    /// Reads a preset. Without a file that can be read, it is the plain look of `MilkDrop`.
    fn load(path: &str) -> Self {
        let file = std::fs::read(path).unwrap_or_default();
        let extension = Path::new(path).extension();
        let is_avs = extension.is_some_and(|e| e.eq_ignore_ascii_case("avs"));
        if is_avs && !file.is_empty() {
            Self::Avs(Avs::read(&file))
        } else if is_avs {
            Self::Milk(Box::new(Milk::read("")))
        } else {
            Self::Milk(Box::new(Milk::read(&String::from_utf8_lossy(&file))))
        }
    }
}

#[derive(Debug, Default)]
pub(super) struct Presets {
    path: String,
    /// Read when it is first drawn.
    preset: Option<Preset>,
}

impl Presets {
    pub fn choose(&mut self, path: &str) {
        if self.path.to_lowercase() != path.to_lowercase() {
            path.clone_into(&mut self.path);
            self.preset = None;
        }
    }

    pub fn reload(&mut self) {
        self.preset = None;
    }

    pub fn draw(&mut self, canvas: &mut Canvas, sound: &Sound<'_>) {
        let path = &self.path;
        let preset = self.preset.get_or_insert_with(|| {
            canvas.clear();
            Preset::load(path)
        });
        match preset {
            Preset::Milk(milk) => milk.draw(canvas, sound),
            Preset::Avs(avs) => avs.draw(canvas, sound),
        }
    }
}
