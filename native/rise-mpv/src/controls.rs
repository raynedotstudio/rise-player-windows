//! What the listener changes about the open item: its speed, tracks and timing, how the picture and
//! the subtitles look, and where the sound goes. The names and values mpv has for these are only
//! known here.

use std::path::Path;

use rise_core::media::formats::extension_of;
use rise_core::playback::filters::video_filters;
use rise_core::playback::sphere::View;
use rise_core::settings::subtitles::Style;
use serde::Deserialize;

use crate::meter::lock;
use crate::player::QualityLimit;
use crate::{MpvError, Player, TrackKind};

/// What a track is chosen as.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum TrackUse {
    Audio,
    Subtitles,
    /// A second language, shown with the first.
    SecondSubtitles,
}

impl TrackUse {
    fn property(self) -> &'static str {
        match self {
            Self::Audio => "aid",
            Self::Subtitles => "sid",
            Self::SecondSubtitles => "secondary-sid",
        }
    }

    fn kind(self) -> TrackKind {
        match self {
            Self::Audio => TrackKind::Audio,
            Self::Subtitles | Self::SecondSubtitles => TrackKind::Subtitle,
        }
    }

    /// Both lines of subtitles are moved together.
    fn delay(self) -> &'static str {
        match self {
            Self::Audio => "audio-delay",
            Self::Subtitles | Self::SecondSubtitles => "sub-delay",
        }
    }
}

/// A quality of the open online video.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Deserialize)]
pub struct Chosen {
    pub track: i64,
    pub lines: i64,
}

/// How the picture is changed.
#[derive(Debug, Clone, Default, PartialEq)]
pub struct VideoLook {
    /// Brightness, contrast and so on, by mpv's names. 0 is unchanged.
    pub adjustments: Vec<(String, f64)>,
    pub deinterlace: bool,
    /// Smooths the steps in dark or even areas.
    pub deband: bool,
}

/// How the picture fills the space there is for it.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Fit {
    /// All of it, with bars beside it.
    #[default]
    Fit,
    /// Without bars, so that some of it is cut off.
    Fill,
    /// Without bars, in another shape.
    Stretch,
}

/// What mpv was told last.
#[derive(Debug, Default)]
pub(crate) struct Controls {
    video_filters: String,
    deband: bool,
    draws_subtitles: bool,
    fit: Fit,
    /// A 360° video is shown as seen from its middle.
    looks_around: bool,
    /// The lines of the quality that was chosen for a video. Someone who does that means the next
    /// ones too, for as long as there is this player.
    chosen_lines: Option<i64>,
}

fn picture_format(file: &str) -> &'static str {
    match extension_of(file).as_str() {
        ".jpg" => "jpg",
        ".webp" => "webp",
        _ => "png",
    }
}

fn flag(on: bool) -> &'static str {
    if on {
        "yes"
    } else {
        "no"
    }
}

impl Player {
    fn put(&self, name: &str, value: &str) -> Result<(), MpvError> {
        self.mpv().set_property(name, value)
    }

    /// 1 is the usual speed.
    pub fn set_speed(&self, speed: f64) -> Result<(), MpvError> {
        self.put("speed", &format!("{speed:.2}"))
    }

    /// Has voices keep their pitch at another speed, or not any more. Gives whether they do now.
    pub fn toggle_pitch(&self) -> Result<bool, MpvError> {
        let keeps = !self.mpv().is_set("audio-pitch-correction");
        self.put("audio-pitch-correction", flag(keeps))?;
        Ok(keeps)
    }

    /// Whether the item starts again by itself at its end.
    pub fn set_repeats(&self, on: bool) -> Result<(), MpvError> {
        self.put("loop-file", if on { "inf" } else { "no" })
    }

    pub fn is_muted(&self) -> bool {
        self.mpv().is_set("mute")
    }

    pub fn set_muted(&self, on: bool) -> Result<(), MpvError> {
        self.put("mute", flag(on))
    }

    /// Plays or shows this track, or none. False when the item does not have it any more.
    pub fn choose_track(&self, of: TrackUse, track: Option<i64>) -> Result<bool, MpvError> {
        let Some(id) = track else {
            self.put(of.property(), "no")?;
            return Ok(true);
        };
        let kind = of.kind();
        let is_there = self.tracks().iter().any(|t| t.kind == kind && t.id == id);
        if is_there {
            self.put(of.property(), &id.to_string())?;
        }
        Ok(is_there)
    }

    /// Adds the sound or subtitles in a file to what is open, and chooses them.
    pub fn add_track(&self, of: TrackUse, file: &str) -> Result<(), MpvError> {
        let command = match of {
            TrackUse::Audio => "audio-add",
            TrackUse::Subtitles | TrackUse::SecondSubtitles => "sub-add",
        };
        self.mpv().command(&[command, file, "select"])
    }

    /// Starts one of the listener's own scripts or plugins.
    pub fn load_plugin(&self, file: &str) -> Result<(), MpvError> {
        self.mpv().command(&["load-script", file])
    }

    /// Writes the picture that shows to a file, in the kind its name asks for. False when mpv made
    /// none.
    pub fn save_picture(&self, file: &str) -> Result<bool, MpvError> {
        self.put("screenshot-format", picture_format(file))?;
        self.put("screenshot-png-compression", "0")?;
        self.mpv().command(&["screenshot-to-file", file, "video"])?;
        Ok(Path::new(file).is_file())
    }

    /// How many seconds later than the picture it comes.
    pub fn delay(&self, of: TrackUse) -> f64 {
        self.mpv().number(of.delay()).unwrap_or(0.0)
    }

    pub fn set_delay(&self, of: TrackUse, seconds: f64) -> Result<(), MpvError> {
        self.put(of.delay(), &format!("{seconds:.3}"))
    }

    /// Stops repeating a part of the item.
    pub fn clear_loop(&self) -> Result<(), MpvError> {
        self.put("ab-loop-a", "no")?;
        self.put("ab-loop-b", "no")
    }

    /// Plays through the device with this name, or the usual one when it is empty.
    pub fn set_audio_device(&self, name: &str) -> Result<(), MpvError> {
        self.put("audio-device", if name.is_empty() { "auto" } else { name })
    }

    /// Changes the picture, if this is not how it looks already.
    pub fn set_video_look(&self, look: &VideoLook) -> Result<(), MpvError> {
        let filters = video_filters(&look.adjustments, look.deinterlace);
        let mut told = lock(self.controls());
        if told.video_filters != filters {
            self.put("vf", &filters)?;
            told.video_filters = filters;
        }
        if told.deband != look.deband {
            self.put("deband", flag(look.deband))?;
            told.deband = look.deband;
        }
        Ok(())
    }

    /// Decodes videos with the graphics card where it can.
    pub fn set_hardware_decoding(&self, on: bool) -> Result<(), MpvError> {
        self.put("hwdec", if on { "auto-copy" } else { "no" })
    }

    pub fn set_fit(&self, fit: Fit) -> Result<(), MpvError> {
        let mut told = lock(self.controls());
        told.fit = fit;
        self.put_fit(&told)
    }

    fn put_fit(&self, told: &Controls) -> Result<(), MpvError> {
        self.put("panscan", if told.fit == Fit::Fill { "1" } else { "0" })?;
        // The shader for 360° videos draws the view for the space there is, so it gets all of it.
        let keeps_shape = told.fit != Fit::Stretch && !told.looks_around;
        self.put("keepaspect", flag(keeps_shape))
    }

    /// Shows a 360° video as seen from its middle, with the mpv360 shader in the file `shader`.
    /// `None` shows the picture as it is.
    pub fn look_around(&self, view: Option<View>, shader: &str) -> Result<(), MpvError> {
        let mpv = self.mpv();
        if let Some(view) = view {
            let options = view.shader_options();
            mpv.command(&["change-list", "glsl-shader-opts", "add", &options])?;
        }
        let mut told = lock(self.controls());
        if told.looks_around == view.is_some() {
            return Ok(());
        }
        let change = if view.is_some() { "append" } else { "remove" };
        mpv.command(&["change-list", "glsl-shaders", change, shader])?;
        told.looks_around = view.is_some();
        self.put_fit(&told)
    }

    /// Plays the open online video in this quality from where it is, and the next ones in one with
    /// as many lines. `None` leaves that to `limit`.
    pub fn choose_quality(
        &self,
        quality: Option<Chosen>,
        limit: QualityLimit,
    ) -> Result<(), MpvError> {
        lock(self.controls()).chosen_lines = quality.map(|it| it.lines);
        self.show_quality(quality.map(|it| it.track), limit)
    }

    pub fn is_quality_automatic(&self) -> bool {
        lock(self.controls()).chosen_lines.is_none()
    }

    /// What the listener chose goes before the limit there would be.
    pub(crate) fn limited(&self, limit: QualityLimit) -> QualityLimit {
        let chosen = lock(self.controls()).chosen_lines;
        chosen.map_or(limit, |lines| QualityLimit {
            lines: Some(lines),
            is_of_screen: false,
        })
    }

    pub fn set_subtitle_style(&self, style: &Style) -> Result<(), MpvError> {
        for (name, value) in style.mpv_properties() {
            self.put(name, &value)?;
        }
        Ok(())
    }

    /// Has mpv draw the subtitles that are pictures, and nothing else: a shell draws text itself.
    /// The buttons of a disc's menu light up through its subtitles, so it draws those too. To be
    /// called after another track was chosen, and every now and then.
    pub fn follow_subtitles(&self) -> Result<(), MpvError> {
        let tracks = self.tracks();
        let draws = tracks
            .iter()
            .any(|track| track.selected && track.is_picture)
            || self.disc().is_some_and(|disc| disc.in_menu);
        let mut told = lock(self.controls());
        if told.draws_subtitles != draws {
            self.put("sub-visibility", flag(draws))?;
            told.draws_subtitles = draws;
        }
        Ok(())
    }

    /// How far a stream has come in, in milliseconds from its start. 0 when that is not known.
    pub fn loaded_ms(&self) -> i64 {
        let seconds = self.mpv().number("demuxer-cache-time").unwrap_or(0.0);
        (seconds * 1000.0).max(0.0) as i64
    }
}

#[cfg(test)]
mod tests {
    use super::picture_format;

    #[test]
    fn a_picture_is_of_the_kind_its_name_says() {
        assert_eq!(picture_format("a b.JPG"), "jpg");
        assert_eq!(picture_format("a.webp"), "webp");
        assert_eq!(picture_format("a.bmp"), "png");
        assert_eq!(picture_format("a"), "png");
    }
}
