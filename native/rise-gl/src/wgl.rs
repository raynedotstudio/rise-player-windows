//! Windows, where OpenGL needs a window, though this one is never seen.

use std::ffi::{c_void, CStr};

use windows::core::{s, Error, Result, PCSTR};
use windows::Win32::Foundation::{HMODULE, HWND};
use windows::Win32::Graphics::Gdi::{GetDC, ReleaseDC, HDC};
use windows::Win32::Graphics::OpenGL::{
    wglCreateContext, wglDeleteContext, wglGetProcAddress, wglMakeCurrent, ChoosePixelFormat,
    SetPixelFormat, HGLRC, PFD_DOUBLEBUFFER, PFD_DRAW_TO_WINDOW, PFD_SUPPORT_OPENGL,
    PIXELFORMATDESCRIPTOR,
};
use windows::Win32::System::LibraryLoader::{GetModuleHandleA, GetProcAddress};
use windows::Win32::UI::WindowsAndMessaging::{
    CreateWindowExA, DestroyWindow, HWND_MESSAGE, WINDOW_EX_STYLE, WINDOW_STYLE,
};

#[derive(Debug)]
pub(crate) struct Context {
    window: HWND,
    page: HDC,
    context: HGLRC,
    library: HMODULE,
}

impl Context {
    pub fn open() -> std::result::Result<Self, String> {
        // SAFETY: the library stays for as long as the program, as this links to it.
        let library = unsafe { GetModuleHandleA(s!("opengl32.dll")) };
        let mut this = Self {
            window: HWND::default(),
            page: HDC::default(),
            context: HGLRC::default(),
            library: library.map_err(|error| error.message())?,
        };
        this.begin().map_err(|error| error.message())?;
        Ok(this)
    }

    fn begin(&mut self) -> Result<()> {
        type Create = unsafe extern "system" fn(HDC, HGLRC, *const i32) -> HGLRC;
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
            self.window = CreateWindowExA(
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
            self.page = GetDC(self.window);
            SetPixelFormat(self.page, ChoosePixelFormat(self.page, &format), &format)?;
            // Only a context of the old kind knows how to make one of the new.
            self.context = wglCreateContext(self.page)?;
            wglMakeCurrent(self.page, self.context)?;
            let create = wglGetProcAddress(s!("wglCreateContextAttribsARB"));
            let create: Create = std::mem::transmute(create.ok_or_else(Error::from_win32)?);
            let context = create(self.page, HGLRC::default(), WANTED.as_ptr());
            if context.is_invalid() {
                return Err(Error::from_win32());
            }
            wglMakeCurrent(self.page, context)?;
            let _ = wglDeleteContext(std::mem::replace(&mut self.context, context));
            Ok(())
        }
    }

    #[allow(clippy::unused_self)]
    pub fn is_es(&self) -> bool {
        false
    }

    /// What came with the first OpenGL is in the library itself, and the rest is the driver's.
    pub fn look_up(&self, name: &CStr) -> *const c_void {
        let name = PCSTR(name.as_ptr().cast());
        // SAFETY: the name lives through the calls.
        let found =
            unsafe { wglGetProcAddress(name).or_else(|| GetProcAddress(self.library, name)) };
        found.map_or(std::ptr::null(), |found| found as *const c_void)
    }
}

impl Drop for Context {
    fn drop(&mut self) {
        // SAFETY: these are this one's, and nobody uses them any more.
        unsafe {
            if !self.context.is_invalid() {
                let _ = wglMakeCurrent(HDC::default(), HGLRC::default());
                let _ = wglDeleteContext(self.context);
            }
            if !self.window.is_invalid() {
                ReleaseDC(self.window, self.page);
                let _ = DestroyWindow(self.window);
            }
        }
    }
}
