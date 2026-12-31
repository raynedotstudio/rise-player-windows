//! A short silent video, given one frame at a time, round and round (motion album art). mpv draws
//! each frame into memory, without a window or a graphics device.

use std::ffi::{c_char, c_int, c_void};
use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex, PoisonError};
use std::time::{Duration, Instant};

use rise_core::playback::wav::Source;

use crate::render::Renderer;
use crate::stream::StreamInfo;
use crate::{Event, Mpv, MpvError};

/// More pixels than any motion artwork; a file that claims more is not one.
const MOST_PIXELS: u32 = 4096 * 4096;
const PATIENCE: Duration = Duration::from_secs(10);
/// How often it is asked whether the video is over while no frame comes.
const LOOK_AGAIN_AFTER: Duration = Duration::from_millis(20);
/// mpv gives a frame that is not taken within 200 ms up as shown, and does not tell of it again.
const GIVEN_UP_AFTER: Duration = Duration::from_millis(300);

static LIBRARY: Mutex<Option<PathBuf>> = Mutex::new(None);

/// Says where the libmpv is that looping videos are read with. Without this it is the system's.
pub fn use_library(path: &Path) {
    *LIBRARY.lock().unwrap_or_else(PoisonError::into_inner) = Some(path.to_owned());
}

pub(crate) fn library() -> PathBuf {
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
    renderer: Renderer,
    size: (u32, u32),
    has_started: bool,
    /// When the last frame was due.
    last: i64,
    // After what draws is gone, mpv is destroyed, and then what it reads.
    mpv: Mpv,
    _file: Option<Box<Arc<[u8]>>>,
}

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
    /// Opens a video file, which is copied. Its pictures are given with at most so many pixels along
    /// the longer side. Blocks while it is examined.
    pub fn open(data: &[u8], most: u32) -> Result<Self, MpvError> {
        let mut video = Self::open_with(&library(), data)?;
        video.size = fitted(video.size, most);
        Ok(video)
    }

    /// The same for one that is somewhere on the internet, which is fetched again for each round.
    pub fn open_address(address: &str, most: u32) -> Result<Self, MpvError> {
        let mut video = Self::start(&library(), address, None, None)?;
        video.size = fitted(video.size, most);
        Ok(video)
    }

    fn open_with(library: &Path, data: &[u8]) -> Result<Self, MpvError> {
        let file: Box<Arc<[u8]>> = Box::new(data.into());
        Self::start(library, "riseloop://video", None, Some(file))
    }

    /// Opens a video where it is, at a place such as `10%`.
    pub(crate) fn open_at(library: &Path, video: &str, place: &str) -> Result<Self, MpvError> {
        Self::start(library, video, Some(place), None)
    }

    /// `file` is what the address of a video in memory stands for.
    fn start(
        library: &Path,
        address: &str,
        place: Option<&str>,
        file: Option<Box<Arc<[u8]>>>,
    ) -> Result<Self, MpvError> {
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
            ("start", place.unwrap_or("none")),
        ];
        let optional = [("load-scripts", "no"), ("ytdl", "no"), ("osc", "no")];
        let mpv = Mpv::new(library, &options, &optional)?;
        if let Some(file) = &file {
            let file: *const Arc<[u8]> = &**file;
            mpv.protocol(c"riseloop", file.cast_mut().cast(), open_file)?;
        }

        let mut video = Self {
            renderer: Renderer::in_memory(&mpv, Arc::default())?,
            size: (0, 0),
            has_started: false,
            last: 0,
            mpv,
            _file: file,
        };
        video.mpv.command(&["loadfile", address])?;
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
        let mut asked_at = Instant::now();
        let until = asked_at + PATIENCE;
        let mut is_asked = !self.has_started;
        let mut goes_back = false;
        while Instant::now() < until {
            if !is_asked {
                goes_back = self.ask_for_next()?;
                is_asked = true;
                asked_at = Instant::now();
            }
            if self.wait_for_frame() {
                // mpv may have the frame it is at drawn once more before it goes on.
                let is_new = self.renderer.is_new_frame();
                self.renderer.draw_into(pixels, self.size)?;
                if is_new {
                    return Ok(self.shown());
                }
            } else if asked_at.elapsed() > GIVEN_UP_AFTER && self.has_missed_frame() {
                // It is still the one that is drawn.
                self.renderer.draw_into(pixels, self.size)?;
                return Ok(self.shown());
            }
            // The step was past the last frame. While it goes back it may still say that it is over, and
            // going back twice would show the first frame twice.
            if self.has_started && !goes_back && self.is_over() {
                is_asked = false;
            }
        }
        Err(failed("the video has no more frames"))
    }

    fn shown(&mut self) -> i64 {
        self.has_started = true;
        self.last = self.time();
        self.last
    }

    /// Whether mpv has come to rest at a frame that was never taken.
    fn has_missed_frame(&self) -> bool {
        let is_at_rest = self.mpv.is_set("pause") && !self.mpv.is_set("seeking");
        is_at_rest && (!self.has_started || self.time() != self.last)
    }

    fn time(&self) -> i64 {
        let seconds = self.mpv.number("time-pos").unwrap_or(0.0);
        (seconds * 1000.0).round().max(0.0) as i64
    }

    fn is_over(&self) -> bool {
        self.mpv.is_set("eof-reached")
    }

    /// Gives whether that is the first frame again.
    fn ask_for_next(&self) -> Result<bool, MpvError> {
        let is_over = self.is_over();
        if is_over {
            self.mpv.command(&["seek", "0", "absolute+exact"])?;
        } else {
            self.mpv.command(&["frame-step"])?;
        }
        Ok(is_over)
    }

    /// Whether there is a new frame now, after a short wait.
    fn wait_for_frame(&self) -> bool {
        self.renderer.signal().wait(LOOK_AGAIN_AFTER);
        self.renderer.has_frame()
    }
}

/// The size at which the longer side is at most so long.
fn fitted((width, height): (u32, u32), most: u32) -> (u32, u32) {
    let longer = width.max(height).max(1);
    if longer <= most {
        return (width, height);
    }
    let side = |side: u32| (u64::from(side) * u64::from(most) / u64::from(longer)).max(1) as u32;
    (side(width), side(height))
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

    /// mpv waits a fifth of a second for a frame to be taken.
    #[test]
    fn a_video_may_wait_before_it_is_played() {
        let Some(library) = crate::stream::tests::library() else {
            return;
        };
        let film = include_bytes!("../tests/five-greys.mp4");
        let mut video = VideoLoop::open_with(&library, film).expect("a video");
        std::thread::sleep(Duration::from_millis(500));
        let mut pixels = vec![0xFF; 64 * 48 * 4];
        assert_eq!(video.next(&mut pixels).expect("a frame"), 0);
        assert!(pixels[0] < 0x40, "the first is the darkest: {}", pixels[0]);
        assert_eq!(video.next(&mut pixels).expect("a frame"), 100);
    }

    #[test]
    fn large_videos_are_made_to_fit() {
        assert_eq!(fitted((1280, 720), 1280), (1280, 720));
        assert_eq!(fitted((1080, 1920), 960), (540, 960));
        assert_eq!(fitted((4000, 1), 100), (100, 1));
        let Some(library) = crate::stream::tests::library() else {
            return;
        };
        let film = concat!(env!("CARGO_MANIFEST_DIR"), "/tests/five-greys.mp4");
        let mut video = VideoLoop::start(&library, film, None, None).expect("a video");
        video.size = fitted(video.size, 32);
        let mut pixels = vec![0; 32 * 24 * 4];
        assert_eq!(video.next(&mut pixels), Ok(0));
        assert!(video.next(&mut pixels[4..]).is_err());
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
