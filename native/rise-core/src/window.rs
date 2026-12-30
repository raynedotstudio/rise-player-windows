//! What a player's window does by itself, as the listener's settings have it.

use serde::{Deserialize, Serialize};

/// In pixels.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub struct Size {
    pub width: i32,
    pub height: i32,
}

/// No video makes a window smaller than its controls need.
const SMALLEST: Size = Size {
    width: 360,
    height: 300,
};

/// Whether what plays is paused while the window is minimised. `when` is the setting.
pub fn pauses_minimised(when: &str, is_video: bool) -> bool {
    when == "Always" || (when == "Video" && is_video)
}

/// The size of a window for a video: as large as the video itself where the screen has the room.
/// `None` when it stays as it is. `when` is the setting, `room` what the screen has for windows and
/// `frame` what the window has around its contents.
pub fn size_for_video(
    when: &str,
    is_first: bool,
    video: Size,
    room: Size,
    frame: Size,
) -> Option<Size> {
    if when == "never" || (when == "launch" && !is_first) || video.width <= 0 || video.height <= 0 {
        return None;
    }
    let share = |room: i32, frame: i32, video: i32| f64::from(room - frame) / f64::from(video);
    let scale = share(room.width, frame.width, video.width)
        .min(share(room.height, frame.height, video.height))
        .min(1.0);
    #[allow(clippy::cast_possible_truncation)] // It is no larger than the video.
    let scaled = |length: i32| (f64::from(length) * scale).round() as i32;
    Some(Size {
        width: scaled(video.width).max(SMALLEST.width) + frame.width,
        height: scaled(video.height).max(SMALLEST.height) + frame.height,
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    const fn size(width: i32, height: i32) -> Size {
        Size { width, height }
    }

    #[test]
    fn the_setting_says_what_is_paused() {
        assert!(pauses_minimised("Always", false));
        assert!(pauses_minimised("Video", true));
        assert!(!pauses_minimised("Video", false));
        assert!(!pauses_minimised("Never", true));
    }

    #[test]
    fn a_window_takes_the_size_of_its_video_where_it_fits() {
        let fit = |video| size_for_video("always", false, video, size(1920, 1040), size(20, 40));
        assert_eq!(fit(size(1280, 720)), Some(size(1300, 760)));
        assert_eq!(fit(size(3840, 2000)), Some(size(1920, 1030)));
        assert_eq!(fit(size(100, 100)), Some(size(380, 340)));
        assert_eq!(fit(size(0, 100)), None);
    }

    #[test]
    fn it_can_be_for_the_first_video_only_or_for_none() {
        let fit = |when, is_first| {
            let (video, room) = (size(640, 480), size(1920, 1040));
            size_for_video(when, is_first, video, room, size(0, 0)).is_some()
        };
        assert!(fit("launch", true) && !fit("launch", false));
        assert!(!fit("never", true));
    }
}
