//! Audio CDs. The shell talks to the drive and passes the raw buffers here.

use std::ffi::c_char;

use rise_core::cd::{self, CdToc};

use crate::abi::{
    bytes_arg, guard, json_arg, json_buffer, write_out, FfiError, RiseBuffer, RiseStatus,
};

/// Parses the buffer from `IOCTL_CDROM_READ_TOC` (or the platform equivalent) into JSON `CdToc`
/// (`firstTrack`, `lastTrack`, `leadOutLba`, `tracks[{number, startLba, sectorCount, isAudio}]`).
///
/// # Safety
/// `data` must be valid for `len` bytes; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_cd_parse_toc(
    data: *const u8,
    len: usize,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let data = unsafe { bytes_arg(data, len, "data") }?;
        let toc = cd::parse_cd_toc(data).ok_or_else(|| {
            FfiError::new(
                RiseStatus::Parse,
                "the buffer is not a valid CD table of contents",
            )
        })?;
        // SAFETY: caller contract.
        unsafe { write_out(out, json_buffer(&toc)?, "out") }
    })
}

/// Writes the MusicBrainz disc ID for a JSON `CdToc` (as produced by `rise_cd_parse_toc`).
///
/// # Safety
/// `toc_json` must be a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_cd_musicbrainz_disc_id(
    toc_json: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let toc = unsafe { json_arg::<CdToc>(toc_json, "toc_json") }?;
        // SAFETY: caller contract.
        unsafe {
            write_out(
                out,
                RiseBuffer::from_string(cd::compute_musicbrainz_disc_id(&toc)),
                "out",
            )
        }
    })
}

/// Decodes CD-TEXT packs (from `IOCTL_CDROM_READ_TOC_EX`) into JSON
/// `{title, artist, tracks[{trackNumber, title, artist}]}`; fields are empty when absent.
///
/// # Safety
/// `packs` must be valid for `len` bytes; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_cd_parse_text(
    packs: *const u8,
    len: usize,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let packs = unsafe { bytes_arg(packs, len, "packs") }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, json_buffer(&cd::parse_cd_text(packs))?, "out") }
    })
}
