//! What is drawn, and when, on any system. The easel it is drawn on is the system's.

use std::mem::take;
use std::path::Path;
use std::sync::atomic::Ordering;
use std::sync::PoisonError;
use std::time::{Duration, Instant};

use rise_avs::Avs;
use rise_core::visualiser::{Visualiser, BANDS, CUSTOM, HEIGHT, WIDTH};

use crate::easel::{Backdrop, Look};
use crate::listen::Listener;
use crate::magnetosphere::{self, Magnetosphere, Wanted};
use crate::sys::{Easel, Milk, Result, Stage, Surface};
use crate::tint::Tint;
use crate::{Changes, Desk, Picture, Size, Subject, Tweaks};

/// How many seconds it takes to fade away once nothing plays, while the picture calms down.
const FADES_OUT: f32 = 1.5;
/// The same for how long it takes to come back.
const FADES_IN: f32 = 0.4;
/// A window that is being resized has another size each frame. The canvas waits for the last.
const SIZE_SETTLES: Duration = Duration::from_millis(200);
/// Presets of AVS move by the pixel, and were made for about this many.
const AVS_WIDTH: f32 = 640.0;
/// The most pixels that `MilkDrop` draws. More could hardly be told apart in what always moves.
const MILK_PIXELS: f32 = 1280.0 * 720.0;
/// The most pixels of a page with panels. Their edges are drawn along with the picture.
const PAGE_PIXELS: f32 = 1920.0 * 1080.0;
/// How much larger each picture can be made than the one before.
const MOST_ZOOM: f32 = 0.05;
/// How far each picture can be turned, in radians.
const MOST_TURN: f32 = 0.05;
/// Presets and effects change with every picture, and were made for about so many a second.
const STEPS_PER_SECOND: f32 = 30.0;
/// Some screens do not say when they are ready for the next picture.
const SHORTEST_FRAME: Duration = Duration::from_millis(11);
/// How strongly presets of `MilkDrop` follow the sound, next to `MilkDrop` itself.
const MILK_SENSITIVITY: f32 = 0.7;
/// Faster screens show each picture twice.
const FAST_SCREEN: Duration = Duration::from_micros(11_000);
/// How large the pictures of the visualiser's own effects are.
const EFFECT: (u32, u32) = (WIDTH as u32, HEIGHT as u32);

/// The imported preset, ready to be drawn.
enum Preset {
    Avs(Box<Avs>),
    Milk(Box<Milk>),
    /// None once it could not be started or has stopped, until it is chosen again.
    Magnetosphere(Option<Magnetosphere>),
}

struct Performer {
    easel: Easel,
    listener: Listener,
    effects: Visualiser,
    /// The newest picture of the visualiser's own effects. Those before it are on the easel.
    pixels: Vec<u32>,
    effect: String,
    is_transparent: bool,
    is_playing: bool,
    is_shown: bool,
    /// How much of the picture is seen, from 0 to 1.
    light: f32,
    /// Something changed that has to be seen, even when nothing plays.
    is_due: bool,
    size: Size,
    sized: Instant,
    /// The same once it has settled, which is what pictures are made for.
    canvas_size: Size,
    preset_file: String,
    preset: Option<Preset>,
    tweaks: Tweaks,
    /// The colours the listener chose, and whether they are to be used.
    palette: Vec<u32>,
    uses_palette: bool,
    /// How far the picture before has turned into the newest, from 0 to 1.
    steps: f32,
    /// How long the preset has been shown, at its speed.
    preset_seconds: f64,
    song: String,
    songs: u32,
    drawn: Instant,
    pace: Pace,
}

/// Follows how often the screen shows a picture.
struct Pace {
    frames: u32,
    began: Instant,
    interval: u32,
}

impl Pace {
    fn new() -> Self {
        Self {
            frames: 0,
            began: Instant::now(),
            interval: 1,
        }
    }

    fn shown(&mut self) {
        const MEASURED: u32 = 60;
        self.frames += 1;
        if self.frames == MEASURED {
            let each = self.began.elapsed() / MEASURED / self.interval;
            self.interval = if each < FAST_SCREEN { 2 } else { 1 };
            *self = Self {
                interval: self.interval,
                ..Self::new()
            };
        }
    }
}

pub(crate) fn perform(stage: Stage, desk: &Desk) {
    let mut performer = Performer::new(stage);
    let mut is_broken = false;
    loop {
        let (changes, size) = {
            let mut orders = desk.orders();
            while !orders.is_over
                && orders.changes.is_empty()
                && orders.size.is_none()
                && (is_broken || performer.rests())
            {
                // The sound is let go of while nobody looks.
                performer.listener.listen(false);
                orders = desk
                    .has_orders
                    .wait(orders)
                    .unwrap_or_else(PoisonError::into_inner);
            }
            if orders.is_over {
                return;
            }
            (take(&mut orders.changes), orders.size.take())
        };
        for change in changes {
            performer.change(change);
        }
        if let Some(size) = size.filter(|size| *size != performer.size) {
            performer.size = size;
            performer.sized = Instant::now();
            performer.is_due = true;
            performer.easel.place(size, performer.is_whole());
        }
        if is_broken || performer.rests() {
            continue;
        }
        // The graphics card can be taken away. What was drawn last then stays.
        is_broken = performer.show_next().is_err();
        desk.frames.fetch_add(1, Ordering::Relaxed);
    }
}

impl Performer {
    fn new(stage: Stage) -> Self {
        let now = Instant::now();
        Self {
            easel: Easel::new(stage),
            listener: Listener::new(),
            effects: Visualiser::default(),
            pixels: Vec::new(),
            effect: String::new(),
            is_transparent: false,
            is_playing: false,
            is_shown: false,
            light: 0.0,
            is_due: true,
            size: Size::default(),
            sized: now,
            canvas_size: Size::default(),
            preset_file: String::new(),
            preset: None,
            tweaks: Tweaks::default(),
            palette: Vec::new(),
            uses_palette: false,
            steps: 0.0,
            preset_seconds: 0.0,
            song: String::new(),
            songs: 0,
            drawn: now,
            pace: Pace::new(),
        }
    }

    fn rests(&self) -> bool {
        !self.is_shown
            || !rise_core::visualiser::is_drawn(&self.effect)
            || self.size.width < 1.0
            || self.size.height < 1.0
            || !self.is_playing && self.light <= 0.0 && !self.is_due
    }

    /// Whether the whole picture is on the page, whatever shape that has. What is not so is cut off
    /// at the sides.
    fn is_whole(&self) -> bool {
        self.effect == CUSTOM
    }

    fn change(&mut self, changes: Changes) {
        self.is_due = true;
        if let Some(is_transparent) = changes.transparent_background {
            self.is_transparent = is_transparent;
            self.effects.set_transparent(is_transparent);
        }
        let has_other_colours = changes.use_palette.is_some() || changes.palette.is_some();
        if let Some(use_palette) = changes.use_palette {
            self.uses_palette = use_palette;
            self.effects.use_palette(use_palette);
        }
        if let Some(palette) = changes.palette {
            self.palette.clone_from(&palette);
            self.effects.set_palette(palette);
        }
        if has_other_colours {
            let palette: &[u32] = if self.uses_palette {
                &self.palette
            } else {
                &[]
            };
            self.easel.set_tint(Tint::new(palette));
        }
        if let Some(preset) = changes.preset {
            if !preset.eq_ignore_ascii_case(&self.preset_file) {
                self.preset_file = preset;
                self.forget_preset();
            }
        }
        if changes.reload {
            self.forget_preset();
        }
        if let Some(effect) = changes.effect {
            if effect != CUSTOM || effect != self.effect {
                self.forget_preset();
            }
            self.effect = effect;
        }
        if let Some(song) = changes.song {
            if song != self.song {
                self.song = song;
                self.songs = self.songs.wrapping_add(1);
            }
        }
        if let Some(tweaks) = changes.tweaks {
            self.tweaks = tweaks;
            self.listener.sensitivity = tweaks.sensitivity / 100.0;
        }
        if let Some(panels) = changes.panels {
            self.easel.set_panels(panels);
        }
        if let Some(is_playing) = changes.is_playing {
            self.is_playing = is_playing;
        }
        if let Some(is_shown) = changes.is_shown {
            if is_shown != self.is_shown {
                self.pace = Pace::new();
            }
            self.is_shown = is_shown;
        }
    }

    fn forget_preset(&mut self) {
        self.preset = None;
        self.easel.forget();
    }

    fn show_next(&mut self) -> Result<()> {
        self.listener.listen(true);
        self.listener.follow();
        let since_last = self.drawn.elapsed().as_secs_f32().min(0.1);
        self.drawn = Instant::now();
        self.draw_frame(since_last)?;
        self.easel.show(self.pace.interval)?;
        self.pace.shown();
        std::thread::sleep(SHORTEST_FRAME.saturating_sub(self.drawn.elapsed()));
        Ok(())
    }

    fn draw_frame(&mut self, since_last: f32) -> Result<()> {
        self.draw_picture(since_last)?;
        self.easel.draw_panels(self.size, self.is_whole())
    }

    fn draw_picture(&mut self, since_last: f32) -> Result<()> {
        self.is_due = false;
        self.light = if self.is_playing {
            (self.light + since_last / FADES_IN).min(1.0)
        } else {
            (self.light - since_last / FADES_OUT).max(0.0)
        };
        if self.light <= 0.0 {
            // Without starting what would draw on it.
            self.easel.clear(self.is_transparent)
        } else if self.effect == CUSTOM {
            self.draw_preset(since_last)
        } else {
            self.draw_effect(since_last)
        }
    }

    fn draw_effect(&mut self, since_last: f32) -> Result<()> {
        self.settle_size();
        self.fit(EFFECT)?;
        let is_new = !self.easel.has(EFFECT);
        let steps = self.steps(since_last, is_new);
        self.pixels.resize(WIDTH * HEIGHT, 0);
        for step in 0..steps {
            let bands: &[f32; BANDS] = &self.listener.heard.bands;
            self.effects.draw(&self.effect, bands, &mut self.pixels);
            if is_seen(step, steps) {
                self.easel.put(EFFECT, &self.pixels, true)?;
            }
        }
        self.easel.draw(&Look {
            backdrop: if self.is_transparent {
                Backdrop::Own
            } else {
                Backdrop::Black
            },
            is_tinted: false,
            ..self.look()
        })
    }

    /// How bright the picture is. It starts and ends gently.
    fn brightness(&self) -> f32 {
        let light = self.light * self.light * (3.0 - 2.0 * self.light);
        light * (self.tweaks.brightness / 100.0).clamp(0.0, 1.0)
    }

    /// How a preset is shown now. One picture turns into the next, so that they move smoothly.
    fn look(&self) -> Look {
        Look {
            part: self.steps,
            brightness: self.brightness(),
            backdrop: if self.is_transparent {
                Backdrop::ByBrightness
            } else {
                Backdrop::Black
            },
            is_tinted: true,
            is_upside_down: false,
        }
    }

    /// How many pictures are due of what moves by the picture. A new one needs one at once.
    fn steps(&mut self, since_last: f32, is_new: bool) -> u32 {
        const MOST: f32 = 4.0;
        let speed = (self.tweaks.speed / 100.0).clamp(0.0, MOST);
        self.steps = (self.steps + since_last * STEPS_PER_SECOND * speed).min(MOST);
        let steps = self.steps.floor();
        self.steps -= steps;
        (steps as u32).max(u32::from(is_new))
    }

    fn draw_preset(&mut self, since_last: f32) -> Result<()> {
        let is_new = self.preset.is_none();
        if is_new {
            self.preset = Some(self.read_preset()?);
            self.preset_seconds = 0.0;
        }
        let is_avs = matches!(self.preset, Some(Preset::Avs(_)));
        self.settle_size();
        let size = preset_size(self.canvas_size, is_avs, self.tweaks.detail / 100.0);
        let steps = self.steps(since_last, is_new || is_avs && !self.easel.has(size));
        self.fit(size)?;
        let mut look = self.look();
        let sound = &self.listener.heard.sound;
        let easel = &mut self.easel;
        match &mut self.preset {
            Some(Preset::Magnetosphere(running)) => {
                let wanted = Wanted {
                    size,
                    song: self.songs,
                    style: self.tweaks.style,
                };
                let mut is_put = Ok(());
                let put = |pixels: &[u32], is_upside_down| {
                    look.is_upside_down = is_upside_down;
                    is_put = easel.put(size, pixels, false);
                };
                let is_drawn = running
                    .as_mut()
                    .is_some_and(|running| running.draw(wanted, sound, put).is_ok());
                is_put?;
                if !is_drawn {
                    *running = None;
                    return easel.clear(self.is_transparent);
                }
                // Each is a new one.
                look.part = 1.0;
            }
            Some(Preset::Avs(avs)) => {
                for step in 0..steps {
                    self.preset_seconds += f64::from(1.0 / STEPS_PER_SECOND);
                    let (width, height) = (size.0 as usize, size.1 as usize);
                    let drawn = avs.draw(sound, self.preset_seconds, width, height);
                    if is_seen(step, steps) {
                        easel.put(size, drawn, true)?;
                    }
                }
            }
            Some(Preset::Milk(milk)) => {
                let adjust = rise_milk::Adjust {
                    sensitivity: self.tweaks.sensitivity / 100.0 * MILK_SENSITIVITY,
                    zoom: 1.0 + self.tweaks.zoom / 100.0 * MOST_ZOOM,
                    turn: self.tweaks.turn / 100.0 * MOST_TURN,
                    warp: self.tweaks.warp / 100.0,
                };
                let seconds = 1.0 / STEPS_PER_SECOND;
                easel.draw_milk(milk, size, adjust, is_new, steps, sound, seconds)?;
            }
            None => return Ok(()),
        }
        easel.draw(&look)
    }

    /// Without a file that can be read, it is the plain look of `MilkDrop`.
    fn read_preset(&self) -> Result<Preset> {
        let path = Path::new(&self.preset_file);
        if magnetosphere::is_component(path) {
            return Ok(Preset::Magnetosphere(Magnetosphere::start(path).ok()));
        }
        let file = std::fs::read(path).unwrap_or_default();
        if let Some(avs) = Avs::read(&file) {
            return Ok(Preset::Avs(Box::new(avs)));
        }
        let preset = rise_milk::Preset::read(&String::from_utf8_lossy(&file));
        Ok(Preset::Milk(Box::new(self.easel.milk(preset)?)))
    }

    fn settle_size(&mut self) {
        if self.sized.elapsed() >= SIZE_SETTLES || self.canvas_size == Size::default() {
            self.canvas_size = self.size;
        }
    }

    /// Has the easel ready for pictures of this size.
    fn fit(&mut self, picture: (u32, u32)) -> Result<()> {
        self.easel.fit(picture, page_size(self.canvas_size))?;
        self.easel.place(self.size, self.is_whole());
        Ok(())
    }
}

/// Whether anything of a picture is seen when so many are due at once: only the last two are.
fn is_seen(step: u32, steps: u32) -> bool {
    step + 2 >= steps
}

/// How large a preset is drawn, for a page of this size.
fn preset_size(size: Size, is_avs: bool, detail: f32) -> (u32, u32) {
    let shape = (size.height / size.width).clamp(0.25, 2.0);
    let (width, height) = if is_avs {
        let width = AVS_WIDTH * detail.clamp(0.25, 2.0);
        (width, width * shape)
    } else {
        let scale = size.scale.max(0.5);
        let (width, height) = (size.width * scale, size.height * scale);
        let less = (MILK_PIXELS / (width * height)).sqrt().min(1.0);
        (width * less, height * less)
    };
    // Whole blocks of pixels, which the graphics card copies faster.
    let whole = |length: f32| ((length / 8.0).round() as u32 * 8).max(64);
    (whole(width), whole(height))
}

/// How large a page of this size is drawn while there are panels on it.
fn page_size(size: Size) -> (u32, u32) {
    let scale = size.scale.max(0.5);
    let (width, height) = (size.width * scale, size.height * scale);
    let less = (PAGE_PIXELS / (width * height)).sqrt().min(1.0);
    let whole = |length: f32| ((length * less).round() as u32).max(64);
    (whole(width), whole(height))
}

/// Draws a while without a page, until there is something to see.
pub(crate) fn picture(subject: &Subject) -> std::result::Result<Picture, String> {
    const FRAME: f32 = 1.0 / STEPS_PER_SECOND;
    /// Just after a beat. The later ones are for what takes its time.
    const TRIED: [u32; 5] = [18, 33, 63, 93, 138];
    const LONGEST: Duration = Duration::from_secs(2);
    let surface = Surface::open()?;
    let mut performer = Performer::new(surface.stage());
    // What the listener does and sees meanwhile goes first.
    performer.easel.give_way();
    performer.size = Size {
        width: 320.0,
        height: 184.0,
        scale: 1.0,
    };
    performer.change(Changes {
        effect: Some(subject.effect.clone()),
        preset: Some(subject.preset.clone()),
        use_palette: Some(!subject.palette.is_empty()),
        palette: Some(subject.palette.clone()),
        is_playing: Some(true),
        tweaks: Some(Tweaks {
            style: subject.style,
            ..Tweaks::default()
        }),
        ..Changes::default()
    });
    performer.light = 1.0;
    let is_alive = magnetosphere::is_component(Path::new(&subject.preset));
    let began = Instant::now();
    let mut best: Option<(f32, Picture)> = None;
    for frame in 1..=TRIED[TRIED.len() - 1] {
        let is_late = began.elapsed() > LONGEST;
        performer.listener.rehearse(frame as f32 * FRAME);
        let drawn = performer.draw_frame(FRAME);
        drawn.map_err(|error| error.to_string())?;
        if matches!(performer.preset, Some(Preset::Magnetosphere(None))) {
            return Err("Magnetosphere did not start.".into());
        }
        if is_alive {
            // It draws at its own pace, in another process.
            std::thread::sleep(Duration::from_secs_f32(FRAME));
        }
        if !is_late && !TRIED.contains(&frame) {
            continue;
        }
        let picture = performer.easel.page();
        let picture = picture.map_err(|error| error.to_string())?;
        let worth = contrast(&picture.pixels);
        if best.as_ref().map_or(true, |(most, _)| worth > *most) {
            best = Some((worth, picture));
        }
        if is_late || worth > 20.0 {
            break;
        }
    }
    best.filter(|(worth, _)| *worth > 0.5)
        .map(|(_, picture)| picture)
        .ok_or_else(|| "Nothing was drawn.".into())
}

/// How much there is to see: how far pixels are from the mean brightness, of 255.
fn contrast(pixels: &[u32]) -> f32 {
    let light = |pixel: &u32| {
        let [blue, green, red, _] = pixel.to_le_bytes();
        f32::from(blue.max(green).max(red))
    };
    let count = pixels.len().max(1) as f32;
    let mean = pixels.iter().map(light).sum::<f32>() / count;
    let squares = pixels.iter().map(|pixel| (light(pixel) - mean).powi(2));
    (squares.sum::<f32>() / count).sqrt()
}

#[cfg(test)]
#[path = "performer/tests.rs"]
mod tests;
