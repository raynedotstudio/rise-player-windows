//! Writes an item to a file in another format, with an mpv of its own.

use std::ffi::c_void;
use std::fs;
use std::path::Path;

use serde::Deserialize;

use crate::{Event, Mpv, MpvError};

#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Conversion {
    /// What mpv opens.
    pub source: String,
    pub destination: String,
    /// The names FFmpeg has for these.
    pub container: String,
    pub audio_codec: String,
    /// Left out, only the sound is written.
    #[serde(default)]
    pub video_codec: Option<String>,
    #[serde(default)]
    pub is_lossless: bool,
    /// From 0 to 100.
    #[serde(default)]
    pub quality: u32,
    /// Of the sound; 0 goes by `quality`.
    #[serde(default)]
    pub kbps: u32,
    #[serde(default)]
    pub deinterlace: bool,
}

#[derive(Debug, Clone, PartialEq, Eq, thiserror::Error)]
pub enum ConvertError {
    #[error("the conversion was cancelled")]
    Cancelled,
    #[error("Conversion failed: {0}")]
    Failed(String),
}

impl From<MpvError> for ConvertError {
    fn from(error: MpvError) -> Self {
        Self::Failed(error.to_string())
    }
}

/// `highest` at quality 0, falling with `slope`; a lower number is a better picture.
fn picture_quality(quality: u32, highest: f64, slope: f64) -> i64 {
    #[allow(clippy::cast_possible_truncation)] // A number below 100.
    let value = f64::from(quality.min(100)).mul_add(-slope, highest).round() as i64;
    value
}

impl Conversion {
    fn options(&self, output: &str) -> Vec<(&'static str, String)> {
        let mut options = vec![
            ("config", "no".to_owned()),
            ("terminal", "no".to_owned()),
            ("vo", "null".to_owned()),
            ("ao", "null".to_owned()),
            ("o", output.to_owned()),
            // The unfinished file's extension does not say.
            ("of", self.container.clone()),
            ("oac", self.audio_codec.clone()),
        ];
        if let Some(codec) = &self.video_codec {
            options.push(("ovc", codec.clone()));
            let quality = if codec == "libvpx-vp9" {
                format!("crf={},b=0", picture_quality(self.quality, 42.0, 0.24))
            } else {
                let crf = picture_quality(self.quality, 34.0, 0.20);
                format!("crf={crf},preset=medium")
            };
            options.push(("ovcopts", quality));
            if self.deinterlace {
                options.push(("vf", "yadif".to_owned()));
            }
        } else {
            options.push(("vid", "no".to_owned()));
        }
        if !self.is_lossless {
            let kbps = match self.kbps {
                0 => picture_quality(self.quality, 96.0, -2.24),
                kbps => kbps.into(),
            };
            options.push(("oacopts", format!("b={kbps}k")));
        }
        options
    }

    /// Converts, and returns when the file is there. It is written aside first, so one that fails
    /// or is cancelled leaves nothing behind, and a file already there as it was.
    ///
    /// `prepare` gets the `mpv_handle*`, to add streams of the shell's own. `progress` is told how
    /// many hundredths are done, several times a second, and stops it by answering `false`.
    pub fn run(
        &self,
        library: &Path,
        prepare: impl FnOnce(*mut c_void),
        progress: impl FnMut(f64) -> bool,
    ) -> Result<(), ConvertError> {
        let aside = format!("{}.part", self.destination);
        let written = self
            .write(library, &aside, prepare, progress)
            .and_then(|()| {
                fs::rename(&aside, &self.destination)
                    .map_err(|error| ConvertError::Failed(error.to_string()))
            });
        if written.is_err() {
            let _ = fs::remove_file(&aside);
        }
        written
    }

    fn write(
        &self,
        library: &Path,
        output: &str,
        prepare: impl FnOnce(*mut c_void),
        mut progress: impl FnMut(f64) -> bool,
    ) -> Result<(), ConvertError> {
        let options = self.options(output);
        let options: Vec<_> = options.iter().map(|(n, v)| (*n, v.as_str())).collect();
        let mpv = Mpv::new(library, &options, &[])?;
        prepare(mpv.raw_handle());
        mpv.command(&["loadfile", &self.source, "replace"])?;
        let mut done = 0.0;
        loop {
            match mpv.wait_event(0.15) {
                Event::Ended(_) => break,
                Event::Shutdown => {
                    return Err(ConvertError::Failed("the converter stopped".into()));
                }
                Event::Broken(_, error) => return Err(error.into()),
                _ => {}
            }
            done = mpv.number("percent-pos").unwrap_or(done);
            if !progress(done) {
                return Err(ConvertError::Cancelled);
            }
        }
        // The end of the file is written as the player is closed.
        drop(mpv);
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn conversion() -> Conversion {
        Conversion {
            source: "a".into(),
            destination: "b".into(),
            container: "mp4".into(),
            audio_codec: "aac".into(),
            video_codec: Some("libx264".into()),
            is_lossless: false,
            quality: 75,
            kbps: 0,
            deinterlace: true,
        }
    }

    fn value(conversion: &Conversion, name: &str) -> Option<String> {
        let options = conversion.options("out");
        options.into_iter().find(|(n, _)| *n == name).map(|o| o.1)
    }

    #[test]
    fn quality_sets_the_picture_and_the_sound() {
        let video = conversion();
        assert_eq!(
            value(&video, "ovcopts").as_deref(),
            Some("crf=19,preset=medium")
        );
        assert_eq!(value(&video, "oacopts").as_deref(), Some("b=264k"));
        assert_eq!(value(&video, "vf").as_deref(), Some("yadif"));
        let vp9 = Conversion {
            video_codec: Some("libvpx-vp9".into()),
            ..conversion()
        };
        assert_eq!(value(&vp9, "ovcopts").as_deref(), Some("crf=24,b=0"));
        let sound = Conversion {
            video_codec: None,
            is_lossless: true,
            ..conversion()
        };
        assert_eq!(value(&sound, "vid").as_deref(), Some("no"));
        assert_eq!(value(&sound, "oacopts"), None);
    }
}
