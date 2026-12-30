//! Writes an item to a file in another format, with an mpv of its own.

use std::fs;
use std::path::Path;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};

use rise_core::text::same_ignoring_case;
use serde::Deserialize;

use crate::{stream, Event, Mpv, MpvError};

/// As an extension asks for one. The format is one that `rise_core::convert` offers.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct ConvertRequest {
    pub source_path: String,
    pub destination_path: String,
    pub profile: ConvertProfile,
    pub quality_percent: u32,
    pub deinterlace: bool,
}

#[derive(Debug, Clone, Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct ConvertProfile {
    pub container_format: String,
    pub audio_codec: String,
    pub video_codec: Option<String>,
    pub is_video_output: bool,
    pub is_lossless: bool,
}

impl From<ConvertRequest> for Conversion {
    fn from(request: ConvertRequest) -> Self {
        let profile = request.profile;
        Self {
            source: request.source_path,
            destination: request.destination_path,
            container: profile.container_format,
            audio_codec: profile.audio_codec,
            video_codec: profile.video_codec.filter(|_| profile.is_video_output),
            is_lossless: profile.is_lossless,
            quality: request.quality_percent,
            kbps: 0,
            deinterlace: request.deinterlace,
        }
    }
}

/// The conversions there are, by what they convert, and whether each is to stop.
static JOBS: Mutex<Vec<(String, Arc<AtomicBool>)>> = Mutex::new(Vec::new());

fn jobs() -> MutexGuard<'static, Vec<(String, Arc<AtomicBool>)>> {
    JOBS.lock().unwrap_or_else(PoisonError::into_inner)
}

/// A conversion that [`stop_converting`] can stop, from when this is made.
#[derive(Debug)]
pub struct ConversionJob {
    conversion: Conversion,
    is_stopped: Arc<AtomicBool>,
}

impl ConversionJob {
    pub fn new(conversion: Conversion) -> Self {
        let is_stopped = Arc::default();
        jobs().push((conversion.source.clone(), Arc::clone(&is_stopped)));
        Self {
            conversion,
            is_stopped,
        }
    }

    /// As [`Conversion::run`].
    pub fn run(
        &self,
        library: &Path,
        mut progress: impl FnMut(f64) -> bool,
    ) -> Result<(), ConvertError> {
        if self.is_stopped() {
            return Err(ConvertError::Cancelled);
        }
        let tell = |percent| progress(percent) && !self.is_stopped();
        self.conversion.run(library, tell)
    }

    fn is_stopped(&self) -> bool {
        self.is_stopped.load(Ordering::Relaxed)
    }
}

impl Drop for ConversionJob {
    fn drop(&mut self) {
        jobs().retain(|(_, job)| !Arc::ptr_eq(job, &self.is_stopped));
    }
}

/// Stops the conversions of `source`. Does nothing when there are none.
pub fn stop_converting(source: &str) {
    for (path, is_stopped) in jobs().iter() {
        if same_ignoring_case(path, source) {
            is_stopped.store(true, Ordering::Relaxed);
        }
    }
}

#[derive(Debug, Clone)]
pub struct Conversion {
    /// What mpv opens.
    pub source: String,
    pub destination: String,
    /// The names FFmpeg has for these.
    pub container: String,
    pub audio_codec: String,
    /// Left out, only the sound is written.
    pub video_codec: Option<String>,
    pub is_lossless: bool,
    /// From 0 to 100.
    pub quality: u32,
    /// Of the sound; 0 goes by `quality`.
    pub kbps: u32,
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
    /// `progress` is told how many hundredths are done, several times a second, and stops it by
    /// answering `false`.
    pub fn run(
        &self,
        library: &Path,
        progress: impl FnMut(f64) -> bool,
    ) -> Result<(), ConvertError> {
        let aside = format!("{}.part", self.destination);
        let written = self.write(library, &aside, progress).and_then(|()| {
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
        mut progress: impl FnMut(f64) -> bool,
    ) -> Result<(), ConvertError> {
        let options = self.options(output);
        let options: Vec<_> = options.iter().map(|(n, v)| (*n, v.as_str())).collect();
        let mpv = Mpv::new(library, &options, &[])?;
        mpv.command(&["loadfile", &stream::address_for(&self.source), "replace"])?;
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
    fn a_request_says_what_is_written() {
        let read = |json: &str| {
            Conversion::from(serde_json::from_str::<ConvertRequest>(json).expect("json"))
        };
        let film = read(
            r#"{"sourcePath":"a.avi","destinationPath":"a.mp4","qualityPercent":75,"deinterlace":true,
                "profile":{"name":"x","extension":".mp4","containerFormat":"mp4","videoCodec":"libx264",
                           "audioCodec":"aac","isVideoOutput":true,"isLossless":false}}"#,
        );
        assert_eq!(
            (film.source.as_str(), film.destination.as_str()),
            ("a.avi", "a.mp4")
        );
        assert_eq!(film.options("out"), conversion().options("out"));
        let sound =
            read(r#"{"sourcePath":"a","profile":{"videoCodec":"libx264","isLossless":true}}"#);
        assert!(sound.video_codec.is_none() && sound.is_lossless);
    }

    #[test]
    fn a_conversion_is_stopped_by_what_it_converts() {
        let job = |source: &str| {
            ConversionJob::new(Conversion {
                source: source.into(),
                ..conversion()
            })
        };
        let (first, other) = (job("C:/stop me.flac"), job("C:/other.flac"));
        stop_converting("c:/Stop me.flac");
        assert!(first.is_stopped() && !other.is_stopped());
        // It never gets to look for mpv.
        let stopped = first.run(Path::new("none"), |_| true);
        assert_eq!(stopped, Err(ConvertError::Cancelled));
        drop(first);
        assert!(
            !job("C:/stop me.flac").is_stopped(),
            "a new one is not stopped"
        );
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
