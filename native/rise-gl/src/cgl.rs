//! macOS, by Core OpenGL. The system draws it with Metal.

use std::ffi::{c_char, c_void, CStr};
use std::ptr::null_mut;

#[link(name = "OpenGL", kind = "framework")]
extern "C" {
    fn CGLChoosePixelFormat(wanted: *const i32, format: *mut *mut c_void, count: *mut i32) -> i32;
    fn CGLCreateContext(format: *mut c_void, shared: *mut c_void, into: *mut *mut c_void) -> i32;
    fn CGLDestroyContext(context: *mut c_void) -> i32;
    fn CGLDestroyPixelFormat(format: *mut c_void) -> i32;
    fn CGLErrorString(error: i32) -> *const c_char;
    fn CGLSetCurrentContext(context: *mut c_void) -> i32;
}

extern "C" {
    fn dlsym(library: *mut c_void, name: *const c_char) -> *const c_void;
}
/// Every library that the program has.
const ALL: *mut c_void = -2_isize as *mut c_void;

#[derive(Debug)]
pub(crate) struct Context(*mut c_void);

fn done(error: i32) -> Result<(), String> {
    if error == 0 {
        return Ok(());
    }
    // SAFETY: there is a text that stays for every number.
    let text = unsafe { CStr::from_ptr(CGLErrorString(error)) };
    Err(text.to_string_lossy().into_owned())
}

impl Context {
    pub fn open() -> Result<Self, String> {
        const COLOUR_SIZE: i32 = 8;
        const ANY_CARD: i32 = 96;
        const PROFILE: i32 = 99;
        /// The newest that this card has, without what is out of date.
        const CORE: i32 = 0x3200;
        let wanted = [PROFILE, CORE, COLOUR_SIZE, 24, ANY_CARD, 0];
        let (mut format, mut count, mut context) = (null_mut(), 0, null_mut());
        // SAFETY: all that is pointed at lives through each call.
        unsafe {
            done(CGLChoosePixelFormat(
                wanted.as_ptr(),
                &mut format,
                &mut count,
            ))?;
            if format.is_null() {
                return Err("There is no graphics card for OpenGL.".into());
            }
            let made = done(CGLCreateContext(format, null_mut(), &mut context));
            CGLDestroyPixelFormat(format);
            made?;
            let this = Self(context);
            done(CGLSetCurrentContext(context))?;
            Ok(this)
        }
    }

    #[allow(clippy::unused_self)]
    pub fn is_es(&self) -> bool {
        false
    }

    #[allow(clippy::unused_self)]
    pub fn look_up(&self, name: &CStr) -> *const c_void {
        // SAFETY: the name lives through the call.
        unsafe { dlsym(ALL, name.as_ptr()) }
    }
}

impl Drop for Context {
    fn drop(&mut self) {
        // SAFETY: it is this one's, and nobody uses it any more.
        unsafe {
            CGLSetCurrentContext(null_mut());
            CGLDestroyContext(self.0);
        }
    }
}
