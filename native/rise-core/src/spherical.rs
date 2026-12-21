use std::fs::File;
use std::io::{BufReader, Read, Seek, SeekFrom};
use std::path::Path;

const MAX_CONTAINER_BOX: u64 = 32 << 20;
const MATROSKA_HEADER_BYTES: usize = 1 << 20;
const CHUNK_SIZE: usize = 64 * 1024;

const MARKER_SV3D: &[u8] = b"sv3d";
const MARKER_ST3D: &[u8] = b"st3d";
const MARKER_GSPHERICAL: &[u8] = b"<GSpherical:Spherical>true";
const MARKER_MKV_PROJECTION: &[u8] = &[0x76, 0x71, 0x81, 0x01];

const MP4_SPHERICAL_MARKERS: &[&[u8]] = &[MARKER_SV3D, MARKER_ST3D, MARKER_GSPHERICAL];
const MKV_SPHERICAL_MARKERS: &[&[u8]] = &[MARKER_MKV_PROJECTION];

/// Detects 360-degree (spherical) video from container metadata only.
pub fn is_spherical_file(path: &Path) -> bool {
    let Some(ext) = path.extension().and_then(|e| e.to_str()) else {
        return false;
    };
    let dot_ext = format!(".{ext}");
    let Ok(file) = File::open(path) else {
        return false;
    };
    let Ok(meta) = file.metadata() else {
        return false;
    };
    let mut reader = BufReader::new(file);
    is_spherical_reader(&mut reader, meta.len(), &dot_ext)
}

pub fn is_spherical_bytes(data: &[u8], extension: &str) -> bool {
    let mut cursor = std::io::Cursor::new(data);
    is_spherical_reader(&mut cursor, data.len() as u64, extension)
}

pub fn is_spherical_reader<R: Read + Seek>(reader: &mut R, total_len: u64, extension: &str) -> bool {
    if extension.eq_ignore_ascii_case(".mkv") || extension.eq_ignore_ascii_case(".webm") {
        let length = (total_len as usize).min(MATROSKA_HEADER_BYTES);
        return scan_stream_for_markers(reader, 0, length, MKV_SPHERICAL_MARKERS);
    }
    if extension.eq_ignore_ascii_case(".mp4")
        || extension.eq_ignore_ascii_case(".m4v")
        || extension.eq_ignore_ascii_case(".mov")
    {
        return has_mp4_spherical_metadata(reader, total_len);
    }
    false
}

fn has_mp4_spherical_metadata<R: Read + Seek>(reader: &mut R, total_len: u64) -> bool {
    let mut header = [0u8; 16];
    let mut offset: u64 = 0;

    while offset + 8 <= total_len {
        if reader.seek(SeekFrom::Start(offset)).is_err() || reader.read_exact(&mut header[..8]).is_err() {
            return false;
        }

        let mut size = u32::from_be_bytes([header[0], header[1], header[2], header[3]]) as u64;
        let mut header_size: u64 = 8;

        if size == 1 {
            if reader.read_exact(&mut header[8..16]).is_err() {
                return false;
            }
            size = u64::from_be_bytes([
                header[8], header[9], header[10], header[11], header[12], header[13], header[14],
                header[15],
            ]);
            header_size = 16;
        } else if size == 0 {
            size = total_len - offset;
        }

        if size < header_size {
            return false;
        }
        size = size.min(total_len - offset);

        let box_type = &header[4..8];
        if box_type == b"moov" || box_type == b"uuid" {
            let payload = size - header_size;
            if payload > 0
                && payload <= MAX_CONTAINER_BOX
                && scan_stream_for_markers(reader, offset + header_size, payload as usize, MP4_SPHERICAL_MARKERS)
            {
                return true;
            }
        }

        offset += size;
    }

    false
}

/// Scans `length` bytes from `start` in bounded 64 KiB chunks with overlap so markers
/// split across chunk boundaries are still matched without large heap allocations.
fn scan_stream_for_markers<R: Read + Seek>(
    reader: &mut R,
    start: u64,
    length: usize,
    markers: &[&[u8]],
) -> bool {
    if length == 0 || reader.seek(SeekFrom::Start(start)).is_err() {
        return false;
    }

    let max_marker_len = markers.iter().map(|m| m.len()).max().unwrap_or(1);
    let overlap = max_marker_len.saturating_sub(1);
    let mut buf = vec![0u8; CHUNK_SIZE + overlap];
    let mut carry = 0usize;
    let mut remaining = length;

    while remaining > 0 {
        let to_read = remaining.min(CHUNK_SIZE);
        if reader.read_exact(&mut buf[carry..carry + to_read]).is_err() {
            return false;
        }
        remaining -= to_read;

        let valid_len = carry + to_read;
        let valid = &buf[..valid_len];
        if markers.iter().any(|marker| contains_subslice(valid, marker)) {
            return true;
        }

        if remaining == 0 {
            break;
        }

        let keep = valid_len.min(overlap);
        buf.copy_within(valid_len - keep..valid_len, 0);
        carry = keep;
    }

    false
}

#[inline]
fn contains_subslice(haystack: &[u8], needle: &[u8]) -> bool {
    haystack.windows(needle.len()).any(|w| w == needle)
}

pub const SPHERICAL_MIN_FOV: f64 = 30.0;
pub const SPHERICAL_MAX_FOV: f64 = 120.0;
pub const SPHERICAL_DEFAULT_FOV: f64 = 90.0;
const SPHERICAL_MAX_PITCH: f64 = 89.5;

#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct SphericalViewState {
    pub yaw: f64,
    pub pitch: f64,
    pub fov: f64,
}

#[inline]
fn wrap_degrees(degrees: f64) -> f64 {
    let mut wrapped = (degrees + 180.0) % 360.0;
    if wrapped < 0.0 {
        wrapped += 360.0;
    }
    wrapped - 180.0
}

#[inline]
pub fn spherical_view_look(view: SphericalViewState, yaw_degrees: f64, pitch_degrees: f64) -> SphericalViewState {
    SphericalViewState {
        yaw: wrap_degrees(view.yaw + yaw_degrees),
        pitch: (view.pitch + pitch_degrees).clamp(-SPHERICAL_MAX_PITCH, SPHERICAL_MAX_PITCH),
        fov: view.fov,
    }
}

#[inline]
pub fn spherical_view_zoom(view: SphericalViewState, fov_degrees: f64) -> SphericalViewState {
    SphericalViewState {
        yaw: view.yaw,
        pitch: view.pitch,
        fov: (view.fov + fov_degrees).clamp(SPHERICAL_MIN_FOV, SPHERICAL_MAX_FOV),
    }
}

#[inline]
pub fn spherical_drag_delta(
    fov: f64,
    from_x: f64,
    from_y: f64,
    to_x: f64,
    to_y: f64,
    surface_width: f64,
    surface_height: f64,
) -> (f64, f64) {
    let yaw = -(to_x - from_x) * fov / surface_width.max(1.0);
    let pitch = (to_y - from_y) * fov / surface_height.max(1.0);
    (yaw, pitch)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn box_bytes(kind: &[u8; 4], payload: &[u8]) -> Vec<u8> {
        let len = (8 + payload.len()) as u32;
        let mut out = Vec::with_capacity(len as usize);
        out.extend_from_slice(&len.to_be_bytes());
        out.extend_from_slice(kind);
        out.extend_from_slice(payload);
        out
    }

    #[test]
    fn detects_mp4_sv3d_and_uuid_xmp() {
        let sv3d = box_bytes(b"sv3d", b"svhd");
        let avc1 = box_bytes(b"avc1", &sv3d);
        let trak = box_bytes(b"trak", &avc1);
        let moov = box_bytes(b"moov", &trak);
        let mut file = box_bytes(b"ftyp", b"isom");
        file.extend_from_slice(&moov);
        assert!(is_spherical_bytes(&file, ".mp4"));

        let uuid = box_bytes(b"uuid", b"<GSpherical:Spherical>true</GSpherical:Spherical>");
        let mut xmp_file = box_bytes(b"ftyp", b"isom");
        xmp_file.extend_from_slice(&uuid);
        assert!(is_spherical_bytes(&xmp_file, ".mp4"));
    }

    #[test]
    fn ignores_mdat_and_unsupported_extensions() {
        let mdat = box_bytes(b"mdat", b"sv3d");
        let mut file = box_bytes(b"ftyp", b"isom");
        file.extend_from_slice(&mdat);
        assert!(!is_spherical_bytes(&file, ".mp4"));

        let moov = box_bytes(b"moov", b"sv3d");
        assert!(!is_spherical_bytes(&moov, ".avi"));
    }

    #[test]
    fn detects_matroska_projection() {
        let spherical = [0x1A, 0x45, 0xDF, 0xA3, 0x00, 0x76, 0x71, 0x81, 0x01, 0x00];
        let flat = [0x1A, 0x45, 0xDF, 0xA3, 0x00, 0x76, 0x71, 0x81, 0x00, 0x00];
        assert!(is_spherical_bytes(&spherical, ".mkv"));
        assert!(!is_spherical_bytes(&flat, ".mkv"));
    }

    #[test]
    fn spherical_view_look_zoom_and_drag() {
        let v = SphericalViewState { yaw: 170.0, pitch: 80.0, fov: 90.0 };
        let looked = spherical_view_look(v, 20.0, 20.0);
        assert!((looked.yaw - (-170.0)).abs() < 1e-9);
        assert!((looked.pitch - 89.5).abs() < 1e-9);

        let zoomed = spherical_view_zoom(v, -100.0);
        assert!((zoomed.fov - 30.0).abs() < 1e-9);

        let (dyaw, dpitch) = spherical_drag_delta(90.0, 100.0, 50.0, 200.0, 100.0, 900.0, 450.0);
        assert!((dyaw - (-10.0)).abs() < 1e-9);
        assert!((dpitch - 10.0).abs() < 1e-9);
    }
}
