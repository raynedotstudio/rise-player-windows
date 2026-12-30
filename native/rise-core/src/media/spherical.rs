//! How a 360° or 180° video is laid out, from what its file says: MP4 `sv3d`, `st3d` and XMP, or
//! Matroska's projection. Reads at most a bounded part of the file.

use std::fs::File;
use std::io::{BufReader, Read, Seek, SeekFrom};
use std::path::Path;

use serde::{Deserialize, Serialize};

const MAX_CONTAINER_BOX: u64 = 32 << 20;
const MATROSKA_HEADER_BYTES: u64 = 1 << 20;
const CHUNK_SIZE: usize = 64 * 1024;
/// How much around a marker is read. All of what these say about a video fits in it.
const DETAILS_BYTES: u64 = 4096;

const XMP_SPHERICAL: &[u8] = b"<GSpherical:Spherical>true";

/// How the picture of a 360° or 180° video is laid out. A 3D one has a picture for each eye.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Layout {
    /// All around, for both eyes.
    #[default]
    Full,
    FullTopBottom,
    FullSideBySide,
    /// Only what is in front, for both eyes.
    Half,
    HalfSideBySide,
    /// As a round lens sees it.
    FisheyeSideBySide,
    /// The six sides of a cube, as YouTube sends them.
    Cubemap,
}

impl Layout {
    /// Whether each eye has a picture of its own.
    pub fn is_3d(self) -> bool {
        matches!(
            self,
            Self::FullTopBottom
                | Self::FullSideBySide
                | Self::HalfSideBySide
                | Self::FisheyeSideBySide
        )
    }

    /// Whether there is nothing behind the viewer.
    pub fn is_half(self) -> bool {
        matches!(
            self,
            Self::Half | Self::HalfSideBySide | Self::FisheyeSideBySide
        )
    }

    fn of(is_half: bool, eyes: Eyes) -> Self {
        match (is_half, eyes) {
            (false, Eyes::Both) => Self::Full,
            (false, Eyes::TopBottom) => Self::FullTopBottom,
            (false, Eyes::SideBySide) => Self::FullSideBySide,
            (true, Eyes::SideBySide) => Self::HalfSideBySide,
            (true, _) => Self::Half,
        }
    }
}

/// How the pictures for the two eyes share a frame.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Eyes {
    Both,
    TopBottom,
    SideBySide,
}

/// The layout of the video in a file. `None` for an ordinary video, and for one that cannot be read.
pub fn layout_of(path: &Path) -> Option<Layout> {
    let extension = super::formats::extension_of(&path.to_string_lossy());
    let file = File::open(path).ok()?;
    let length = file.metadata().ok()?.len();
    read_layout(&mut BufReader::new(file), length, &extension)
}

fn read_layout<R: Read + Seek>(reader: &mut R, length: u64, extension: &str) -> Option<Layout> {
    match extension.to_ascii_lowercase().as_str() {
        ".mkv" | ".webm" => {
            matroska_layout(&mut Part::new(reader, 0, length.min(MATROSKA_HEADER_BYTES)))
        }
        ".mp4" | ".m4v" | ".mov" => mp4_layout(reader, length),
        _ => None,
    }
}

fn mp4_layout<R: Read + Seek>(reader: &mut R, length: u64) -> Option<Layout> {
    let mut header = [0u8; 16];
    let mut offset: u64 = 0;
    while offset + 8 <= length {
        reader.seek(SeekFrom::Start(offset)).ok()?;
        reader.read_exact(&mut header[..8]).ok()?;
        let mut size = u64::from(big_endian(&header, 0)?);
        let mut header_size: u64 = 8;
        if size == 1 {
            reader.read_exact(&mut header[8..]).ok()?;
            size = u64::from(big_endian(&header, 8)?) << 32 | u64::from(big_endian(&header, 12)?);
            header_size = 16;
        } else if size == 0 {
            size = length - offset;
        }
        if size < header_size {
            return None;
        }
        size = size.min(length - offset);
        let payload = size - header_size;
        if matches!(&header[4..8], b"moov" | b"uuid") && payload <= MAX_CONTAINER_BOX {
            let mut part = Part::new(reader, offset + header_size, payload);
            if let Some(layout) = box_layout(&mut part).or_else(|| xmp_layout(&mut part)) {
                return Some(layout);
            }
        }
        offset += size;
    }
    None
}

/// Reads the `sv3d` box, which only a 360° video has. A `st3d` alone is an ordinary 3D film.
fn box_layout<R: Read + Seek>(part: &mut Part<'_, R>) -> Option<Layout> {
    let sphere = part.after(b"sv3d")?;
    let eyes = match part.after(b"st3d").and_then(|bytes| bytes.get(4).copied()) {
        Some(1) => Eyes::TopBottom,
        Some(2) => Eyes::SideBySide,
        _ => Eyes::Both,
    };
    if place_of(&sphere, b"cbmp").is_some() {
        return Some(Layout::Cubemap);
    }
    // VR180 cameras write their lens as a mesh.
    let is_half = if place_of(&sphere, b"mshp").is_some() {
        eyes == Eyes::SideBySide
    } else {
        place_of(&sphere, b"equi").is_some_and(|at| crops_the_back(&sphere[at + 4..]))
    };
    Some(Layout::of(is_half, eyes))
}

/// Whether an equirectangular projection leaves out what is behind. After a version come the parts
/// that are cut off at the top, bottom, left and right, each as a fraction of 2³².
fn crops_the_back(projection: &[u8]) -> bool {
    let side = |at| big_endian(projection, at).map_or(0, u64::from);
    side(12) + side(16) >= u64::from(u32::MAX) / 5 * 2
}

/// Reads the XMP that older tools write.
fn xmp_layout<R: Read + Seek>(part: &mut Part<'_, R>) -> Option<Layout> {
    let text = part.around(XMP_SPHERICAL)?;
    let text = String::from_utf8_lossy(&text);
    let value = |name: &str| {
        let (_, rest) = text.split_once(&format!("<GSpherical:{name}>"))?;
        Some(rest.split_once('<')?.0.trim())
    };
    let eyes = match value("StereoMode") {
        Some("top-bottom") => Eyes::TopBottom,
        Some("left-right") => Eyes::SideBySide,
        _ => Eyes::Both,
    };
    let pixels = |name| value(name)?.parse::<f64>().ok();
    let shown = pixels("CroppedAreaImageWidthPixels");
    let whole = pixels("FullPanoWidthPixels");
    let is_half = shown
        .zip(whole)
        .is_some_and(|(shown, whole)| shown > 0.0 && shown <= whole * 0.6);
    Some(Layout::of(is_half, eyes))
}

fn matroska_layout<R: Read + Seek>(part: &mut Part<'_, R>) -> Option<Layout> {
    // ProjectionType, a number of one byte.
    let kind = *part.after(&[0x76, 0x71, 0x81])?.first()?;
    // StereoMode, likewise.
    let eyes = match part.after(&[0x53, 0xB8, 0x81]).as_deref() {
        Some([1 | 11, ..]) => Eyes::SideBySide,
        Some([2 | 3, ..]) => Eyes::TopBottom,
        _ => Eyes::Both,
    };
    match kind {
        // ProjectionPrivate has what the MP4 box has.
        1 => {
            let projection = part.after(&[0x76, 0x72, 0x94]);
            let is_half = projection.is_some_and(|bytes| crops_the_back(&bytes));
            Some(Layout::of(is_half, eyes))
        }
        2 => Some(Layout::Cubemap),
        3 => Some(Layout::of(eyes == Eyes::SideBySide, eyes)),
        _ => None,
    }
}

fn big_endian(bytes: &[u8], at: usize) -> Option<u32> {
    let bytes = bytes.get(at..at + 4)?;
    Some(u32::from_be_bytes(bytes.try_into().ok()?))
}

fn place_of(bytes: &[u8], marker: &[u8]) -> Option<usize> {
    bytes.windows(marker.len()).position(|w| w == marker)
}

/// A part of a file that is searched without reading all of it at once.
struct Part<'a, R> {
    reader: &'a mut R,
    start: u64,
    end: u64,
}

impl<'a, R: Read + Seek> Part<'a, R> {
    fn new(reader: &'a mut R, start: u64, length: u64) -> Self {
        Self {
            reader,
            start,
            end: start + length,
        }
    }

    /// What comes right after a marker.
    fn after(&mut self, marker: &[u8]) -> Option<Vec<u8>> {
        let start = self.find(marker)? + marker.len() as u64;
        self.read(start, start + DETAILS_BYTES)
    }

    /// What is on both sides of a marker.
    fn around(&mut self, marker: &[u8]) -> Option<Vec<u8>> {
        let at = self.find(marker)?;
        self.read(at.saturating_sub(DETAILS_BYTES), at + DETAILS_BYTES)
    }

    fn read(&mut self, from: u64, to: u64) -> Option<Vec<u8>> {
        let (from, to) = (from.max(self.start), to.min(self.end));
        let mut bytes = Vec::new();
        self.reader.seek(SeekFrom::Start(from)).ok()?;
        let mut part = self.reader.by_ref().take(to.saturating_sub(from));
        part.read_to_end(&mut bytes).ok()?;
        Some(bytes)
    }

    /// Where in the file a marker is. Chunks overlap, so one on the edge between two is found too.
    fn find(&mut self, marker: &[u8]) -> Option<u64> {
        let mut at = self.start;
        while at < self.end {
            let bytes = self.read(at, at + CHUNK_SIZE as u64)?;
            if let Some(place) = place_of(&bytes, marker) {
                return Some(at + place as u64);
            }
            if bytes.len() < CHUNK_SIZE {
                return None;
            }
            at += (CHUNK_SIZE - marker.len() + 1) as u64;
        }
        None
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn layout(data: &[u8], extension: &str) -> Option<Layout> {
        read_layout(
            &mut std::io::Cursor::new(data),
            data.len() as u64,
            extension,
        )
    }

    fn boxed(kind: &[u8; 4], payload: &[u8]) -> Vec<u8> {
        let length = (8 + payload.len()) as u32;
        [&length.to_be_bytes()[..], kind, payload].concat()
    }

    fn mp4(kind: &[u8; 4], payload: &[u8]) -> Vec<u8> {
        [boxed(b"ftyp", b"isom"), boxed(kind, payload)].concat()
    }

    fn projection(left: u32, right: u32) -> Vec<u8> {
        [0, 0, 0, left, right].map(u32::to_be_bytes).concat()
    }

    fn stereo(mode: u8) -> Vec<u8> {
        boxed(b"st3d", &[0, 0, 0, 0, mode])
    }

    const QUARTER: u32 = u32::MAX / 4;

    #[test]
    fn an_mp4_says_how_it_is_laid_out() {
        let sphere = |of: &[u8]| boxed(b"sv3d", &boxed(b"proj", of));
        let whole = sphere(&boxed(b"equi", &projection(0, 0)));
        let front = sphere(&boxed(b"equi", &projection(QUARTER, QUARTER)));
        let lens = sphere(&boxed(b"mshp", &[0; 8]));
        let cube = sphere(&boxed(b"cbmp", &[0; 8]));
        for (parts, expected) in [
            ([vec![], whole.clone()], Layout::Full),
            ([stereo(0), whole.clone()], Layout::Full),
            ([stereo(1), whole.clone()], Layout::FullTopBottom),
            ([stereo(2), whole], Layout::FullSideBySide),
            ([stereo(0), front.clone()], Layout::Half),
            ([stereo(2), front], Layout::HalfSideBySide),
            ([stereo(2), lens], Layout::HalfSideBySide),
            ([vec![], cube], Layout::Cubemap),
        ] {
            let moov = boxed(b"trak", &boxed(b"avc1", &parts.concat()));
            assert_eq!(layout(&mp4(b"moov", &moov), ".mp4"), Some(expected));
        }
    }

    #[test]
    fn older_tools_write_it_as_text() {
        let text = |more: &str| {
            let text = format!("{more}<GSpherical:Spherical>true</GSpherical:Spherical>{more}");
            layout(&mp4(b"uuid", text.as_bytes()), ".MP4")
        };
        assert_eq!(text(""), Some(Layout::Full));
        let stereo = "<GSpherical:StereoMode>top-bottom</GSpherical:StereoMode>";
        assert_eq!(text(stereo), Some(Layout::FullTopBottom));
        let cropped =
            "<GSpherical:CroppedAreaImageWidthPixels>1920</GSpherical:CroppedAreaImageWidthPixels>\
            <GSpherical:FullPanoWidthPixels>3840</GSpherical:FullPanoWidthPixels>";
        assert_eq!(text(cropped), Some(Layout::Half));
    }

    #[test]
    fn matroska_says_how_it_is_laid_out() {
        let file = |kind: u8, stereo: u8, sides: u32| {
            let mut file = vec![0x1A, 0x45, 0xDF, 0xA3, 0x53, 0xB8, 0x81, stereo];
            file.extend([0x76, 0x71, 0x81, kind, 0x76, 0x72, 0x94]);
            file.extend(projection(sides, sides));
            layout(&file, ".webm")
        };
        assert_eq!(file(0, 1, 0), None);
        assert_eq!(file(1, 0, 0), Some(Layout::Full));
        assert_eq!(file(1, 3, 0), Some(Layout::FullTopBottom));
        assert_eq!(file(1, 1, QUARTER), Some(Layout::HalfSideBySide));
        assert_eq!(file(2, 0, 0), Some(Layout::Cubemap));
        assert_eq!(file(3, 1, 0), Some(Layout::HalfSideBySide));
    }

    #[test]
    fn an_ordinary_video_is_left_alone() {
        // A 3D film, and a marker that is only part of the picture.
        assert_eq!(layout(&mp4(b"moov", &stereo(2)), ".mp4"), None);
        assert_eq!(layout(&mp4(b"mdat", b"sv3d"), ".mp4"), None);
        assert_eq!(layout(&mp4(b"moov", b"sv3d"), ".avi"), None);
        assert_eq!(layout(&[0, 0, 0, 3, b'm', b'o', b'o', b'v'], ".mp4"), None);
        assert_eq!(layout_of(Path::new("gone.mp4")), None);
    }

    #[test]
    fn a_marker_is_found_across_chunks() {
        for before in [CHUNK_SIZE - 2, CHUNK_SIZE, 2 * CHUNK_SIZE - 5] {
            let moov = [vec![0; before], b"sv3d".to_vec()].concat();
            assert_eq!(layout(&mp4(b"moov", &moov), ".mov"), Some(Layout::Full));
        }
    }
}
