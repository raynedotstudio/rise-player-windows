//! Where the video of a player is seen. It draws by itself; the page only says how large it is, and
//! whether anybody can see it.

use std::ffi::{c_char, c_void, CString};

use rise_mpv::Screen;

use crate::abi::{bytes_mut_arg, guard, handle_arg, write_out, FfiError, FfiResult, RiseStatus};
use crate::player::RisePlayer;

/// The screen of a player. Opaque to callers. Every call is thread-safe.
#[derive(Debug)]
pub struct RiseScreen(Screen);

/// Told why the video cannot be drawn, on the thread that draws. `why` is valid during the call,
/// which must not wait for the screen to be closed.
pub type RiseScreenFailed = extern "C" fn(context: *mut c_void, why: *const c_char);

struct Listener {
    call: RiseScreenFailed,
    context: *mut c_void,
}

// SAFETY: the context is only handed back to the caller, who agreed to be called on any thread.
unsafe impl Send for Listener {}
// SAFETY: as above; and the screen makes one call at a time.
unsafe impl Sync for Listener {}

impl Listener {
    fn tell(&self, why: &str) {
        let why = CString::new(why.replace('\0', " ")).unwrap_or_default();
        (self.call)(self.context, why.as_ptr());
    }
}

/// Makes a player a screen, on which the videos it opens after this are seen. Writes whether it
/// `is_on_card`: then `rise_screen_fit` gives a surface to show, and otherwise `rise_screen_read` the
/// pictures. A player can have one screen at a time.
///
/// # Safety
/// `player` must be a live handle, and stay so until `rise_screen_close`. `failed` must be callable
/// from any thread with `context` until then. The out-parameters must be writable.
#[no_mangle]
pub unsafe extern "C" fn rise_screen_open(
    player: *const RisePlayer,
    failed: RiseScreenFailed,
    context: *mut c_void,
    is_on_card: *mut bool,
    out: *mut *mut RiseScreen,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let player = unsafe { handle_arg(player, "player") }?;
        let listener = Listener {
            call: failed,
            context,
        };
        let failed = Box::new(move |why: &str| listener.tell(why));
        let screen = Screen::open(player.0.mpv(), failed)?;
        // SAFETY: caller contract. The handle goes last, so a failure before it leaks nothing.
        unsafe {
            write_out(is_on_card, screen.why_no_card().is_none(), "is_on_card")?;
            write_out(out, Box::into_raw(Box::new(RiseScreen(screen))), "out")
        }
    })
}

/// Closes a screen, and with it the video that is open. No call comes after this. Null is ignored.
///
/// # Safety
/// `screen` must be null or a handle from `rise_screen_open` that is not in use and not used again.
#[no_mangle]
pub unsafe extern "C" fn rise_screen_close(screen: *mut RiseScreen) {
    if !screen.is_null() {
        // SAFETY: the caller hands back ownership of a pointer from Box::into_raw.
        drop(unsafe { Box::from_raw(screen) });
    }
}

/// Says how large the screen is on the page, in the pixels of the computer's. Writes the surface to
/// show from now on, which the caller has to release: on Windows an `IDXGISwapChain1`. Null when it is
/// not on a card.
///
/// # Safety
/// `screen` must be a live handle and `out_surface` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_screen_fit(
    screen: *const RiseScreen,
    width: u32,
    height: u32,
    out_surface: *mut *mut c_void,
) -> RiseStatus {
    on(screen, |screen| {
        if out_surface.is_null() {
            return Err(FfiError::invalid("`out_surface` is null"));
        }
        let surface = screen
            .fit(width, height)
            .map_err(|why| FfiError::new(RiseStatus::Engine, why))?;
        // SAFETY: caller contract.
        unsafe { write_out(out_surface, surface, "out_surface") }
    })
}

/// Says whether anybody can see the screen. Nobody can until this is called.
///
/// # Safety
/// `screen` must be a live handle.
#[no_mangle]
pub unsafe extern "C" fn rise_screen_show(screen: *const RiseScreen, is_shown: bool) -> RiseStatus {
    on(screen, |screen| {
        screen.show(is_shown);
        Ok(())
    })
}

/// Has the picture drawn again though the video has no new one.
///
/// # Safety
/// `screen` must be a live handle.
#[no_mangle]
pub unsafe extern "C" fn rise_screen_redraw(screen: *const RiseScreen) -> RiseStatus {
    on(screen, |screen| {
        screen.redraw();
        Ok(())
    })
}

/// Draws the picture into `pixels` as tightly packed opaque BGRA of this size. Writes false when it
/// is the one from before, or the screen is on a card.
///
/// # Safety
/// `screen` must be a live handle; `pixels` valid for writes of `len` bytes; `out_new` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_screen_read(
    screen: *const RiseScreen,
    pixels: *mut u8,
    len: usize,
    width: u32,
    height: u32,
    out_new: *mut bool,
) -> RiseStatus {
    on(screen, |screen| {
        // SAFETY: caller contract.
        let pixels = unsafe { bytes_mut_arg(pixels, len, "pixels") }?;
        let is_new = screen.read(pixels, (width, height))?;
        // SAFETY: caller contract.
        unsafe { write_out(out_new, is_new, "out_new") }
    })
}

/// How many pictures were drawn so far.
///
/// # Safety
/// `screen` must be null or a live handle.
#[no_mangle]
pub unsafe extern "C" fn rise_screen_frames(screen: *const RiseScreen) -> u64 {
    // SAFETY: caller contract.
    unsafe { screen.as_ref() }.map_or(0, |screen| screen.0.frames())
}

fn on(screen: *const RiseScreen, run: impl FnOnce(&Screen) -> FfiResult<()>) -> RiseStatus {
    // SAFETY: every caller of this was given a live handle.
    guard(|| run(&unsafe { handle_arg(screen, "screen") }?.0))
}
