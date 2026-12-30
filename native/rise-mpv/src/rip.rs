//! Copies an audio CD's tracks to files, and tags them.

use std::fs;
use std::path::Path;

use rise_core::cd_rip::{plan, Track};
use rise_core::media::tags::{write_media_tags, TagEdit};
use serde::Deserialize;

use crate::{Conversion, ConvertError};

#[derive(Debug, Clone, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct RipTrack {
    pub number: u32,
    pub title: String,
    pub artist: String,
    /// What mpv opens.
    pub path: String,
}

/// A disc to copy, and how.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Rip {
    pub folder: String,
    /// The name of a format in `rise_core::cd_rip`.
    pub format: String,
    pub kbps: u32,
    pub title: String,
    pub artist: String,
    pub genre: String,
    pub year: u32,
    pub tracks: Vec<RipTrack>,
}

impl Rip {
    /// Copies every track, and returns when the last file is there. When it fails or is stopped,
    /// the tracks that were done stay.
    ///
    /// `progress` is told the position of the track being copied and how many hundredths of the disc
    /// are done, several times a second, and stops it by answering `false`.
    pub fn run(
        &self,
        library: &Path,
        cover: &[u8],
        progress: impl FnMut(usize, f64) -> bool,
    ) -> Result<(), ConvertError> {
        self.run_with(cover, progress, |conversion, progress| {
            conversion.run(library, progress)
        })
    }

    fn run_with(
        &self,
        cover: &[u8],
        mut progress: impl FnMut(usize, f64) -> bool,
        convert: impl Fn(&Conversion, &mut dyn FnMut(f64) -> bool) -> Result<(), ConvertError>,
    ) -> Result<(), ConvertError> {
        let failed = |error: std::io::Error| ConvertError::Failed(error.to_string());
        fs::create_dir_all(&self.folder).map_err(failed)?;
        let named = |track: &RipTrack| Track {
            number: track.number,
            title: track.title.clone(),
        };
        let tracks: Vec<Track> = self.tracks.iter().map(named).collect();
        let plan = plan(&tracks, &self.format, self.kbps);
        #[allow(clippy::cast_precision_loss)] // A disc has at most 99.
        let percent = |done: usize, of_next: f64| {
            (done as f64 * 100.0 + of_next.clamp(0.0, 100.0)) / self.tracks.len() as f64
        };
        for (at, (track, file)) in self.tracks.iter().zip(&plan.files).enumerate() {
            if !progress(at, percent(at, 0.0)) {
                return Err(ConvertError::Cancelled);
            }
            let destination = Path::new(&self.folder).join(file);
            let conversion = Conversion {
                source: track.path.clone(),
                destination: destination.to_string_lossy().into_owned(),
                container: plan.container.to_owned(),
                audio_codec: plan.audio_codec.to_owned(),
                video_codec: None,
                is_lossless: plan.is_lossless,
                quality: 0,
                kbps: plan.kbps,
                deinterlace: false,
            };
            convert(&conversion, &mut |done| progress(at, percent(at, done)))?;
            // The music is there, which matters more than what it is called.
            let _ = write_media_tags(&destination, &self.tags_of(track), Some(cover));
        }
        if let Some(last) = self.tracks.len().checked_sub(1) {
            progress(last, 100.0);
        }
        Ok(())
    }

    fn tags_of(&self, track: &RipTrack) -> TagEdit {
        TagEdit {
            title: Some(track.title.clone()),
            artist: Some(track.artist.clone()),
            album: Some(self.title.clone()),
            album_artist: Some(self.artist.clone()),
            genre: Some(self.genre.clone()),
            track_number: track.number,
            track_count: u32::try_from(self.tracks.len()).unwrap_or_default(),
            year: self.year,
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::cell::RefCell;
    use std::path::PathBuf;

    fn folder(name: &str) -> PathBuf {
        std::env::temp_dir().join(format!("rise-rip-{name}-{}", std::process::id()))
    }

    fn rip(folder: &Path) -> Rip {
        let track = |number, title: &str| RipTrack {
            number,
            title: title.into(),
            path: format!("cdda://?device=E:&track={number}"),
            ..RipTrack::default()
        };
        Rip {
            folder: folder.join("Album").to_string_lossy().into_owned(),
            format: "FLAC".into(),
            tracks: vec![track(1, "One"), track(2, "Two")],
            ..Rip::default()
        }
    }

    #[test]
    fn each_track_is_a_part_of_the_whole() {
        let folder = folder("parts");
        let (told, made) = (RefCell::new(Vec::new()), RefCell::new(Vec::new()));
        let tell = |track, percent| {
            told.borrow_mut().push((track, percent));
            true
        };
        let convert = |conversion: &Conversion, progress: &mut dyn FnMut(f64) -> bool| {
            made.borrow_mut().push(conversion.destination.clone());
            assert!(progress(50.0));
            Ok(())
        };
        rip(&folder).run_with(&[], tell, convert).unwrap();
        let expected = [(0, 0.0), (0, 25.0), (1, 50.0), (1, 75.0), (1, 100.0)];
        assert_eq!(told.into_inner(), expected);
        assert!(made.borrow()[1].ends_with("02 - Two.flac"));
        fs::remove_dir_all(&folder).unwrap();
    }

    #[test]
    fn it_stops_before_the_next_track() {
        let folder = folder("stop");
        let made = RefCell::new(0);
        let convert = |_: &Conversion, _: &mut dyn FnMut(f64) -> bool| {
            *made.borrow_mut() += 1;
            Ok(())
        };
        let stopped = rip(&folder).run_with(&[], |track, _| track == 0, convert);
        assert_eq!(stopped, Err(ConvertError::Cancelled));
        assert_eq!(made.into_inner(), 1);
        fs::remove_dir_all(&folder).unwrap();
    }
}
