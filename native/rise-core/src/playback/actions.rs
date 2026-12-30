//! What can be done with a film or song beyond playing it, and what each needs of the item that is open.
//! The names are the ones the apps have words for.

use serde::Serialize;

/// What an item has, or an action needs, as bits.
pub mod has {
    pub const AUDIO: u32 = 1;
    pub const VIDEO: u32 = 2;
    pub const SUBTITLES: u32 = 4;
    pub const MULTIPLE_AUDIO: u32 = 8;
    pub const MULTIPLE_VIDEO: u32 = 16;
    pub const MULTIPLE_SUBTITLES: u32 = 32;
    pub const CHAPTERS: u32 = 64;
    pub const SEEKABLE: u32 = 128;
}

/// What an item has, in the bits of [`has`], by how many tracks and chapters there are in it.
pub fn features(audio: u32, video: u32, subtitles: u32, chapters: u32, seekable: bool) -> u32 {
    let bits = [
        (audio > 0, has::AUDIO),
        (video > 0, has::VIDEO),
        (subtitles > 0, has::SUBTITLES),
        (audio > 1, has::MULTIPLE_AUDIO),
        (video > 1, has::MULTIPLE_VIDEO),
        (subtitles > 1, has::MULTIPLE_SUBTITLES),
        (chapters > 0, has::CHAPTERS),
        (seekable, has::SEEKABLE),
    ];
    let there = bits.into_iter().filter(|(is_there, _)| *is_there);
    there.fold(0, |all, (_, bit)| all | bit)
}

/// Whether an action can run. While the visualiser shows, the tracks are its own.
pub fn can_run(requires: u32, features: u32, is_visualising: bool) -> bool {
    features & requires == requires && !(is_visualising && requires & has::MULTIPLE_AUDIO != 0)
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
pub struct Action {
    pub group: &'static str,
    pub label: &'static str,
    /// What mpv is told.
    pub command: &'static str,
    /// In the bits of [`has`].
    pub requires: u32,
    /// The shape it gives the picture, for those that do.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub aspect: Option<&'static str>,
}

const ASPECT: &str = "set video-aspect-override ";

/// What mpv is told to give the picture a shape, such as `16:9`.
pub fn aspect_command(shape: &str) -> String {
    format!("{ASPECT}{}", shape.trim())
}

const fn action(
    group: &'static str,
    label: &'static str,
    command: &'static str,
    requires: u32,
) -> Action {
    Action {
        group,
        label,
        command,
        requires,
        aspect: None,
    }
}

const TRACKS: &str = "Tracks and chapters";
const SOUND: &str = "Subtitles and audio";
const PICTURE: &str = "Video adjustments";
const FRAMES: &str = "Frames and repeat";

const RESET_VIDEO: &str = "set brightness 0; set contrast 0; set saturation 0; set gamma 0; \
                           set video-rotate 0; set video-aspect-override -1";

const CHAPTER: u32 = has::CHAPTERS | has::SEEKABLE;
const FRAME: u32 = has::VIDEO | has::SEEKABLE;

#[rustfmt::skip]
const ALL: [Action; 35] = [
    action(TRACKS, "Action_Next_Audio_Track", "cycle aid", has::MULTIPLE_AUDIO),
    action(TRACKS, "Action_Next_Video_Track", "cycle vid", has::MULTIPLE_VIDEO),
    action(TRACKS, "Action_Next_Subtitle_Track", "cycle sid", has::SUBTITLES),
    action(TRACKS, "Action_Previous_Chapter", "add chapter -1", CHAPTER),
    action(TRACKS, "Action_Next_Chapter", "add chapter 1", CHAPTER),
    action(SOUND, "Action_Toggle_Sub_Visibility", "cycle sub-visibility", has::SUBTITLES),
    action(SOUND, "Action_Sub_Earlier", "add sub-delay -0.1", has::SUBTITLES),
    action(SOUND, "Action_Sub_Later", "add sub-delay 0.1", has::SUBTITLES),
    action(SOUND, "Action_Reset_Sub_Delay", "set sub-delay 0", has::SUBTITLES),
    action(SOUND, "Action_Larger_Subs", "add sub-scale 0.1", has::SUBTITLES),
    action(SOUND, "Action_Smaller_Subs", "add sub-scale -0.1", has::SUBTITLES),
    action(SOUND, "Action_Audio_Earlier", "add audio-delay -0.1", has::AUDIO),
    action(SOUND, "Action_Audio_Later", "add audio-delay 0.1", has::AUDIO),
    action(SOUND, "Action_Reset_Audio_Delay", "set audio-delay 0", has::AUDIO),
    action(PICTURE, "Action_Toggle_Deinterlace", "cycle deinterlace", has::VIDEO),
    action(PICTURE, "Action_Toggle_Deband", "cycle deband", has::VIDEO),
    action(PICTURE, "Action_Rotate_Clockwise", "cycle-values video-rotate 90 180 270 0", has::VIDEO),
    action(PICTURE, "Action_Brighter", "add brightness 5", has::VIDEO),
    action(PICTURE, "Action_Darker", "add brightness -5", has::VIDEO),
    action(PICTURE, "Action_More_Contrast", "add contrast 5", has::VIDEO),
    action(PICTURE, "Action_Less_Contrast", "add contrast -5", has::VIDEO),
    action(PICTURE, "Action_More_Saturation", "add saturation 5", has::VIDEO),
    action(PICTURE, "Action_Less_Saturation", "add saturation -5", has::VIDEO),
    action(PICTURE, "Action_More_Gamma", "add gamma 5", has::VIDEO),
    action(PICTURE, "Action_Less_Gamma", "add gamma -5", has::VIDEO),
    action(PICTURE, "Action_Aspect_Auto", "set video-aspect-override -1", has::VIDEO),
    action(PICTURE, "Action_Aspect_16_9", "set video-aspect-override 16:9", has::VIDEO),
    action(PICTURE, "Action_Aspect_4_3", "set video-aspect-override 4:3", has::VIDEO),
    action(PICTURE, "Action_Aspect_21_9", "set video-aspect-override 21:9", has::VIDEO),
    action(PICTURE, "Action_Aspect_1_85_1", "set video-aspect-override 1.85", has::VIDEO),
    action(PICTURE, "Action_Aspect_1_1", "set video-aspect-override 1", has::VIDEO),
    action(PICTURE, "Action_Reset_Video", RESET_VIDEO, has::VIDEO),
    action(FRAMES, "Action_Next_Frame", "frame-step", FRAME),
    action(FRAMES, "Action_Previous_Frame", "frame-back-step", FRAME),
    action(FRAMES, "Action_Set_Ab_Loop", "ab-loop", has::SEEKABLE),
];

/// Every action, in the order menus have them.
pub fn all() -> Vec<Action> {
    let shaped = |action: Action| Action {
        aspect: action.command.strip_prefix(ASPECT),
        ..action
    };
    ALL.into_iter().map(shaped).collect()
}

/// The language of a track when it is one that programs know, such as `en-GB`; empty for anything
/// else. Videos from the internet have all sorts written there.
pub fn language_tag(tag: &str) -> &str {
    let tag = tag.trim();
    let mut parts = tag.split(['-', '_']);
    let is_letters = |part: &str| part.bytes().all(|c| c.is_ascii_alphabetic());
    let is_language = parts
        .next()
        .is_some_and(|part| (2..=8).contains(&part.len()) && is_letters(part));
    let is_rest = parts.all(|part| {
        (1..=8).contains(&part.len()) && part.bytes().all(|c| c.is_ascii_alphanumeric())
    });
    if is_language && is_rest {
        tag
    } else {
        ""
    }
}

/// The size to draw a video at when it is drawn inside something else: its own, or as much of it as
/// fits in full HD.
pub fn drawing_size(width: u32, height: u32) -> (u32, u32) {
    let (width, height) = (f64::from(width.max(1)), f64::from(height.max(1)));
    let scale = (1920.0 / width).min(1080.0 / height).min(1.0);
    let side = |length: f64| (length * scale).round().max(1.0) as u32;
    (side(width), side(height))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn an_action_needs_what_it_works_on() {
        let film = features(2, 1, 0, 3, true);
        let expected =
            has::AUDIO | has::VIDEO | has::MULTIPLE_AUDIO | has::CHAPTERS | has::SEEKABLE;
        assert_eq!(film, expected);
        assert_eq!(features(0, 0, 0, 0, false), 0);
        assert_eq!(
            features(1, 2, 2, 0, false),
            has::AUDIO
                | has::VIDEO
                | has::SUBTITLES
                | has::MULTIPLE_VIDEO
                | has::MULTIPLE_SUBTITLES
        );
        assert!(can_run(CHAPTER, film, false) && can_run(has::MULTIPLE_AUDIO, film, false));
        assert!(!can_run(has::MULTIPLE_AUDIO, film, true) && can_run(FRAME, film, true));
        assert!(!can_run(has::SUBTITLES, film, false));
        assert!(can_run(0, 0, false));
    }

    #[test]
    fn every_action_is_there_once() {
        let all = all();
        let mut labels: Vec<_> = all.iter().map(|action| action.label).collect();
        labels.sort_unstable();
        labels.dedup();
        assert_eq!(labels.len(), all.len());
        let shapes: Vec<_> = all.iter().filter_map(|action| action.aspect).collect();
        assert_eq!(shapes, ["-1", "16:9", "4:3", "21:9", "1.85", "1"]);
        assert_eq!(aspect_command(" 2.4 "), "set video-aspect-override 2.4");
        // Several commands are told apart by one semicolon and a space.
        assert_eq!(RESET_VIDEO.split("; ").count(), 6);
    }

    #[test]
    fn only_languages_are_passed_on() {
        for good in ["en", "eng", " en-GB ", "zh-Hant-TW", "es-419", "pt_BR"] {
            assert_eq!(language_tag(good), good.trim());
        }
        for bad in [
            "",
            "  ",
            "e",
            "en--GB",
            "en-",
            "English (UK)",
            "12",
            "a_very_long_one",
        ] {
            assert_eq!(language_tag(bad), "", "{bad}");
        }
    }

    #[test]
    fn a_large_video_is_drawn_in_full_hd() {
        assert_eq!(drawing_size(1280, 720), (1280, 720));
        assert_eq!(drawing_size(3840, 2160), (1920, 1080));
        assert_eq!(drawing_size(2160, 3840), (608, 1080));
        assert_eq!(drawing_size(0, 0), (1, 1));
        assert_eq!(drawing_size(100_000, 10), (1920, 1));
    }
}
