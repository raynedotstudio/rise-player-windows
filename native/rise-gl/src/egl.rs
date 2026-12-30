//! Linux, by EGL. Neither X nor Wayland is needed, so it also works before there is a screen.

use std::ffi::{c_char, c_void, CStr};
use std::ptr::{null, null_mut};

use libloading::Library;

type Display = *mut c_void;
type Device = *mut c_void;
type Config = *mut c_void;

const NONE: i32 = 0x3038;
const EXTENSIONS: i32 = 0x3055;
const DEVICE_PLATFORM: u32 = 0x313F;
const NO_SCREEN_PLATFORM: u32 = 0x31DD;
const OPENGL: u32 = 0x30A2;
const OPENGL_ES: u32 = 0x30A0;

macro_rules! functions {
    ($($name:ident: $symbol:literal, ($($t:ty),*) -> $r:ty;)*) => {
        /// The functions of EGL that are used here.
        #[derive(Debug)]
        struct Egl {
            $($name: unsafe extern "C" fn($($t),*) -> $r,)*
            /// Goes last, as the functions are in it.
            _library: Library,
        }

        impl Egl {
            fn load() -> Result<Self, String> {
                // SAFETY: the library only sets itself up when it is loaded, and these are its
                // functions as its standard has them.
                unsafe {
                    let library = Library::new("libEGL.so.1").map_err(|error| error.to_string())?;
                    Ok(Self {
                        $($name: *library
                            .get(concat!($symbol, "\0").as_bytes())
                            .map_err(|error| error.to_string())?,)*
                        _library: library,
                    })
                }
            }
        }
    };
}

functions! {
    bind_api: "eglBindAPI", (u32) -> u32;
    choose_config: "eglChooseConfig", (Display, *const i32, *mut Config, i32, *mut i32) -> u32;
    create_context: "eglCreateContext", (Display, Config, *mut c_void, *const i32) -> *mut c_void;
    create_surface: "eglCreatePbufferSurface", (Display, Config, *const i32) -> *mut c_void;
    destroy_context: "eglDestroyContext", (Display, *mut c_void) -> u32;
    destroy_surface: "eglDestroySurface", (Display, *mut c_void) -> u32;
    display: "eglGetDisplay", (*mut c_void) -> Display;
    initialize: "eglInitialize", (Display, *mut i32, *mut i32) -> u32;
    look_up: "eglGetProcAddress", (*const c_char) -> *const c_void;
    make_current: "eglMakeCurrent", (Display, *mut c_void, *mut c_void, *mut c_void) -> u32;
    query: "eglQueryString", (Display, i32) -> *const c_char;
}

impl Egl {
    /// What a display can do besides, or EGL itself without one.
    fn extensions(&self, display: Display) -> String {
        // SAFETY: the answer is null, or a text that stays.
        unsafe {
            let known = (self.query)(display, EXTENSIONS);
            if known.is_null() {
                String::new()
            } else {
                CStr::from_ptr(known).to_string_lossy().into_owned()
            }
        }
    }

    /// The displays there are, the best first. None of them is a screen.
    fn displays(&self) -> Vec<Display> {
        type PlatformDisplay = unsafe extern "C" fn(u32, *mut c_void, *const i32) -> Display;
        type QueryDevices = unsafe extern "C" fn(i32, *mut Device, *mut i32) -> u32;
        type QueryDevice = unsafe extern "C" fn(Device, i32) -> *const c_char;
        const MOST: usize = 16;

        let known = self.extensions(null_mut());
        let (mut fast, mut slow) = (Vec::new(), Vec::new());
        // SAFETY: a function is only used if the extension is there that it comes with, and all that
        // is pointed at lives through each call.
        unsafe {
            let of_platform = (self.look_up)(c"eglGetPlatformDisplayEXT".as_ptr());
            if !of_platform.is_null() && known.contains("EGL_EXT_platform_base") {
                let of_platform: PlatformDisplay = std::mem::transmute(of_platform);
                let list = (self.look_up)(c"eglQueryDevicesEXT".as_ptr());
                let describe = (self.look_up)(c"eglQueryDeviceStringEXT".as_ptr());
                // Without these, a computer with two drivers could be drawing with its processor.
                if known.contains("EGL_EXT_platform_device")
                    && known.contains("EGL_EXT_device_enumeration")
                    && !list.is_null()
                    && !describe.is_null()
                {
                    let list: QueryDevices = std::mem::transmute(list);
                    let describe: QueryDevice = std::mem::transmute(describe);
                    let (mut devices, mut count) = ([null_mut(); MOST], 0);
                    if (list)(MOST as i32, devices.as_mut_ptr(), &mut count) != 0 {
                        for device in devices.into_iter().take(count.max(0) as usize) {
                            let about = (describe)(device, EXTENSIONS);
                            let is_slow = about.is_null()
                                || CStr::from_ptr(about).to_string_lossy().contains("software");
                            let display = (of_platform)(DEVICE_PLATFORM, device, null());
                            if is_slow { &mut slow } else { &mut fast }.push(display);
                        }
                    }
                }
                if known.contains("EGL_MESA_platform_surfaceless") {
                    fast.push((of_platform)(NO_SCREEN_PLATFORM, null_mut(), null()));
                }
            }
            fast.push((self.display)(null_mut()));
        }
        fast.append(&mut slow);
        fast.retain(|display| !display.is_null());
        fast
    }
}

#[derive(Debug)]
pub(crate) struct Context {
    egl: Egl,
    display: Display,
    context: *mut c_void,
    /// Null where nothing is needed to draw on.
    surface: *mut c_void,
    is_es: bool,
}

impl Context {
    pub fn open() -> Result<Self, String> {
        let mut egl = Egl::load()?;
        for display in egl.displays() {
            for is_es in [false, true] {
                egl = match Self::on(egl, display, is_es) {
                    Ok(context) => return Ok(context),
                    Err(egl) => egl,
                };
            }
        }
        Err("No graphics driver has OpenGL 3.3 or OpenGL ES 3.".into())
    }

    /// Gives EGL back if this display cannot do it.
    fn on(egl: Egl, display: Display, is_es: bool) -> Result<Self, Egl> {
        const PBUFFER: i32 = 1;
        let (api, renderable) = if is_es {
            (OPENGL_ES, 0x40)
        } else {
            (OPENGL, 8)
        };
        // What it is drawn on, and what with.
        let wanted = [0x3033, PBUFFER, 0x3040, renderable, NONE];
        // The version, and without what is out of date.
        let version: &[i32] = if is_es {
            &[0x3098, 3, NONE]
        } else {
            &[0x3098, 3, 0x30FB, 3, 0x30FD, 1, NONE]
        };
        // SAFETY: all that is pointed at lives through each call. A display is set up as often as it
        // is asked to be, and is not taken down, as others in this program may use it.
        unsafe {
            if (egl.initialize)(display, null_mut(), null_mut()) == 0 || (egl.bind_api)(api) == 0 {
                return Err(egl);
            }
            let (mut config, mut count) = (null_mut(), 0);
            let found = (egl.choose_config)(display, wanted.as_ptr(), &mut config, 1, &mut count);
            if found == 0 || count < 1 {
                return Err(egl);
            }
            let context = (egl.create_context)(display, config, null_mut(), version.as_ptr());
            if context.is_null() {
                return Err(egl);
            }
            let known = egl.extensions(display);
            let surface = if known.contains("EGL_KHR_surfaceless_context") {
                null_mut()
            } else {
                let size = [0x3057, 16, 0x3056, 16, NONE];
                (egl.create_surface)(display, config, size.as_ptr())
            };
            let this = Self {
                egl,
                display,
                context,
                surface,
                is_es,
            };
            if (this.egl.make_current)(display, surface, surface, context) == 0 {
                return Err(this.close());
            }
            Ok(this)
        }
    }

    fn let_go(&self) {
        // SAFETY: these are this one's, and nobody uses them any more.
        unsafe {
            (self.egl.make_current)(self.display, null_mut(), null_mut(), null_mut());
            (self.egl.destroy_context)(self.display, self.context);
            if !self.surface.is_null() {
                (self.egl.destroy_surface)(self.display, self.surface);
            }
        }
    }

    fn close(self) -> Egl {
        self.let_go();
        let this = std::mem::ManuallyDrop::new(self);
        // SAFETY: what it is taken from is not used again, and nothing else in there needs dropping.
        unsafe { std::ptr::read(&this.egl) }
    }

    pub fn is_es(&self) -> bool {
        self.is_es
    }

    pub fn look_up(&self, name: &CStr) -> *const c_void {
        // SAFETY: the name lives through the call. Since EGL 1.5 this knows the oldest functions too,
        // and drivers had them before that.
        unsafe { (self.egl.look_up)(name.as_ptr()) }
    }
}

impl Drop for Context {
    fn drop(&mut self) {
        self.let_go();
    }
}
