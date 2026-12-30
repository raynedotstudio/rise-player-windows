//! Draws a picture for each request, until there are no more.

use std::io::{self, Read, Write};
use std::time::{Instant, SystemTime, UNIX_EPOCH};

use rise_gl::Context;

use crate::engine::Engine;
use crate::gl::{self, Canvas};
use crate::image::Image;
use crate::sound::{Sound, SAMPLES};
use crate::system;

/// The most pixels there is room for. `rise-visual` makes the memory, and has to agree.
const MOST_PIXELS: usize = 1 << 20;
/// Says that the picture is there, from its bottom row up. `1` was for one from the top down, which
/// `rise-visual` still knows.
const DRAWN: u8 = 2;
/// Longer pauses than this are left out of the engine's time.
const LONGEST_STEP: f64 = 0.1;

/// What is asked for, in little-endian numbers: the width, the height, which song plays, how many
/// modes to go on, and the newest samples of each side. `rise-visual` writes it.
struct Request {
    width: u32,
    height: u32,
    song: u32,
    modes: u32,
    samples: [[f32; SAMPLES]; 2],
}

impl Request {
    const SIZE: usize = 16 + 2 * SAMPLES * 4;

    fn read(from: &mut impl Read) -> Option<Self> {
        let mut bytes = [0; Self::SIZE];
        from.read_exact(&mut bytes).ok()?;
        let word = |n: usize| [0, 1, 2, 3].map(|k| bytes[n * 4 + k]);
        Some(Self {
            width: u32::from_le_bytes(word(0)),
            height: u32::from_le_bytes(word(1)),
            song: u32::from_le_bytes(word(2)),
            modes: u32::from_le_bytes(word(3)),
            samples: [0, 1].map(|side| {
                std::array::from_fn(|n| f32::from_le_bytes(word(4 + side * SAMPLES + n)))
            }),
        })
    }
}

pub fn perform() -> Result<(), String> {
    let mut arguments = std::env::args_os().skip(1);
    let (Some(file), Some(memory)) = (arguments.next(), arguments.next()) else {
        return Err("It needs the path of VisualizerService and the name of the memory.".into());
    };
    let file = std::fs::read(file).map_err(|error| error.to_string())?;
    let memory = system::open_shared(&memory, MOST_PIXELS * 4)?;
    let context = Context::open()?;
    if context.is_es() {
        return Err("Magnetosphere needs OpenGL 3.3, and this driver only has OpenGL ES.".into());
    }
    gl::load(&context)?;
    eprintln!("Drawing with {}", gl::describe());

    let (mut requests, mut answers) = (io::stdin().lock(), io::stdout().lock());
    let Some(mut request) = Request::read(&mut requests) else {
        return Ok(());
    };
    // SAFETY: the context is this thread's until this function ends, after all that uses it.
    let mut canvas = unsafe { Canvas::new() };
    canvas.resize(request.width, request.height)?;
    canvas.begin();
    let seed = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map_or(1, |now| now.subsec_nanos());
    let image = Image::load(&file)?;
    // It has what it needs of it.
    drop(file);
    // SAFETY: as above.
    let mut engine = unsafe { Engine::new(image, request.width, request.height, seed)? };
    engine.play(request.song);

    let mut sound = Sound::default();
    let (mut seconds, mut drawn, mut song) = (0.0, Instant::now(), request.song);
    loop {
        let (width, height) = (request.width, request.height);
        if width == 0 || height == 0 || width as usize * height as usize > MOST_PIXELS {
            return Err(format!("There is no room for {width} by {height}."));
        }
        if (width, height) != (canvas.width, canvas.height) {
            canvas.resize(width, height)?;
            canvas.begin();
            engine.resize(width, height);
        }
        if request.song != song {
            song = request.song;
            engine.play(song);
        }
        for _ in 0..request.modes {
            engine.next_mode();
        }
        seconds += drawn.elapsed().as_secs_f64().clamp(0.001, LONGEST_STEP);
        drawn = Instant::now();
        sound.hear(&request.samples);
        canvas.begin();
        engine.draw(seconds, &sound);
        // SAFETY: there is room for `MOST_PIXELS`, and nobody reads them before the answer.
        unsafe { canvas.read(memory) };
        if answers
            .write_all(&[DRAWN])
            .and_then(|()| answers.flush())
            .is_err()
        {
            return Ok(());
        }
        let Some(next) = Request::read(&mut requests) else {
            return Ok(());
        };
        request = next;
    }
}
