//! Shows the video of a player: on a surface of the graphics card, drawn on a thread of its own,
//! where the system has one that a page can show, and otherwise as pixels that the page asks for.

#[cfg_attr(windows, path = "screen/windows.rs")]
#[cfg_attr(not(windows), path = "screen/none.rs")]
mod card;

use std::ffi::c_void;
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
use std::thread::JoinHandle;
use std::time::Duration;

use crate::render::{Renderer, Signal};
use crate::{Mpv, MpvError};
use card::{Card, Page};

/// How often the thread that draws looks around when mpv has nothing to say.
const LOOK_AGAIN_AFTER: Duration = Duration::from_millis(250);

/// Told once why the video cannot be drawn, on the thread that draws. It must not wait for the
/// screen to be closed.
pub type Failed = Box<dyn Fn(&str) + Send + Sync>;

/// Where the video of a player is seen. It has to be dropped before the player, and closes the
/// video that is open. Every call may be made from any thread.
pub struct Screen {
    shared: Arc<Shared>,
    thread: Option<JoinHandle<()>>,
    why_no_card: Option<String>,
}

struct Shared {
    easel: Mutex<Easel>,
    signal: Arc<Signal>,
    is_over: AtomicBool,
    is_shown: AtomicBool,
    /// The last picture is not what is to be seen any more, though the video has no new one.
    is_stale: AtomicBool,
    /// How many pictures were drawn.
    frames: AtomicU64,
    failed: Failed,
}

/// What it is drawn with, let go of in this order.
struct Easel {
    renderer: Renderer,
    page: Option<Page>,
    card: Option<Card>,
    /// It could not be drawn, and is not tried again until it is shown anew.
    is_broken: bool,
}

impl std::fmt::Debug for Screen {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        let mut shown = f.debug_struct("Screen");
        shown
            .field("why_no_card", &self.why_no_card)
            .finish_non_exhaustive()
    }
}

impl Screen {
    /// The player needs `vo` to be `libmpv`, and no other screen.
    pub fn open(mpv: &Mpv, failed: Failed) -> Result<Self, MpvError> {
        let signal = Arc::<Signal>::default();
        let on_card = Card::open().and_then(|card| {
            let renderer = card.renderer(mpv, Arc::clone(&signal));
            Ok((renderer.map_err(|error| error.to_string())?, card))
        });
        let (renderer, card, why_no_card) = match on_card {
            Ok((renderer, card)) => (renderer, Some(card), None),
            Err(why) => (
                Renderer::in_memory(mpv, Arc::clone(&signal))?,
                None,
                Some(why),
            ),
        };
        let shared = Arc::new(Shared {
            easel: Mutex::new(Easel {
                renderer,
                page: None,
                card,
                is_broken: false,
            }),
            signal,
            is_over: AtomicBool::new(false),
            is_shown: AtomicBool::new(false),
            is_stale: AtomicBool::new(false),
            frames: AtomicU64::new(0),
            failed,
        });
        let drawing = Arc::clone(&shared);
        let thread = std::thread::Builder::new()
            .name("Rise video render".to_owned())
            .spawn(move || drawing.draw_until_over())
            .map_err(|error| MpvError::Load(error.to_string()))?;
        Ok(Self {
            shared,
            thread: Some(thread),
            why_no_card,
        })
    }

    /// Why there is no surface, and [`Screen::read`] has to be asked for the pictures. `None` when
    /// there is one.
    pub fn why_no_card(&self) -> Option<&str> {
        self.why_no_card.as_deref()
    }

    /// The surface to show, now that it takes up this much of the page, in pixels: on Windows an
    /// `IDXGISwapChain1`, which the caller has to release. Null without a card.
    pub fn fit(&self, width: u32, height: u32) -> Result<*mut c_void, String> {
        let address = {
            let mut easel = self.shared.easel();
            let size = (width.max(1), height.max(1));
            let Easel { page, card, .. } = &mut *easel;
            let Some(card) = card else {
                return Ok(std::ptr::null_mut());
            };
            match page {
                Some(page) if page.size() == size => page.address(),
                page => page.insert(card.page(size)?).address(),
            }
        };
        self.redraw();
        Ok(address)
    }

    /// Whether anybody can see it. Its pictures are only drawn while that is so.
    pub fn show(&self, is_shown: bool) {
        if is_shown {
            self.shared.easel().is_broken = false;
        }
        self.shared.is_shown.store(is_shown, Ordering::Release);
        self.shared.signal.set();
    }

    /// Has the picture drawn again, as when the view of a 360° video has turned. mpv itself draws
    /// only as often as the video has frames, which is too few to turn smoothly.
    pub fn redraw(&self) {
        self.shared.is_stale.store(true, Ordering::Release);
        self.shared.signal.set();
    }

    /// Draws the picture into `pixels` as tightly packed opaque BGRA of this size. False when it is
    /// the one that was drawn last, or there is a surface.
    pub fn read(&self, pixels: &mut [u8], size: (u32, u32)) -> Result<bool, MpvError> {
        let easel = self.shared.easel();
        if easel.card.is_some() || !easel.renderer.has_frame() {
            return Ok(false);
        }
        easel.renderer.draw_into(pixels, size)?;
        self.shared.frames.fetch_add(1, Ordering::Relaxed);
        Ok(true)
    }

    /// How many pictures were drawn so far.
    pub fn frames(&self) -> u64 {
        self.shared.frames.load(Ordering::Relaxed)
    }
}

impl Drop for Screen {
    fn drop(&mut self) {
        self.shared.is_over.store(true, Ordering::Release);
        self.shared.signal.set();
        if let Some(thread) = self.thread.take() {
            let _ = thread.join();
        }
    }
}

impl Shared {
    fn easel(&self) -> MutexGuard<'_, Easel> {
        self.easel.lock().unwrap_or_else(PoisonError::into_inner)
    }

    fn draw_until_over(&self) {
        while !self.is_over.load(Ordering::Acquire) {
            if self.is_shown.load(Ordering::Acquire) {
                self.draw();
            } else {
                self.pass_over();
            }
            self.signal.wait(LOOK_AGAIN_AFTER);
        }
    }

    /// Nobody sees the picture. mpv waits a fifth of a second for each one that is not taken, and
    /// every skip, seek and question to it with that.
    fn pass_over(&self) {
        let easel = self.easel();
        if easel.renderer.has_frame() && easel.renderer.skip().is_ok() {
            self.is_stale.store(true, Ordering::Release);
        }
    }

    fn draw(&self) {
        let failure = {
            let mut easel = self.easel();
            let Easel {
                renderer,
                page: Some(page),
                is_broken,
                ..
            } = &mut *easel
            else {
                return;
            };
            // Asked for in any case, as mpv waits for it.
            let has_frame = renderer.has_frame();
            let is_stale = self.is_stale.swap(false, Ordering::AcqRel);
            if *is_broken || (!has_frame && !is_stale) {
                return;
            }
            let Err(why) = page.draw(renderer) else {
                self.frames.fetch_add(1, Ordering::Relaxed);
                return;
            };
            *is_broken = true;
            why
        };
        (self.failed)(&failure);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Instant;

    fn film() -> Option<Mpv> {
        let library = crate::stream::tests::library()?;
        let options = [("vo", "libmpv"), ("pause", "yes"), ("hwdec", "no")];
        Some(Mpv::new(&library, &options, &[]).expect("a player"))
    }

    fn play(mpv: &Mpv) {
        let film = concat!(env!("CARGO_MANIFEST_DIR"), "/tests/five-greys.mp4");
        mpv.command(&["loadfile", film]).expect("loading");
    }

    fn until(mut is_so: impl FnMut() -> bool) -> bool {
        let since = Instant::now();
        while since.elapsed() < Duration::from_secs(20) {
            if is_so() {
                return true;
            }
            std::thread::sleep(Duration::from_millis(10));
        }
        false
    }

    #[test]
    fn a_video_is_drawn_on_a_surface() {
        let Some(mpv) = film() else { return };
        let screen = Screen::open(&mpv, Box::new(|why| panic!("{why}"))).expect("a screen");
        if let Some(why) = screen.why_no_card() {
            assert!(!cfg!(windows), "{why}");
            return;
        }
        let first = screen.fit(64, 48).expect("a surface");
        assert!(!first.is_null());
        play(&mpv);
        // Nobody looks, so the pictures are only taken.
        std::thread::sleep(Duration::from_millis(300));
        assert_eq!(screen.frames(), 0);
        screen.show(true);
        assert!(until(|| screen.frames() > 0), "nothing was drawn");

        // It is drawn again for a page of another size, though the video stands still.
        let drawn = screen.frames();
        let second = screen.fit(128, 96).expect("a surface");
        assert_ne!(first, second);
        assert!(until(|| screen.frames() > drawn), "it was not drawn again");
        assert!(!screen.read(&mut [], (0, 0)).expect("an answer"));
        card::release(first);
        card::release(second);
        drop(screen);

        // The player goes on without, and can have another.
        let screen = Screen::open(&mpv, Box::new(|why| panic!("{why}"))).expect("a screen");
        drop(screen);
    }

    #[test]
    fn without_a_card_the_pixels_are_given() {
        let Some(mpv) = film() else { return };
        let signal = Arc::<Signal>::default();
        let shared = Shared {
            easel: Mutex::new(Easel {
                renderer: Renderer::in_memory(&mpv, Arc::clone(&signal)).expect("a renderer"),
                page: None,
                card: None,
                is_broken: false,
            }),
            signal,
            is_over: AtomicBool::new(false),
            is_shown: AtomicBool::new(true),
            is_stale: AtomicBool::new(false),
            frames: AtomicU64::new(0),
            failed: Box::new(|why| panic!("{why}")),
        };
        let screen = Screen {
            shared: Arc::new(shared),
            thread: None,
            why_no_card: Some("a test".to_owned()),
        };
        assert!(screen.fit(64, 48).expect("no surface").is_null());
        play(&mpv);
        let mut pixels = vec![0; 32 * 24 * 4];
        let is_read = until(|| screen.read(&mut pixels, (32, 24)).expect("a picture"));
        assert!(is_read && screen.frames() == 1);
        assert!(pixels.chunks_exact(4).all(|pixel| pixel[3] == 0xFF));
    }
}
