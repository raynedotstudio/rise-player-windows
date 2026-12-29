//! Draws a picture for each request, until there are no more.

use std::io::{self, Read, Write};
use std::time::{Instant, SystemTime, UNIX_EPOCH};

use windows::core::{s, HSTRING};
use windows::Win32::Foundation::{HANDLE, HWND};
use windows::Win32::Graphics::Gdi::GetDC;
use windows::Win32::Graphics::OpenGL::{
    wglCreateContext, wglGetProcAddress, wglMakeCurrent, ChoosePixelFormat, SetPixelFormat, HGLRC,
    PFD_DOUBLEBUFFER, PFD_DRAW_TO_WINDOW, PFD_SUPPORT_OPENGL, PIXELFORMATDESCRIPTOR,
};
use windows::Win32::System::Memory::{MapViewOfFile, OpenFileMappingW, FILE_MAP_WRITE};
use windows::Win32::UI::WindowsAndMessaging::{
    CreateWindowExA, HWND_MESSAGE, WINDOW_EX_STYLE, WINDOW_STYLE,
};

use crate::engine::Engine;
use crate::gl::{self, Canvas};
use crate::image::Image;
use crate::sound::{Sound, SAMPLES};

/// The most pixels there is room for. `rise-visual` makes the memory, and has to agree.
const MOST_PIXELS: usize = 1 << 20;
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
    let memory = open_memory(&memory.into())?;
    open_context().map_err(|error| error.message())?;
    gl::load()?;
    eprintln!("Drawing with {}", gl::describe());

    let (mut requests, mut answers) = (io::stdin().lock(), io::stdout().lock());
    let Some(mut request) = Request::read(&mut requests) else {
        return Ok(());
    };
    // SAFETY: the context is this thread's until the program ends.
    let mut canvas = unsafe { Canvas::new() };
    canvas.resize(request.width, request.height)?;
    canvas.begin();
    let seed = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map_or(1, |now| now.subsec_nanos());
    let image = Image::load(&file)?;
    // SAFETY: as above.
    let mut engine = unsafe { Engine::new(image, request.width, request.height, seed)? };
    engine.play(request.song);

    let (mut sound, mut pixels) = (Sound::default(), Vec::new());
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
        canvas.read(&mut pixels);
        for (n, row) in pixels.chunks_exact(width as usize).rev().enumerate() {
            // SAFETY: there is room for `MOST_PIXELS`, and nobody reads them before the answer.
            unsafe {
                memory
                    .add(n * width as usize)
                    .copy_from_nonoverlapping(row.as_ptr(), row.len());
            }
        }
        if answers
            .write_all(&[1])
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

fn open_memory(name: &HSTRING) -> Result<*mut u32, String> {
    // SAFETY: the name lives through the call, and the memory stays for as long as the program.
    let view = unsafe {
        let memory: HANDLE =
            OpenFileMappingW(FILE_MAP_WRITE.0, false, name).map_err(|error| error.message())?;
        MapViewOfFile(memory, FILE_MAP_WRITE, 0, 0, MOST_PIXELS * 4)
    };
    if view.Value.is_null() {
        Err("There is no memory to leave pictures in.".into())
    } else {
        Ok(view.Value.cast())
    }
}

/// OpenGL needs a window, though this one is never seen.
fn open_context() -> windows::core::Result<()> {
    type Create =
        unsafe extern "system" fn(windows::Win32::Graphics::Gdi::HDC, HGLRC, *const i32) -> HGLRC;
    // The version, and without what is out of date.
    const WANTED: [i32; 7] = [0x2091, 3, 0x2092, 3, 0x9126, 1, 0];
    let format = PIXELFORMATDESCRIPTOR {
        nSize: size_of::<PIXELFORMATDESCRIPTOR>() as u16,
        nVersion: 1,
        dwFlags: PFD_DRAW_TO_WINDOW | PFD_SUPPORT_OPENGL | PFD_DOUBLEBUFFER,
        cColorBits: 32,
        ..PIXELFORMATDESCRIPTOR::default()
    };
    // SAFETY: all that is pointed at lives through each call.
    unsafe {
        let window: HWND = CreateWindowExA(
            WINDOW_EX_STYLE(0),
            s!("STATIC"),
            s!(""),
            WINDOW_STYLE(0),
            0,
            0,
            16,
            16,
            HWND_MESSAGE,
            None,
            None,
            None,
        )?;
        let page = GetDC(window);
        SetPixelFormat(page, ChoosePixelFormat(page, &format), &format)?;
        let first = wglCreateContext(page)?;
        wglMakeCurrent(page, first)?;
        let create = wglGetProcAddress(s!("wglCreateContextAttribsARB"))
            .ok_or_else(windows::core::Error::from_win32)?;
        let create: Create = std::mem::transmute(create);
        let context = create(page, HGLRC::default(), WANTED.as_ptr());
        if context.is_invalid() {
            return Err(windows::core::Error::from_win32());
        }
        wglMakeCurrent(page, context)
    }
}
