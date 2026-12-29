//! Calls the engine, which follows the conventions of macOS for Intel.

use std::ffi::c_void;
use std::ptr::null_mut;

use crate::image::Image;
use crate::mac;
use crate::sound::Sound;

type Object = *mut c_void;

#[repr(C)]
struct Size {
    width: f64,
    height: f64,
}

#[repr(C)]
struct Rect {
    x: f64,
    y: f64,
    size: Size,
}

impl Size {
    fn of(width: u32, height: u32) -> Self {
        Self {
            width: width.into(),
            height: height.into(),
        }
    }
}

pub struct Engine {
    image: Image,
    object: Object,
    pulses: u32,
    /// The engine only looks at which song this is, never into it.
    song: Option<Box<u64>>,
}

macro_rules! function {
    ($image:expr, $offset:literal, $kind:ty) => {
        std::mem::transmute::<*const (), $kind>($image.function($offset))
    };
}

impl Engine {
    /// # Safety
    /// An OpenGL context has to be current, and stay so until the engine is dropped.
    pub unsafe fn new(image: Image, width: u32, height: u32, seed: u32) -> Result<Self, String> {
        type Create = unsafe extern "sysv64" fn(&Rect, f64, u32, Object, Object, f64) -> Object;
        const OPENGL: u32 = 1;
        mac::srand(seed);
        mac::set_time(0.0);
        let bounds = Rect {
            x: 0.0,
            y: 0.0,
            size: Size::of(width, height),
        };
        // SAFETY: the image is the one build in which these functions are at these places.
        let object = unsafe {
            // How far apart particles are. macOS would have this run before anything else.
            function!(image, 0x4_8BAE, unsafe extern "sysv64" fn())();
            let time = function!(image, 0x5_D7FE, unsafe extern "sysv64" fn() -> f64)();
            function!(image, 0x5_C8D6, Create)(&bounds, 1.0, OPENGL, null_mut(), null_mut(), time)
        };
        if object.is_null() {
            return Err("Magnetosphere did not start.".into());
        }
        Ok(Self {
            image,
            object,
            pulses: 0,
            song: None,
        })
    }

    /// Another song plays, which has it change to another of its modes.
    pub fn play(&mut self, song: u32) {
        type Play = unsafe extern "sysv64" fn(Object, Object, Object, Object, i32, u32);
        let mut next = Box::new(u64::from(song));
        let record: Object = std::ptr::from_mut(&mut *next).cast();
        // SAFETY: as in `new`. The song before is kept until the engine has let go of it.
        unsafe {
            let play = if self.song.is_some() {
                function!(self.image, 0x5_0FAA, Play)
            } else {
                function!(self.image, 0x5_0F5A, Play)
            };
            play(self.object, record, null_mut(), null_mut(), 0, 0);
        }
        self.song = Some(next);
    }

    /// Goes on to the next of its modes, as the M key did.
    pub fn next_mode(&mut self) {
        type Key = unsafe extern "sysv64" fn(Object, u32, &u16, u32, Object) -> bool;
        // SAFETY: as in `new`.
        unsafe {
            function!(self.image, 0x5_9C00, Key)(self.object, 1, &u16::from(b'm'), 0, null_mut());
        }
    }

    pub fn resize(&mut self, width: u32, height: u32) {
        // SAFETY: as in `new`.
        unsafe {
            function!(
                self.image,
                0x5_0DF2,
                unsafe extern "sysv64" fn(Object, Size)
            )(self.object, Size::of(width, height));
        }
    }

    pub fn draw(&mut self, seconds: f64, sound: &Sound) {
        mac::set_time(seconds);
        self.pulses = self.pulses.wrapping_add(1);
        let position = (seconds * 1000.0) as u32;
        // SAFETY: as in `new`. The sound is copied before the first call returns.
        unsafe {
            type Pulse = unsafe extern "sysv64" fn(Object, &Sound, u32, u32);
            type Update = unsafe extern "sysv64" fn(Object, Object, u32) -> bool;
            function!(self.image, 0x5_1082, Pulse)(self.object, sound, self.pulses, position);
            function!(self.image, 0x5_0BD4, Update)(self.object, null_mut(), 0);
            function!(self.image, 0x5_99BE, unsafe extern "sysv64" fn(Object, u32))(self.object, 0);
        }
    }
}

impl Drop for Engine {
    fn drop(&mut self) {
        // SAFETY: as in `new`. The image goes after the object that lives by it.
        unsafe { function!(self.image, 0x5_8906, unsafe extern "sysv64" fn(Object))(self.object) };
    }
}
