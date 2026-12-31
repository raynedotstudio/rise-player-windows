//! The CD drives of Windows.

use std::fs::File;
use std::path::PathBuf;
use std::thread;
use std::time::Duration;

use rise_core::cd::SECTOR_BYTES;
use rise_core::CoreResult;
use windows::core::HSTRING;
use windows::Win32::Storage::FileSystem::{GetDriveTypeW, GetLogicalDrives};

use crate::refused;
use crate::win::{control, explain, open_device};

const GENERIC_READ: u32 = 0x8000_0000;
const IOCTL_CDROM_RAW_READ: u32 = 0x0002_403E;
const IOCTL_CDROM_READ_TOC_EX: u32 = 0x0002_4054;
const IOCTL_STORAGE_EJECT_MEDIA: u32 = 0x002D_4808;
const FSCTL_LOCK_VOLUME: u32 = 0x0009_0018;
const FSCTL_DISMOUNT_VOLUME: u32 = 0x0009_0020;
/// The first byte of a table of contents request.
const FORMAT_TOC: u8 = 0;
const FORMAT_CD_TEXT: u8 = 5;
const TOC_BYTES: usize = 804;
const CD_TEXT_BYTES: usize = 65_536;
const TRACK_MODE_CDDA: i32 = 2;
const TRIES: u32 = 3;
const TRY_AGAIN_AFTER: Duration = Duration::from_millis(15);

#[derive(Debug)]
pub struct Drive(File);

impl Drive {
    pub fn open(device: &str) -> CoreResult<Self> {
        open_device(&format!(r"\\.\{device}"), GENERIC_READ)
            .map(Self)
            .map_err(|error| {
                let error = explain(&error);
                refused(format!("Unable to open CD drive {device}: {error}"))
            })
    }

    pub fn toc(&self) -> CoreResult<Vec<u8>> {
        self.ask(FORMAT_TOC, TOC_BYTES).map_err(|error| {
            let error = explain(&error);
            refused(format!(
                "Unable to read the disc table of contents: {error}"
            ))
        })
    }

    pub fn cd_text(&self) -> Option<Vec<u8>> {
        self.ask(FORMAT_CD_TEXT, CD_TEXT_BYTES).ok()
    }

    fn ask(&self, format: u8, room: usize) -> std::io::Result<Vec<u8>> {
        let mut answer = vec![0; room];
        let request = [format, 0, 0, 0];
        let length = control(&self.0, IOCTL_CDROM_READ_TOC_EX, &request, &mut answer)?;
        answer.truncate(length);
        Ok(answer)
    }

    pub fn read(&self, first: i32, buffer: &mut [u8]) -> bool {
        // A RAW_READ_INFO. Its offset is in sectors of 2048 bytes, though these are longer.
        let mut request = [0; 16];
        let count = (buffer.len() / SECTOR_BYTES) as u32;
        request[..8].copy_from_slice(&(i64::from(first) * 2048).to_ne_bytes());
        request[8..12].copy_from_slice(&count.to_ne_bytes());
        request[12..].copy_from_slice(&TRACK_MODE_CDDA.to_ne_bytes());
        (0..TRIES).any(|attempt| {
            if attempt > 0 {
                thread::sleep(TRY_AGAIN_AFTER);
            }
            let read = control(&self.0, IOCTL_CDROM_RAW_READ, &request, buffer);
            read.is_ok_and(|length| length == buffer.len())
        })
    }
}

pub fn eject(device: &str) -> CoreResult<()> {
    let drive = Drive::open(device)?;
    // So that other apps let go of its files. Nothing is written to a disc, so one that does not
    // is no reason to keep it in.
    if control(&drive.0, FSCTL_LOCK_VOLUME, &[], &mut []).is_ok() {
        let _ = control(&drive.0, FSCTL_DISMOUNT_VOLUME, &[], &mut []);
    }
    control(&drive.0, IOCTL_STORAGE_EJECT_MEDIA, &[], &mut [])
        .map(drop)
        .map_err(|error| refused(explain(&error)))
}

/// The drives for discs, as `D:`.
pub fn drives() -> Vec<String> {
    const DRIVE_CDROM: u32 = 5;
    // SAFETY: a plain call.
    let present = unsafe { GetLogicalDrives() };
    let letters = ('A'..='Z').enumerate();
    letters
        .filter(|(place, _)| present & (1 << place) != 0)
        .map(|(_, letter)| format!("{letter}:"))
        .filter(|name| {
            let root = HSTRING::from(format!(r"{name}\"));
            // SAFETY: the root is a terminated string.
            unsafe { GetDriveTypeW(&root) == DRIVE_CDROM }
        })
        .collect()
}

/// Where the files of a disc are.
pub fn folder(device: &str) -> Option<PathBuf> {
    Some(format!(r"{device}\").into())
}
