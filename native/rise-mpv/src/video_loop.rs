//! A short silent video, given one frame at a time, round and round (motion album art). mpv draws
//! each frame into memory, without a window or a graphics device.

use std::ffi::{c_char, c_int, c_void};
use std::path::{Path, PathBuf};
use std::ptr::NonNull;
use std::sync::{Arc, Condvar, Mutex, PoisonError};
use std::time::{Duration, Instant};

use rise_core::playback::wav::Source;

use crate::stream::StreamInfo;
use crate::{Event, Mpv, MpvError};

/// More pixels than any motion artwork; a file that claims more is not one.
const MOST_PIXELS: u32 = 4096 * 4096;
const PATIENCE: Duration = Duration::from_secs(10);
/// How often it is asked whether the video is over while no frame comes.
const LOOK_AGAIN_AFTER: Duration = Duration::from_millis(20);

const PARAM_API_TYPE: c_int = 1;
const PARAM_NEXT_FRAME_INFO: c_int = 11;
const PARAM_BLOCK_FOR_TARGET_TIME: c_int = 12;
const PARAM_SW_SIZE: c_int = 17;
const PARAM_SW_FORMAT: c_int = 18;
const PARAM_SW_STRIDE: c_int = 19;
const PARAM_SW_POINTER: c_int = 20;
const UPDATE_FRAME: u64 = 1;
/// The frame is the one before, drawn again.
const FRAME_REDRAW: u64 = 2;
const FRAME_REPEAT: u64 = 4;

static LIBRARY: Mutex<Option<PathBuf>> = Mutex::new(None);

/// Says where the libmpv is that looping videos are read with. Without this it is the system's.
pub fn use_library(path: &Path) {
    *LIBRARY.lock().unwrap_or_else(PoisonError::into_inner) = Some(path.to_owned());
}

fn library() -> PathBuf {
    let known = LIBRARY.lock().unwrap_or_else(PoisonError::into_inner);
    known.clone().unwrap_or_else(|| {
        let name = if cfg!(windows) {
            "libmpv-2.dll"
        } else if cfg!(target_vendor = "apple") {
            "libmpv.2.dylib"
        } else {
            "libmpv.so.2"
        };
        name.into()
    })
}

/// An `mpv_render_param`.
#[repr(C)]
struct Param {
    kind: c_int,
    data: *mut c_void,
}

impl Param {
    const END: Self = Self {
        kind: 0,
        data: std::ptr::null_mut(),
    };

    fn new<T>(kind: c_int, data: *const T) -> Self {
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

struct RenderApi {
    create: unsafe extern "C" fn(*mut Context, *mut c_void, *mut Param) -> c_int,
    set_update_callback:
        unsafe extern "C" fn(Context, Option<unsafe extern "C" fn(*mut c_void)>, *mut c_void),
    update: unsafe extern "C" fn(Context) -> u64,
    get_info: unsafe extern "C" fn(Context, Param) -> c_int,
    render: unsafe extern "C" fn(Context, *mut Param) -> c_int,
    free: unsafe extern "C" fn(Context),
}

/// Set when mpv has something to draw.
#[derive(Default)]
struct Signal {
    is_set: Mutex<bool>,
    changed: Condvar,
}

unsafe extern "C" fn on_update(signal: *mut c_void) {
    // SAFETY: the signal outlives the context that calls this.
    let signal = unsafe { &*signal.cast::<Signal>() };
    *signal.is_set.lock().unwrap_or_else(PoisonError::into_inner) = true;
    signal.changed.notify_one();
}

/// The file, which is in memory.
struct File {
    data: Arc<[u8]>,
    position: u64,
}

impl Source for File {
    fn len(&self) -> u64 {
        self.data.len() as u64
    }

    fn position(&mut self) -> &mut u64 {
        &mut self.position
    }

    fn here(&mut self) -> Option<&[u8]> {
        self.data.get(self.position as usize..)
    }
}

unsafe extern "C" fn open_file(data: *mut c_void, _: *mut c_char, info: *mut StreamInfo) -> c_int {
    // SAFETY: mpv gives back what was registered, which outlives it, and a place to write to.
    unsafe {
        let data = Arc::clone(&*data.cast::<Arc<[u8]>>());
        info.write(StreamInfo::of(Box::new(File { data, position: 0 })));
    }
    0
}

/// An open looping video.
pub struct VideoLoop {
    context: NonNull<c_void>,
    api: RenderApi,
    signal: Box<Signal>,
    size: (u32, u32),
    has_started: bool,
    // After the context is freed, mpv is destroyed, and then what it reads.
    mpv: Mpv,
    _file: Box<Arc<[u8]>>,
}

// SAFETY: the render functions may be called from any thread, one at a time, which `&mut` sees to.
unsafe impl Send for VideoLoop {}

impl std::fmt::Debug for VideoLoop {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        let mut shown = f.debug_struct("VideoLoop");
        shown.field("size", &self.size).finish_non_exhaustive()
    }
}

fn failed(why: &str) -> MpvError {
    MpvError::Load(why.to_owned())
}

impl VideoLoop {
    /// Opens a video file, which is copied. Blocks while it is examined.
    pub fn open(data: &[u8]) -> Result<Self, MpvError> {
        Self::open_with(&library(), data)
    }

    fn open_with(library: &Path, data: &[u8]) -> Result<Self, MpvError> {
        let options = [
            ("vo", "libmpv"),
            ("config", "no"),
            ("terminal", "no"),
            ("pause", "yes"),
            // The last frame stays, so that it is known when it was the last one.
            ("keep-open", "yes"),
            ("aid", "no"),
            ("sid", "no"),
            ("hwdec", "no"),
            // The pictures are small, and each thread holds frames of its own.
            ("vd-lavc-threads", "1"),
            ("cache", "no"),
            // A frame comes when it is asked for, not when it is due.
            ("untimed", "yes"),
            ("osd-level", "0"),
        ];
        let optional = [("load-scripts", "no"), ("ytdl", "no"), ("osc", "no")];
        let mpv = Mpv::new(library, &options, &optional)?;
        let api = mpv.render_api()?;
        let file: Box<Arc<[u8]>> = Box::new(data.into());
        mpv.protocol(c"riseloop", (&raw const *file).cast_mut().cast(), open_file)?;

        let mut context = std::ptr::null_mut();
        let mut params = [Param::new(PARAM_API_TYPE, c"sw".as_ptr()), Param::END];
        // SAFETY: the parameters are ended, and outlive the call.
        mpv.check(unsafe { (api.create)(&mut context, mpv.raw_handle(), params.as_mut_ptr()) })?;
        let context =
            NonNull::new(context).ok_or_else(|| failed("there is nothing to draw with"))?;
        let mut video = Self {
            context,
            api,
            signal: Box::default(),
            size: (0, 0),
            has_started: false,
            mpv,
            _file: file,
        };
        let signal: *const Signal = &*video.signal;
        // SAFETY: the signal has a place of its own, and is dropped after the context.
        unsafe {
            (video.api.set_update_callback)(
                video.context.as_ptr(),
                Some(on_update),
                signal.cast_mut().cast(),
            );
        }
        video.mpv.command(&["loadfile", "riseloop://video"])?;
        video.size = video.wait_for_size()?;
        Ok(video)
    }

    /// In pixels.
    pub fn size(&self) -> (u32, u32) {
        self.size
    }

    fn wait_for_size(&self) -> Result<(u32, u32), MpvError> {
        let until = Instant::now() + PATIENCE;
        while Instant::now() < until {
            if let Event::Broken(_, error) = self.mpv.wait_event(0.02) {
                return Err(error);
            }
            let side = |name| self.mpv.number(name).map(|side| side as u32);
            if let (Some(width), Some(height)) = (side("dwidth"), side("dheight")) {
                let pixels = width.saturating_mul(height);
                return if (1..=MOST_PIXELS).contains(&pixels) {
                    Ok((width, height))
                } else {
                    Err(failed("the video's size makes no sense"))
                };
            }
        }
        Err(failed("the video has no frames"))
    }

    /// Draws the next frame into `pixels` as tightly packed opaque BGRA, and gives when it is due,
    /// in milliseconds from the start. After the last frame comes the first again.
    pub fn next(&mut self, pixels: &mut [u8]) -> Result<i64, MpvError> {
        let bytes = self.size.0 as usize * self.size.1 as usize * 4;
        let pixels = pixels
            .get_mut(..bytes)
            .ok_or_else(|| failed("there is too little room for a frame"))?;
        let until = Instant::now() + PATIENCE;
        let mut is_asked = !self.has_started;
        while Instant::now() < until {
            if !is_asked {
                self.ask_for_next()?;
                is_asked = true;
            }
            if self.wait_for_frame() {
                // mpv may have the frame it is at drawn once more before it goes on.
                let is_new = self.is_new_frame();
                self.draw(pixels)?;
                if is_new {
                    self.has_started = true;
                    return Ok(self.time());
                }
            }
            if self.has_started && self.is_over() {
                is_asked = false;
            }
        }
        Err(failed("the video has no more frames"))
    }

    fn time(&self) -> i64 {
        let seconds = self.mpv.number("time-pos").unwrap_or(0.0);
        (seconds * 1000.0).round().max(0.0) as i64
    }

    fn is_over(&self) -> bool {
        self.mpv.is_set("eof-reached")
    }

    fn ask_for_next(&self) -> Result<(), MpvError> {
        if self.is_over() {
            self.mpv.command(&["seek", "0", "absolute+exact"])
        } else {
            self.mpv.command(&["frame-step"])
        }
    }

    /// Whether there is a new frame now, after a short wait.
    fn wait_for_frame(&self) -> bool {
        let is_set = self.signal.is_set.lock();
        let is_set = is_set.unwrap_or_else(PoisonError::into_inner);
        let waited = self
            .signal
            .changed
            .wait_timeout_while(is_set, LOOK_AGAIN_AFTER, |is_set| !*is_set);
        *waited.unwrap_or_else(PoisonError::into_inner).0 = false;
        // SAFETY: the context is alive.
        unsafe { (self.api.update)(self.context.as_ptr()) & UPDATE_FRAME != 0 }
    }

    fn is_new_frame(&self) -> bool {
        let mut info = FrameInfo::default();
        let param = Param::new(PARAM_NEXT_FRAME_INFO, &raw mut info);
        // SAFETY: the context is alive, and the place for the answer outlives the call.
        let code = unsafe { (self.api.get_info)(self.context.as_ptr(), param) };
        code >= 0 && info.flags & (FRAME_REDRAW | FRAME_REPEAT) == 0
    }

    fn draw(&self, pixels: &mut [u8]) -> Result<(), MpvError> {
        let size = [self.size.0 as c_int, self.size.1 as c_int];
        let stride = self.size.0 as usize * 4;
        let do_not_wait: c_int = 0;
        let mut params = [
            Param::new(PARAM_SW_SIZE, size.as_ptr()),
            Param::new(PARAM_SW_FORMAT, c"bgr0".as_ptr()),
            Param::new(PARAM_SW_STRIDE, &stride),
            Param::new(PARAM_SW_POINTER, pixels.as_mut_ptr()),
            Param::new(PARAM_BLOCK_FOR_TARGET_TIME, &do_not_wait),
            Param::END,
        ];
        // SAFETY: the parameters are ended and outlive the call, and there is room for the frame.
        let code = unsafe { (self.api.render)(self.context.as_ptr(), params.as_mut_ptr()) };
        self.mpv.check(code)?;
        // The fourth byte is whatever it was.
        for pixel in pixels.chunks_exact_mut(4) {
            pixel[3] = 0xFF;
        }
        Ok(())
    }
}

impl Drop for VideoLoop {
    fn drop(&mut self) {
        // SAFETY: the context is freed once, before the player it belongs to.
        unsafe { (self.api.free)(self.context.as_ptr()) };
    }
}

impl Mpv {
    fn render_api(&self) -> Result<RenderApi, MpvError> {
        macro_rules! symbol {
            ($name:literal) => {
                // SAFETY: the symbol is libmpv's, and the type matches its prototype in
                // <mpv/render.h>. It stays loaded for as long as this player.
                *unsafe { self.api._library.get(concat!($name, "\0").as_bytes()) }
                    .map_err(|error| MpvError::Load(error.to_string()))?
            };
        }
        Ok(RenderApi {
            create: symbol!("mpv_render_context_create"),
            set_update_callback: symbol!("mpv_render_context_set_update_callback"),
            update: symbol!("mpv_render_context_update"),
            get_info: symbol!("mpv_render_context_get_info"),
            render: symbol!("mpv_render_context_render"),
            free: symbol!("mpv_render_context_free"),
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Two rounds of a short film of five frames, each of another grey.
    #[test]
    fn a_video_goes_round() {
        let Some(library) = crate::stream::tests::library() else {
            return;
        };
        let film = include_bytes!("../tests/five-greys.mp4");
        let mut video = VideoLoop::open_with(&library, film).expect("a video");
        assert_eq!(video.size(), (64, 48));
        let mut pixels = vec![0; 64 * 48 * 4];
        let mut round = || -> Vec<(i64, u8)> {
            let frames = std::iter::repeat_with(|| {
                let time = video.next(&mut pixels).expect("a frame");
                assert!(pixels.chunks_exact(4).all(|pixel| pixel[3] == 0xFF));
                (time, pixels[0])
            });
            frames.take(5).collect()
        };
        let first = round();
        let times: Vec<_> = first.iter().map(|frame| frame.0).collect();
        assert_eq!(times, [0, 100, 200, 300, 400]);
        assert!(first.windows(2).all(|two| two[1].1 > two[0].1 + 20));
        for _ in 0..40 {
            assert_eq!(round(), first);
        }
        assert!(video.next(&mut [0; 16]).is_err());
    }

    /// Plays a file twice when `RISE_TEST_LOOP` names one.
    #[test]
    fn a_real_video_goes_round() {
        let Some(film) = std::env::var_os("RISE_TEST_LOOP") else {
            return;
        };
        let library = crate::stream::tests::library().expect("libmpv");
        let film = std::fs::read(film).expect("the film");
        let since = Instant::now();
        let mut video = VideoLoop::open_with(&library, &film).expect("a video");
        println!("opened in {:?}", since.elapsed());
        let (width, height) = video.size();
        let mut pixels = vec![0; width as usize * height as usize * 4];
        let (mut last, mut rounds, mut times) = (-1, 0, Vec::new());
        let since = Instant::now();
        while rounds < 2 {
            let time = video.next(&mut pixels).expect("a frame");
            rounds += i32::from(time < last);
            last = time;
            times.push(time);
        }
        let each = since.elapsed() / times.len() as u32;
        println!("{width}x{height}, {} frames, {each:?} each", times.len());
        println!("{:?}", &times[..times.len().min(130)]);
    }

    #[test]
    fn something_that_is_not_a_video_is_refused() {
        if let Some(library) = crate::stream::tests::library() {
            VideoLoop::open_with(&library, b"not a video at all").expect_err("refused");
        }
        let missing = Path::new("definitely-not-libmpv-2.dll");
        VideoLoop::open_with(missing, b"").expect_err("no library");
    }
}
