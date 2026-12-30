//! OpenGL without a window: what is drawn is read back, or shown by somebody else. Each system has
//! its own way to begin with it, and all of them are the same from there on.

use std::ffi::{c_void, CStr};
use std::marker::PhantomData;

#[cfg(all(unix, not(target_os = "macos")))]
#[path = "egl.rs"]
mod sys;
#[cfg(target_os = "macos")]
#[path = "cgl.rs"]
mod sys;
#[cfg(windows)]
#[path = "wgl.rs"]
mod sys;

/// OpenGL 3.3 without what is out of date, or OpenGL ES 3 where there is nothing else.
///
/// It belongs to the thread that opened it, and is that thread's current one until another is
/// opened there.
#[derive(Debug)]
pub struct Context {
    context: sys::Context,
    /// OpenGL knows by the thread which context is meant, so it must stay on this one.
    stays: PhantomData<*const ()>,
}

impl Context {
    pub fn open() -> Result<Self, String> {
        Ok(Self {
            context: sys::Context::open()?,
            stays: PhantomData,
        })
    }

    /// Whether it is OpenGL ES, which small computers have. Its shaders begin with another line.
    pub fn is_es(&self) -> bool {
        self.context.is_es()
    }

    /// Where the function with this name is. Null when there is none. What it takes and gives is up
    /// to the caller, and so is that this context is the thread's current one when it is called.
    pub fn look_up(&self, name: &CStr) -> *const c_void {
        self.context.look_up(name)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_version_is_what_was_asked_for() {
        // Computers that only run tests can be without any OpenGL.
        let context = match Context::open() {
            Ok(context) => context,
            Err(problem) => return println!("There is no OpenGL here: {problem}"),
        };
        type GetString = unsafe extern "system" fn(u32) -> *const std::ffi::c_char;
        let get_string = context.look_up(c"glGetString");
        assert!(!get_string.is_null());
        // SAFETY: this is what OpenGL says the function takes and gives, and the context is current.
        let version = unsafe {
            let get_string: GetString = std::mem::transmute(get_string);
            CStr::from_ptr(get_string(0x1F02)).to_string_lossy()
        };
        println!("{version}");
        let version = version.trim_start_matches("OpenGL ES ");
        let is_new = version.starts_with("3.") || version.starts_with("4.");
        assert!(is_new, "{version}");
        assert!(context.look_up(c"glThereIsNoSuchThing").is_null() || cfg!(unix));
        // There can be another after it.
        drop(context);
        assert!(Context::open().is_ok());
    }
}
