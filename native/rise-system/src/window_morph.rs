//! Turns the app's window into its small one, and back, in one movement. A window that gets another
//! size and other content in each frame flickers, as the two are never drawn together. So this shows
//! pictures of the window before and after instead, and hides the window itself until they are done.
//! They move on a thread of their own, which nothing the app is busy with can hold up.
//!
//! What both have in common, the cover or the video, is the hero: it goes from its place in the one
//! picture to its place in the other, and everything else moves along with it.

use serde::Deserialize;

/// An area in pixels.
#[derive(Clone, Copy, Debug, Default, Deserialize, PartialEq)]
pub struct Area {
    pub x: f64,
    pub y: f64,
    pub width: f64,
    pub height: f64,
}

/// Puts a picture of the window in its place. The window can then change without being seen.
/// `hero` is within the window's content. `false` means that there is no picture, and that the
/// window has to do without.
pub fn begin(window: i64, hero: Area) -> bool {
    #[cfg(windows)]
    return windows::begin(window as isize, hero);
    #[cfg(not(windows))]
    {
        let _ = (window, hero);
        false
    }
}

/// The window has its new place and size, but perhaps not its new content. `hero` is where that
/// will have it. A window that gets smaller starts moving now.
pub fn go(hero: Area) {
    #[cfg(windows)]
    windows::go(hero);
    #[cfg(not(windows))]
    let _ = hero;
}

/// The window shows its new content.
pub fn arrive(hero: Area) {
    #[cfg(windows)]
    windows::arrive(hero);
    #[cfg(not(windows))]
    let _ = hero;
}

/// Shows the window itself again at once.
pub fn finish() {
    #[cfg(windows)]
    windows::finish();
}

#[cfg(windows)]
mod windows;

/// Where the two pictures are at each moment.
#[cfg(any(windows, test))]
mod path {
    use super::Area;

    pub const MOVE_MS: f64 = 380.0;
    const FADE_MS: f64 = 180.0;

    impl Area {
        pub fn towards(self, to: Area, part: f64) -> Area {
            let between = |from: f64, to: f64| from + (to - from) * part;
            Area {
                x: between(self.x, to.x),
                y: between(self.y, to.y),
                width: between(self.width, to.width),
                height: between(self.height, to.height),
            }
        }

        pub fn size(self) -> f64 {
            self.width * self.height
        }

        pub fn moved(self, x: f64, y: f64) -> Area {
            Area {
                x: self.x + x,
                y: self.y + y,
                ..self
            }
        }
    }

    /// The window at one end of the way, on the screen.
    #[derive(Clone, Copy, Debug)]
    pub struct End {
        pub window: Area,
        pub hero: Area,
        #[cfg_attr(not(windows), allow(dead_code))]
        pub corner: f64,
    }

    /// How a picture lies on the screen: its top left corner and how much larger it is drawn.
    #[derive(Clone, Copy, Debug, PartialEq)]
    pub struct Placed {
        pub x: f64,
        pub y: f64,
        pub scale_x: f64,
        pub scale_y: f64,
    }

    /// Quick to leave, and gently to a stop.
    pub fn eased(ms: f64) -> f64 {
        let left = 1.0 - (ms / MOVE_MS).clamp(0.0, 1.0);
        1.0 - left.powi(4)
    }

    /// How much there is to see of the small window's picture, which lies on the full one's.
    /// `ms` counts from when both are there.
    pub fn small_opacity(ms: f64, shrinks: bool) -> f64 {
        let part = (ms / FADE_MS).clamp(0.0, 1.0);
        let smooth = part * part * (3.0 - 2.0 * part);
        if shrinks {
            smooth
        } else {
            1.0 - smooth
        }
    }

    /// Lays a picture so that its hero covers `hero`.
    pub fn place(end: &End, hero: Area) -> Placed {
        let scale_x = hero.width / end.hero.width.max(1.0);
        let scale_y = hero.height / end.hero.height.max(1.0);
        Placed {
            x: hero.x - (end.hero.x - end.window.x) * scale_x,
            y: hero.y - (end.hero.y - end.window.y) * scale_y,
            scale_x,
            scale_y,
        }
    }
}

#[cfg(test)]
mod tests {
    use super::path::*;
    use super::Area;

    fn area(x: f64, y: f64, width: f64, height: f64) -> Area {
        Area {
            x,
            y,
            width,
            height,
        }
    }

    #[test]
    fn the_pictures_start_and_end_exactly_on_the_window() {
        let full = End {
            window: area(100.0, 50.0, 1400.0, 900.0),
            hero: area(500.0, 300.0, 320.0, 320.0),
            corner: 8.0,
        };
        let small = End {
            window: area(1500.0, 700.0, 360.0, 680.0),
            hero: area(1500.0, 700.0, 360.0, 360.0),
            corner: 8.0,
        };
        for (end, part) in [(full, 0.0), (small, 1.0)] {
            let hero = full.hero.towards(small.hero, part);
            let placed = place(&end, hero);
            assert_eq!((placed.x, placed.y), (end.window.x, end.window.y));
            assert_eq!((placed.scale_x, placed.scale_y), (1.0, 1.0));
        }
    }

    #[test]
    fn the_full_picture_always_fills_the_window() {
        let full = End {
            window: area(0.0, 0.0, 1400.0, 900.0),
            hero: area(540.0, 290.0, 320.0, 320.0),
            corner: 8.0,
        };
        let small = End {
            window: area(1000.0, 500.0, 360.0, 360.0),
            hero: area(1000.0, 500.0, 360.0, 360.0),
            corner: 8.0,
        };
        for step in 0..=20 {
            let part = f64::from(step) / 20.0;
            let window = full.window.towards(small.window, part);
            let placed = place(&full, full.hero.towards(small.hero, part));
            assert!(placed.x <= window.x + 0.01 && placed.y <= window.y + 0.01);
            assert!(placed.x + 1400.0 * placed.scale_x >= window.x + window.width - 0.01);
            assert!(placed.y + 900.0 * placed.scale_y >= window.y + window.height - 0.01);
        }
    }

    #[test]
    fn the_small_picture_comes_in_and_goes_away() {
        assert_eq!(small_opacity(0.0, true), 0.0);
        assert_eq!(small_opacity(MOVE_MS, true), 1.0);
        assert_eq!(small_opacity(0.0, false), 1.0);
        assert_eq!(small_opacity(MOVE_MS, false), 0.0);
        assert_eq!((eased(0.0), eased(MOVE_MS)), (0.0, 1.0));
    }
}
