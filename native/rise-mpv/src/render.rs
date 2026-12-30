//! libmpv's render interface, with which a picture is drawn where we say instead of in a window of
//! mpv's own.

use std::ffi::{c_int, c_void, CStr};
use std::ptr::NonNull;
use std::sync::{Arc, Condvar, Mutex, PoisonError};
use std::time::Duration;

use crate::{Mpv, MpvError};

/// What parameters are, by the numbers in <mpv/render.h>.
pub(crate) mod is {
    use std::ffi::c_int;

    pub const API_TYPE: c_int = 1;
    pub const NEXT_FRAME_INFO: c_int = 11;
    pub const BLOCK_FOR_TARGET_TIME: c_int = 12;
    pub const SKIP_RENDERING: c_int = 13;
    pub const SW_SIZE: c_int = 17;
    pub const SW_FORMAT: c_int = 18;
    pub const SW_STRIDE: c_int = 19;
    pub const SW_POINTER: c_int = 20;
}

const UPDATE_FRAME: u64 = 1;
/// The frame is the one before, drawn again.
const FRAME_REDRAW: u64 = 2;
const FRAME_REPEAT: u64 = 4;

/// An `mpv_render_param`.
#[repr(C)]
pub(crate) struct Param {
    kind: c_int,
    data: *mut c_void,
}

impl Param {
    pub const END: Self = Self {
        kind: 0,
        data: std::ptr::null_mut(),
    };

    pub fn new<T>(kind: c_int, data: *const T) -> Self {
        Self {
            kind,
            data: data.cast_mut().cast(),
        }
    }
}

/// An `mpv_render_frame_info`.
#[repr(C)]
#[derive(Default)]
struct FrameInfo {
    flags: u64,
    target_time: i64,
}

type Context = *mut c_void;

struct Api {
    create: unsafe extern "C" fn(*mut Context, *mut c_void, *mut Param) -> c_int,
    set_update_callback:
        unsafe extern "C" fn(Context, Option<unsafe extern "C" fn(*mut c_void)>, *mut c_void),
    update: unsafe extern "C" fn(Context) -> u64,
    get_info: unsafe extern "C" fn(Context, Param) -> c_int,
    render: unsafe extern "C" fn(Context, *mut Param) -> c_int,
    free: unsafe extern "C" fn(Context),
    error_string: unsafe extern "C" fn(c_int) -> *const std::ffi::c_char,
}

/// Set when there may be something to draw, so that nothing has to keep asking.
#[derive(Debug, Default)]
pub(crate) struct Signal {
    is_set: Mutex<bool>,
    changed: Condvar,
}

impl Signal {
    pub fn set(&self) {
        *self.is_set.lock().unwrap_or_else(PoisonError::into_inner) = true;
        self.changed.notify_one();
    }

    /// Waits until it is set, or for this long, and clears it.
    pub fn wait(&self, at_most: Duration) {
        let is_set = self.is_set.lock().unwrap_or_else(PoisonError::into_inner);
        let waited = self
            .changed
            .wait_timeout_while(is_set, at_most, |is_set| !*is_set);
        *waited.unwrap_or_else(PoisonError::into_inner).0 = false;
    }
}

unsafe extern "C" fn on_update(signal: *mut c_void) {
    // SAFETY: the renderer keeps the signal until the context that calls this is gone.
    unsafe { &*signal.cast::<Signal>() }.set();
}

/// Draws what a player shows. It has to be dropped before the player.
pub(crate) struct Renderer {
    context: NonNull<c_void>,
    api: Api,
    signal: Arc<Signal>,
}

// SAFETY: the render functions may be called from any thread, one at a time, which those that have
// a renderer see to.
unsafe impl Send for Renderer {}

impl Renderer {
    /// `params` begin with the kind of interface, and are ended. The signal is set for each frame.
    pub fn new(mpv: &Mpv, params: &mut [Param], signal: Arc<Signal>) -> Result<Self, MpvError> {
        let api = mpv.render_api()?;
        let mut context = std::ptr::null_mut();
        // SAFETY: the parameters are ended, and outlive the call.
        mpv.check(unsafe { (api.create)(&mut context, mpv.raw_handle(), params.as_mut_ptr()) })?;
        let context = NonNull::new(context)
            .ok_or_else(|| MpvError::Load("there is nothing to draw with".to_owned()))?;
        // SAFETY: the signal is only let go of after the context.
        unsafe {
            let signal = Arc::as_ptr(&signal).cast_mut().cast();
            (api.set_update_callback)(context.as_ptr(), Some(on_update), signal);
        }
        Ok(Self {
            context,
            api,
            signal,
        })
    }

    /// One that draws into memory.
    pub fn in_memory(mpv: &Mpv, signal: Arc<Signal>) -> Result<Self, MpvError> {
        let mut params = [Param::new(is::API_TYPE, c"sw".as_ptr()), Param::END];
        Self::new(mpv, &mut params, signal)
    }

    pub fn signal(&self) -> &Signal {
        &self.signal
    }

    /// Whether mpv has a frame to draw. mpv waits for this to be asked each time the signal is set.
    pub fn has_frame(&self) -> bool {
        // SAFETY: the context is alive.
        unsafe { (self.api.update)(self.context.as_ptr()) & UPDATE_FRAME != 0 }
    }

    /// Whether the frame is another one than the last.
    pub fn is_new_frame(&self) -> bool {
        let mut info = FrameInfo::default();
        let param = Param::new(is::NEXT_FRAME_INFO, &raw mut info);
        // SAFETY: the context is alive, and the place for the answer outlives the call.
        let code = unsafe { (self.api.get_info)(self.context.as_ptr(), param) };
        code >= 0 && info.flags & (FRAME_REDRAW | FRAME_REPEAT) == 0
    }

    /// `params` are ended, and what they point at is alive.
    pub fn render(&self, params: &mut [Param]) -> Result<(), MpvError> {
        // SAFETY: the context is alive, and the caller answers for the parameters.
        let code = unsafe { (self.api.render)(self.context.as_ptr(), params.as_mut_ptr()) };
        if code >= 0 {
            return Ok(());
        }
        // SAFETY: gives a static NUL-terminated string for any code.
        let text = unsafe { CStr::from_ptr((self.api.error_string)(code)) };
        Err(MpvError::Api(code, text.to_string_lossy().into_owned()))
    }

    /// Takes the frame without drawing it.
    pub fn skip(&self) -> Result<(), MpvError> {
        let skip: c_int = 1;
        self.render(&mut [Param::new(is::SKIP_RENDERING, &skip), Param::END])
    }

    /// Draws the frame into `pixels` as tightly packed opaque BGRA, which there has to be room for.
    pub fn draw_into(
        &self,
        pixels: &mut [u8],
        (width, height): (u32, u32),
    ) -> Result<(), MpvError> {
        let stride = width as usize * 4;
        let pixels = pixels
            .get_mut(..stride * height as usize)
            .ok_or_else(|| MpvError::Load("there is too little room for a frame".to_owned()))?;
        let size = [width as c_int, height as c_int];
        let do_not_wait: c_int = 0;
        self.render(&mut [
            Param::new(is::SW_SIZE, size.as_ptr()),
            Param::new(is::SW_FORMAT, c"bgr0".as_ptr()),
            Param::new(is::SW_STRIDE, &stride),
            Param::new(is::SW_POINTER, pixels.as_mut_ptr()),
            Param::new(is::BLOCK_FOR_TARGET_TIME, &do_not_wait),
            Param::END,
        ])?;
        // The fourth byte is whatever it was.
        for pixel in pixels.chunks_exact_mut(4) {
            pixel[3] = 0xFF;
        }
        Ok(())
    }
}

impl Drop for Renderer {
    fn drop(&mut self) {
        // SAFETY: the context is freed once, before the player it belongs to. The signal is not set
        // any more once this returns.
        unsafe { (self.api.free)(self.context.as_ptr()) };
    }
}

impl Mpv {
    fn render_api(&self) -> Result<Api, MpvError> {
        macro_rules! symbol {
            ($name:literal) => {
                // SAFETY: the symbol is libmpv's, and the type matches its prototype in
                // <mpv/render.h>. It stays loaded for as long as this player.
                *unsafe { self.api._library.get(concat!($name, "\0").as_bytes()) }
                    .map_err(|error| MpvError::Load(error.to_string()))?
            };
        }
        Ok(Api {
            create: symbol!("mpv_render_context_create"),
            set_update_callback: symbol!("mpv_render_context_set_update_callback"),
            update: symbol!("mpv_render_context_update"),
            get_info: symbol!("mpv_render_context_get_info"),
            render: symbol!("mpv_render_context_render"),
            free: symbol!("mpv_render_context_free"),
            error_string: self.api.error_string,
        })
    }
}
