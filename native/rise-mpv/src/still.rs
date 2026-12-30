//! A small still of a video, for systems that make none themselves.

use std::path::Path;

use rise_core::pictures;
use rise_core::streaming::client::NoStill;

use crate::video_loop::{library, VideoLoop};
use crate::MpvError;

/// Past the black that many films start with.
const PLACE: &str = "10%";
/// The shorter side.
const LENGTH: u32 = 256;

/// The content of a JPEG file. Blocks while the video is opened.
pub fn of(video: &Path) -> Result<Vec<u8>, NoStill> {
    still(&library(), video)
        .ok()
        .flatten()
        .ok_or(NoStill::Never)
}

fn still(library: &Path, video: &Path) -> Result<Option<Vec<u8>>, MpvError> {
    let mut film = VideoLoop::open_at(library, &video.to_string_lossy(), PLACE)?;
    let (width, height) = film.size();
    let mut frame = vec![0; width as usize * height as usize * 4];
    film.next(&mut frame)?;
    let pixels: Vec<u32> = frame
        .chunks_exact(4)
        .map(|p| u32::from_le_bytes([p[0], p[1], p[2], p[3]]))
        .collect();
    let whole = pictures::jpeg(&pixels, width, height);
    Ok(whole.map(|whole| pictures::small_copy(&whole, LENGTH).unwrap_or(whole)))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_film_has_a_still() {
        let Some(library) = crate::stream::tests::library() else {
            return;
        };
        let film = Path::new(env!("CARGO_MANIFEST_DIR")).join("tests/five-greys.mp4");
        let still = still(&library, &film).expect("a film").expect("a still");
        assert!(still.starts_with(b"\xFF\xD8"));
        VideoLoop::open_at(&library, "no such film.mp4", PLACE).expect_err("no film");
    }
}
