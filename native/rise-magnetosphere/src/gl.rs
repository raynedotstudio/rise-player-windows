//! OpenGL for the engine. It calls as macOS does and Windows expects otherwise, so each function is
//! passed on by one of its own.

#![allow(non_snake_case, non_upper_case_globals, clippy::too_many_arguments)]

use std::ffi::{c_char, c_void, CStr, CString};
use std::sync::atomic::{AtomicU32, AtomicUsize, Ordering};

use windows::core::{s, PCSTR};
use windows::Win32::Graphics::OpenGL::wglGetProcAddress;
use windows::Win32::System::LibraryLoader::{GetModuleHandleA, GetProcAddress};

type Data = *const c_void;

/// The picture that the engine takes for its window.
static WINDOW: AtomicU32 = AtomicU32::new(0);

pub const FRAMEBUFFER: u32 = 0x8D40;

macro_rules! functions {
    ($($name:ident($($a:ident: $t:ty),*) $(-> $r:ty)?;)*) => {
        mod at {
            $(pub static $name: super::AtomicUsize = super::AtomicUsize::new(0);)*
        }

        $(pub unsafe extern "sysv64" fn $name($($a: $t),*) $(-> $r)? {
            // SAFETY: `load` has found every function, and these are as OpenGL has them.
            unsafe {
                let function: unsafe extern "system" fn($($t),*) $(-> $r)? =
                    std::mem::transmute(at::$name.load(Ordering::Relaxed));
                function($($a),*)
            }
        })*

        /// Looks up all functions, for which a context has to be current.
        pub fn load() -> Result<(), String> {
            $(at::$name.store(look_up(stringify!($name))?, Ordering::Relaxed);)*
            Ok(())
        }

        /// What the engine is given for the name of a function.
        pub fn find(name: &str) -> Option<usize> {
            match name {
                "glBindFramebuffer" => Some(bind_framebuffer as *const () as usize),
                $(stringify!($name) => Some($name as *const () as usize),)*
                _ => None,
            }
        }
    };
}

functions! {
    glActiveTexture(unit: u32);
    glAttachShader(program: u32, shader: u32);
    glBindBuffer(target: u32, buffer: u32);
    glBindFramebuffer(target: u32, framebuffer: u32);
    glBindRenderbuffer(target: u32, renderbuffer: u32);
    glBindTexture(target: u32, texture: u32);
    glBindVertexArray(array: u32);
    glBlendFunc(source: u32, destination: u32);
    glBufferData(target: u32, size: isize, data: Data, usage: u32);
    glCheckFramebufferStatus(target: u32) -> u32;
    glClear(mask: u32);
    glClearColor(red: f32, green: f32, blue: f32, alpha: f32);
    glClearDepth(depth: f64);
    glCompileShader(shader: u32);
    glCreateProgram() -> u32;
    glCreateShader(kind: u32) -> u32;
    glDeleteBuffers(count: i32, buffers: *const u32);
    glDeleteFramebuffers(count: i32, framebuffers: *const u32);
    glDeleteProgram(program: u32);
    glDeleteRenderbuffers(count: i32, renderbuffers: *const u32);
    glDeleteShader(shader: u32);
    glDeleteTextures(count: i32, textures: *const u32);
    glDeleteVertexArrays(count: i32, arrays: *const u32);
    glDepthMask(is_on: u8);
    glDisable(what: u32);
    glDrawArrays(mode: u32, first: i32, count: i32);
    glEnable(what: u32);
    glEnableVertexAttribArray(index: u32);
    glFramebufferRenderbuffer(target: u32, attachment: u32, kind: u32, renderbuffer: u32);
    glFramebufferTexture2D(target: u32, attachment: u32, kind: u32, texture: u32, level: i32);
    glGenBuffers(count: i32, buffers: *mut u32);
    glGenFramebuffers(count: i32, framebuffers: *mut u32);
    glGenRenderbuffers(count: i32, renderbuffers: *mut u32);
    glGenTextures(count: i32, textures: *mut u32);
    glGenVertexArrays(count: i32, arrays: *mut u32);
    glGenerateMipmap(target: u32);
    glGetAttribLocation(program: u32, name: *const c_char) -> i32;
    glGetDoublev(what: u32, into: *mut f64);
    glGetError() -> u32;
    glGetFloatv(what: u32, into: *mut f32);
    glGetIntegerv(what: u32, into: *mut i32);
    glGetProgramiv(program: u32, what: u32, into: *mut i32);
    glGetShaderInfoLog(shader: u32, most: i32, length: *mut i32, into: *mut c_char);
    glGetShaderiv(shader: u32, what: u32, into: *mut i32);
    glGetString(what: u32) -> *const u8;
    glGetUniformLocation(program: u32, name: *const c_char) -> i32;
    glHint(what: u32, mode: u32);
    glLinkProgram(program: u32);
    glMapBuffer(target: u32, access: u32) -> *mut c_void;
    glPixelStorei(what: u32, value: i32);
    glPolygonMode(face: u32, mode: u32);
    glReadPixels(x: i32, y: i32, width: i32, height: i32, format: u32, kind: u32, into: *mut c_void);
    glRenderbufferStorage(target: u32, format: u32, width: i32, height: i32);
    glShaderSource(shader: u32, count: i32, texts: *const *const c_char, lengths: *const i32);
    glTexBuffer(target: u32, format: u32, buffer: u32);
    glTexImage2D(target: u32, level: i32, inner: i32, width: i32, height: i32, border: i32, format: u32, kind: u32, data: Data);
    glTexParameterf(target: u32, what: u32, value: f32);
    glTexParameteri(target: u32, what: u32, value: i32);
    glTexSubImage2D(target: u32, level: i32, x: i32, y: i32, width: i32, height: i32, format: u32, kind: u32, data: Data);
    glUniform1f(at: i32, x: f32);
    glUniform1i(at: i32, x: i32);
    glUniform2f(at: i32, x: f32, y: f32);
    glUniform3f(at: i32, x: f32, y: f32, z: f32);
    glUniform3fv(at: i32, count: i32, values: *const f32);
    glUniform4f(at: i32, x: f32, y: f32, z: f32, w: f32);
    glUniformMatrix4fv(at: i32, count: i32, is_transposed: u8, values: *const f32);
    glUnmapBuffer(target: u32) -> u8;
    glUseProgram(program: u32);
    glVertexAttrib1f(at: u32, x: f32);
    glVertexAttrib2f(at: u32, x: f32, y: f32);
    glVertexAttrib3f(at: u32, x: f32, y: f32, z: f32);
    glVertexAttrib4f(at: u32, x: f32, y: f32, z: f32, w: f32);
    glVertexAttribPointer(at: u32, size: i32, kind: u32, is_whole: u8, stride: i32, data: Data);
    glViewport(x: i32, y: i32, width: i32, height: i32);
}

unsafe extern "sysv64" fn bind_framebuffer(target: u32, framebuffer: u32) {
    let framebuffer = match framebuffer {
        0 => WINDOW.load(Ordering::Relaxed),
        other => other,
    };
    // SAFETY: the engine's own call.
    unsafe { glBindFramebuffer(target, framebuffer) };
}

fn look_up(name: &str) -> Result<usize, String> {
    let text = CString::new(name).map_err(|error| error.to_string())?;
    let text = PCSTR(text.as_ptr().cast());
    // SAFETY: the name lives through the calls. What came with the first OpenGL is in the library
    // itself, and the rest is the driver's.
    let found = unsafe {
        wglGetProcAddress(text).or_else(|| {
            GetModuleHandleA(s!("opengl32.dll"))
                .ok()
                .and_then(|library| GetProcAddress(library, text))
        })
    };
    found
        .map(|function| function as usize)
        .ok_or_else(|| format!("The graphics driver has no {name}."))
}

/// What the driver says it is, for the log.
pub fn describe() -> String {
    const RENDERER: u32 = 0x1F01;
    const VERSION: u32 = 0x1F02;
    [RENDERER, VERSION]
        .map(|what| {
            // SAFETY: a context is current, and the driver's texts end in a zero.
            unsafe {
                let text = glGetString(what);
                if text.is_null() {
                    String::new()
                } else {
                    CStr::from_ptr(text.cast()).to_string_lossy().into_owned()
                }
            }
        })
        .join(", OpenGL ")
}

/// A picture that is not on the screen, which the engine takes for its window.
pub struct Canvas {
    framebuffer: u32,
    /// Its colours, and its depths.
    buffers: [u32; 2],
    pub width: u32,
    pub height: u32,
}

impl Canvas {
    /// # Safety
    /// A context has to be current, and stay so.
    pub unsafe fn new() -> Self {
        let mut canvas = Self {
            framebuffer: 0,
            buffers: [0; 2],
            width: 0,
            height: 0,
        };
        // SAFETY: as the caller has promised.
        unsafe {
            glGenFramebuffers(1, &mut canvas.framebuffer);
            glGenRenderbuffers(2, canvas.buffers.as_mut_ptr());
        }
        WINDOW.store(canvas.framebuffer, Ordering::Relaxed);
        canvas
    }

    pub fn resize(&mut self, width: u32, height: u32) -> Result<(), String> {
        const RENDERBUFFER: u32 = 0x8D41;
        const COLOUR: (u32, u32) = (0x8058, 0x8CE0);
        const DEPTH: (u32, u32) = (0x88F0, 0x821A);
        const COMPLETE: u32 = 0x8CD5;
        // SAFETY: these are this canvas's.
        let status = unsafe {
            glBindFramebuffer(FRAMEBUFFER, self.framebuffer);
            for (buffer, (format, place)) in self.buffers.iter().zip([COLOUR, DEPTH]) {
                glBindRenderbuffer(RENDERBUFFER, *buffer);
                glRenderbufferStorage(RENDERBUFFER, format, width as i32, height as i32);
                glFramebufferRenderbuffer(FRAMEBUFFER, place, RENDERBUFFER, *buffer);
            }
            glCheckFramebufferStatus(FRAMEBUFFER)
        };
        if status != COMPLETE {
            return Err(format!(
                "The graphics driver cannot draw {width} by {height}."
            ));
        }
        (self.width, self.height) = (width, height);
        Ok(())
    }

    /// Has what follows be drawn on all of it. The engine takes the size from here, not from what it
    /// is told, as it would find that of its window.
    pub fn begin(&self) {
        // SAFETY: as above.
        unsafe {
            glBindFramebuffer(FRAMEBUFFER, self.framebuffer);
            glViewport(0, 0, self.width as i32, self.height as i32);
        }
    }

    /// The pixels as `0xAARRGGBB`, from the bottom row to the top.
    pub fn read(&self, into: &mut Vec<u32>) {
        const BGRA: u32 = 0x80E1;
        const WHOLE_PIXELS: u32 = 0x8367;
        const PACK_BUFFER: u32 = 0x88EB;
        into.resize((self.width * self.height) as usize, 0);
        let (width, height) = (self.width as i32, self.height as i32);
        // SAFETY: there is room for them all.
        unsafe {
            glBindFramebuffer(FRAMEBUFFER, self.framebuffer);
            glBindBuffer(PACK_BUFFER, 0);
            let to = into.as_mut_ptr().cast();
            glReadPixels(0, 0, width, height, BGRA, WHOLE_PIXELS, to);
        }
    }
}

impl Drop for Canvas {
    fn drop(&mut self) {
        // SAFETY: as in `resize`.
        unsafe {
            glDeleteFramebuffers(1, &self.framebuffer);
            glDeleteRenderbuffers(2, self.buffers.as_ptr());
        }
    }
}
