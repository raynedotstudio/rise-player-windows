//! Winamp AVS presets (`.avs`): a list of effects in binary, of which the common ones are drawn.

use std::f64::consts::{PI, TAU};

use super::canvas::{colour_of, Canvas, Pen, Warp, H, HEIGHT, W, WIDTH};
use super::script::{Name, Scope, Script};
use super::Sound;

const SIGNATURE: &[u8] = b"Nullsoft AVS Preset";
const HEADER: usize = 24;
/// Effects from here on are plug-ins, which have a name of 32 bytes.
const FIRST_PLUGIN: i32 = 0x4000;
const LAST_EFFECT: i32 = 0x10000;
const WHITE: u32 = 0xFFFF_FFFF;
const BLUE: u32 = 0xFF38_BDF8;

/// The numbers a superscope works with.
#[derive(Debug)]
struct Names {
    size: [Name; 2],
    beat: Name,
    pi: Name,
    count: Name,
    colour: [Name; 3],
    /// Its place along the line, and the sound there.
    point: [Name; 2],
    at: [Name; 2],
}

/// A line whose points are worked out by the preset.
#[derive(Debug)]
struct Superscope {
    scope: Scope,
    names: Names,
    /// What runs once. None when it has.
    init: Option<Script>,
    frame: Script,
    beat: Script,
    point: Script,
}

/// A light that bounces from side to side.
#[derive(Debug)]
struct Ball {
    colour: u32,
    place: [f32; 2],
    speed: [f32; 2],
}

#[derive(Debug)]
pub(super) struct Avs {
    last_bass: f32,
    scopes: Vec<Superscope>,
    has_blur: bool,
    is_additive: bool,
    /// The colour of a bar that turns with the bass.
    spin: Option<u32>,
    ball: Option<Ball>,
    /// The colour of a plain wave.
    wave: Option<u32>,
    zoom: f64,
    turn: f64,
    fade: f64,
}

/// Reads the numbers and text of a preset in order.
struct Bytes<'a>(&'a [u8]);

impl<'a> Bytes<'a> {
    fn take(&mut self, count: usize) -> Option<&'a [u8]> {
        let taken = self.0.get(..count)?;
        self.0 = &self.0[count..];
        Some(taken)
    }

    fn number(&mut self) -> Option<i32> {
        let bytes = self.take(4)?;
        Some(i32::from_le_bytes(bytes.try_into().ok()?))
    }

    /// A length, then as many letters. Empty when it does not fit.
    fn text(&mut self) -> String {
        let length = self.number().and_then(|n| usize::try_from(n).ok());
        let text = length.and_then(|n| self.take(n)).unwrap_or_default();
        let letter = |b: &u8| if b.is_ascii() { char::from(*b) } else { '?' };
        let text: String = text.iter().map(letter).collect();
        text.trim_end_matches('\0').to_owned()
    }
}

fn colour_at(effect: &[u8], place: usize) -> Option<u32> {
    let bytes = effect.get(place..place + 4)?;
    let [b, g, r] = [bytes[0], bytes[1], bytes[2]].map(u32::from);
    Some(0xFF00_0000 | r << 16 | g << 8 | b)
}

impl Superscope {
    fn read(effect: &[u8]) -> Option<Self> {
        let mut bytes = Bytes(effect);
        // Newer presets begin with a 1.
        if effect.get(..4) == Some(&[1, 0, 0, 0]) {
            bytes.number();
        }
        let [point, frame, beat, init] = [(); 4].map(|()| bytes.text());
        let mut scope = Scope::default();
        let names = Names {
            size: scope.names(["w", "h"]),
            beat: scope.name("b"),
            pi: scope.name("pi"),
            count: scope.name("n"),
            colour: scope.names(["red", "green", "blue"]),
            point: scope.names(["i", "v"]),
            at: scope.names(["x", "y"]),
        };
        let mut script = |text: &str| Script::read([text], &mut scope);
        let point = script(&point);
        if point.is_empty() {
            return None;
        }
        Some(Self {
            init: Some(script(&init)),
            frame: script(&frame),
            beat: script(&beat),
            point,
            scope,
            names,
        })
    }

    fn draw(&mut self, canvas: &mut Canvas, sound: &Sound<'_>, is_beat: bool, is_additive: bool) {
        let (scope, names) = (&mut self.scope, &self.names);
        scope.set_all(names.size, [WIDTH as f64, HEIGHT as f64]);
        scope.set(names.beat, f64::from(u8::from(is_beat)));
        scope.set(names.pi, PI);
        scope.set(names.count, 180.0);
        if let Some(init) = self.init.take() {
            scope.set_all(names.colour, [1.0; 3]);
            init.run(scope);
        }
        self.frame.run(scope);
        if is_beat {
            self.beat.run(scope);
        }
        let count = scope.get(names.count).clamp(32.0, 360.0) as i32;
        let mut last = None;
        for i in 0..count {
            let t = f64::from(i) / f64::from(count - 1);
            let level = f64::from(sound.levels.at(t));
            let wave = (level - 0.15) * 1.4 * (t * TAU * 3.0 + sound.phase * 2.0).sin();
            scope.set_all(names.point, [t, wave]);
            scope.set_all(names.at, [t * 2.0 - 1.0, wave]);
            self.point.run(scope);
            let [x, y] = scope.get_all(names.at).map(|v| v * 0.5 + 0.5);
            let [r, g, b] = scope.get_all(names.colour);
            let pen = Pen {
                colour: colour_of(r, g, b, 1.0),
                additive: is_additive,
                thick: false,
            };
            let next = ((x * WIDTH as f64) as i32, (y * HEIGHT as f64) as i32);
            match last {
                Some(last) => canvas.line(last, next, pen),
                None => canvas.plot(next.0, next.1, pen),
            }
            last = Some(next);
        }
    }
}

impl Avs {
    pub fn read(file: &[u8]) -> Self {
        let mut avs = Self {
            last_bass: 0.0,
            scopes: Vec::new(),
            has_blur: false,
            is_additive: false,
            spin: None,
            ball: None,
            wave: None,
            zoom: 1.0,
            turn: 0.0,
            fade: 0.92,
        };
        let has_header = file.len() >= HEADER && file.starts_with(SIGNATURE);
        let mut list = if has_header { &file[HEADER..] } else { file };
        if has_header && list.first() == Some(&1) {
            list = &list[1..];
        }
        let mut bytes = Bytes(list);
        while let Some((id, effect)) = next_effect(&mut bytes) {
            avs.add(id, effect);
        }
        let is_empty = avs.scopes.is_empty() && avs.spin.is_none() && avs.ball.is_none();
        if is_empty && avs.wave.is_none() {
            avs.wave = Some(BLUE);
        }
        avs
    }

    fn add(&mut self, id: i32, effect: &[u8]) {
        match id {
            // Simple, with how many colours it has before them.
            0 => {
                let has_colour = Bytes(effect.get(8..).unwrap_or_default())
                    .number()
                    .is_some_and(|count| count > 0);
                let colour = colour_at(effect, 12).filter(|_| has_colour);
                self.wave = colour.or(self.wave).or(Some(BLUE));
            }
            6 => self.has_blur = true,
            7 => self.spin = colour_at(effect, 4).or(self.spin).or(Some(WHITE)),
            // Moving particle.
            8 => {
                let known = self.ball.as_ref().map_or(WHITE, |ball| ball.colour);
                self.ball = Some(Ball {
                    colour: colour_at(effect, 4).unwrap_or(known),
                    place: [0.5, 0.5],
                    speed: [0.015, 0.011],
                });
            }
            // Roto blitter.
            9 => (self.zoom, self.turn) = (1.035, 0.025),
            // Movement.
            15 => self.zoom = 1.025,
            // Fade-out.
            16 => {
                if let Some(speed) = Bytes(effect).number() {
                    self.fade = (1.0 - f64::from(speed) / 255.0).clamp(0.75, 0.96);
                }
            }
            // Colour fade.
            25 => self.is_additive = true,
            36 => self.scopes.extend(Superscope::read(effect)),
            // Dynamic movement.
            43 => (self.zoom, self.turn) = (1.02, 0.015),
            _ => {}
        }
    }

    pub fn draw(&mut self, canvas: &mut Canvas, sound: &Sound<'_>) {
        let bass = f64::from(sound.bass);
        let is_beat = bass > f64::from(self.last_bass) + 0.12 && bass > 0.28;
        self.last_bass = sound.bass;
        canvas.warp(&Warp {
            zoom: (self.zoom + bass * 0.025) as f32,
            turn: self.turn as f32,
            fade: self.fade as f32,
            ..Warp::default()
        });
        if self.has_blur {
            canvas.blur();
        }
        for scope in &mut self.scopes {
            scope.draw(canvas, sound, is_beat, self.is_additive);
        }
        if let Some(colour) = self.spin {
            draw_spin(canvas, sound, colour);
        }
        if let Some(ball) = &mut self.ball {
            ball.draw(canvas, sound);
        }
        if let Some(colour) = self.wave.filter(|_| self.scopes.is_empty()) {
            let pen = Pen {
                colour,
                additive: self.is_additive,
                thick: true,
            };
            draw_wave(canvas, sound, pen);
        }
    }
}

fn next_effect<'a>(bytes: &mut Bytes<'a>) -> Option<(i32, &'a [u8])> {
    let id = bytes.number().filter(|id| (0..=LAST_EFFECT).contains(id))?;
    if id >= FIRST_PLUGIN {
        bytes.take(32)?;
    }
    let size = usize::try_from(bytes.number()?).ok()?;
    Some((id, bytes.take(size)?))
}

impl Ball {
    fn draw(&mut self, canvas: &mut Canvas, sound: &Sound<'_>) {
        let hurry = [sound.bass, sound.mid];
        for ((place, speed), hurry) in self.place.iter_mut().zip(&mut self.speed).zip(hurry) {
            *place += *speed * (1.0 + hurry * 3.0);
            if !(0.05..=0.95).contains(place) {
                *speed = -*speed;
            }
        }
        let [x, y] = self.place;
        let centre = (f64::from(x * WIDTH as f32), f64::from(y * HEIGHT as f32));
        let radius = f64::from(6.0 + sound.treble * 16.0);
        let pen = Pen {
            colour: self.colour,
            additive: true,
            thick: false,
        };
        canvas.polygon(centre, radius, 8, sound.phase, pen);
    }
}

fn draw_spin(canvas: &mut Canvas, sound: &Sound<'_>, colour: u32) {
    let turn = sound.phase * 2.5 + f64::from(sound.bass) * 2.0;
    let radius = f64::from(45.0 + sound.bass * 90.0);
    let (x, y) = (turn.cos() * radius, turn.sin() * radius);
    let (cx, cy) = (f64::from(W) / 2.0, f64::from(H) / 2.0);
    let pen = Pen {
        colour,
        additive: true,
        thick: true,
    };
    let from = ((cx + x) as i32, (cy + y) as i32);
    canvas.line(from, ((cx - x) as i32, (cy - y) as i32), pen);
}

fn draw_wave(canvas: &mut Canvas, sound: &Sound<'_>, pen: Pen) {
    let mut last = None;
    for i in 0..=128 {
        let t = f64::from(i) / 128.0;
        let height = f64::from(15.0 + sound.levels.at(t) * 130.0);
        let wave = (t * TAU * 4.0 + sound.phase * 3.0).sin() * height;
        let x = (t * f64::from(W - 20) + 10.0) as i32;
        let next = (x, (f64::from(H) * 0.5 + wave) as i32);
        if let Some(last) = last {
            canvas.line(last, next, pen);
        }
        last = Some(next);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn effect(id: i32, body: &[u8]) -> Vec<u8> {
        let size = i32::try_from(body.len()).expect("a small effect");
        [&id.to_le_bytes(), &size.to_le_bytes(), body].concat()
    }

    fn text(text: &str) -> Vec<u8> {
        let size = i32::try_from(text.len()).expect("a short text");
        [&size.to_le_bytes(), text.as_bytes()].concat()
    }

    #[test]
    fn effects_are_read_from_the_list() {
        let scope = [
            text("x = i * 2 - 1;\r\ny = v"),
            text("n = 50"),
            text(""),
            text(""),
        ]
        .concat();
        let header = b"Nullsoft AVS Preset 0.2\x1a\x01".to_vec();
        let list = [
            header,
            effect(6, &[]),
            effect(7, &[0, 0, 0, 0, 1, 2, 3, 0]),
            effect(36, &scope),
        ];
        let avs = Avs::read(&list.concat());
        assert!(avs.has_blur && avs.wave.is_none());
        assert_eq!(avs.spin, Some(0xFF03_0201));
        assert_eq!(avs.scopes.len(), 1);
    }

    #[test]
    fn a_broken_file_gives_a_plain_wave() {
        for file in [&b"nonsense"[..], b"", &[0xFF; 40], &effect(36, &[9; 30])] {
            assert_eq!(Avs::read(file).wave, Some(BLUE));
        }
    }
}
