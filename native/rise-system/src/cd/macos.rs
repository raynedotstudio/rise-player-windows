//! The CD drives of macOS, which shows a disc in one as a disk of its own.

use std::ffi::{c_ulong, c_void};
use std::fs::{self, File};
use std::io;
use std::os::fd::AsRawFd;
use std::path::PathBuf;

use rise_core::cd::{short_toc, SECTOR_BYTES};
use rise_core::CoreResult;

use crate::refused;
use crate::unix::{folder_of, open_device, run};

const FORMAT_FULL_TOC: u8 = 2;
const FORMAT_CD_TEXT: u8 = 5;
const TOC_BYTES: u16 = 4096;
const CD_TEXT_BYTES: u16 = 0xFFFC;
const TRIES: u32 = 3;

/// `dk_cd_read_toc_t` of `IOCDMediaBSDClient.h`.
#[repr(C)]
struct ReadToc {
    format: u8,
    as_time: u8,
    reserved: [u8; 5],
    session: u8,
    reserved_too: [u8; 6],
    length: u16,
    buffer: *mut c_void,
}

/// `dk_cd_read_t` of the same.
#[repr(C)]
struct ReadCd {
    /// In bytes of the sectors asked for.
    offset: u64,
    area: u8,
    kind: u8,
    reserved: [u8; 10],
    length: u32,
    buffer: *mut c_void,
}

const READ_CD: c_ulong = both_ways::<ReadCd>(96);
const READ_TOC: c_ulong = both_ways::<ReadToc>(100);

/// `_IOWR('d', number, T)`.
const fn both_ways<T>(number: c_ulong) -> c_ulong {
    0xC000_0000 | ((size_of::<T>() as c_ulong) << 16) | ((b'd' as c_ulong) << 8) | number
}

#[derive(Debug)]
pub struct Drive(File);

impl Drive {
    pub fn open(device: &str) -> CoreResult<Self> {
        // The raw disk, which gives more than whole blocks of files.
        let raw = device.replacen("/dev/disk", "/dev/rdisk", 1);
        open_device(&raw)
            .map(Self)
            .map_err(|error| refused(format!("Unable to open CD drive {device}: {error}")))
    }

    pub fn toc(&self) -> CoreResult<Vec<u8>> {
        let toc = self.ask(FORMAT_FULL_TOC, TOC_BYTES).map_err(|error| {
            refused(format!(
                "Unable to read the disc table of contents: {error}"
            ))
        })?;
        short_toc(&toc).ok_or_else(|| refused("The disc table of contents could not be read."))
    }

    pub fn cd_text(&self) -> Option<Vec<u8>> {
        self.ask(FORMAT_CD_TEXT, CD_TEXT_BYTES).ok()
    }

    fn ask(&self, format: u8, room: u16) -> io::Result<Vec<u8>> {
        let mut answer = vec![0_u8; usize::from(room)];
        let mut request = ReadToc {
            format,
            as_time: 0,
            reserved: [0; 5],
            session: 0,
            reserved_too: [0; 6],
            length: room,
            buffer: answer.as_mut_ptr().cast(),
        };
        // SAFETY: the disk is open, and the buffer as long as is said.
        let sent = unsafe { libc::ioctl(self.0.as_raw_fd(), READ_TOC, &mut request) };
        if sent < 0 {
            return Err(io::Error::last_os_error());
        }
        answer.truncate(usize::from(request.length));
        Ok(answer)
    }

    pub fn read(&self, first: i32, buffer: &mut [u8]) -> bool {
        const AREA_USER: u8 = 0x10;
        const KIND_CDDA: u8 = 1;
        (0..TRIES).any(|_| {
            let mut request = ReadCd {
                offset: first as u64 * SECTOR_BYTES as u64,
                area: AREA_USER,
                kind: KIND_CDDA,
                reserved: [0; 10],
                length: buffer.len() as u32,
                buffer: buffer.as_mut_ptr().cast(),
            };
            // SAFETY: as above.
            let sent = unsafe { libc::ioctl(self.0.as_raw_fd(), READ_CD, &mut request) };
            sent >= 0 && request.length as usize == buffer.len()
        })
    }
}

pub fn eject(device: &str) -> CoreResult<()> {
    let done = run("diskutil", &["eject", device]);
    done.map(drop)
        .ok_or_else(|| refused("The disc is still in use."))
}

/// The disks that are CDs, as `/dev/disk4`. A drive with nothing in it has none.
pub fn drives() -> Vec<String> {
    let entries = fs::read_dir("/dev").into_iter().flatten();
    let names = entries.filter_map(|entry| entry.ok()?.file_name().into_string().ok());
    let mut disks: Vec<_> = names
        .filter(|name| is_whole_disk(name))
        .map(|name| format!("/dev/{name}"))
        .filter(|name| {
            // Only a disc answers. The system's own disks cannot even be opened.
            let has_toc = Drive::open(name).is_ok_and(|drive| drive.toc().is_ok());
            has_toc || is_video_disc(name)
        })
        .collect();
    disks.sort();
    disks
}

fn is_video_disc(device: &str) -> bool {
    folder(device).is_some_and(|folder| super::video_in(&folder).is_some())
}

/// `disk4`, but not a part of it such as `disk4s1`.
fn is_whole_disk(name: &str) -> bool {
    let number = name.strip_prefix("disk");
    number.is_some_and(|n| !n.is_empty() && n.bytes().all(|byte| byte.is_ascii_digit()))
}

/// Where the files of a disc are, when it is mounted.
pub fn folder(device: &str) -> Option<PathBuf> {
    folder_of(device)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn requests_are_as_the_system_takes_them() {
        assert_eq!((size_of::<ReadCd>(), size_of::<ReadToc>()), (32, 24));
        assert_eq!((READ_CD, READ_TOC), (0xC020_6460, 0xC018_6464));
    }

    #[test]
    fn only_whole_disks_are_asked() {
        assert!(is_whole_disk("disk4") && is_whole_disk("disk12"));
        assert!(!is_whole_disk("disk4s1") && !is_whole_disk("disk") && !is_whole_disk("rdisk4"));
    }

    #[test]
    fn what_is_no_drive_refuses() {
        let drive = Drive::open("/dev/null").expect("open");
        assert!(drive.toc().is_err() && drive.cd_text().is_none());
        assert!(!drive.read(0, &mut [0; SECTOR_BYTES]));
    }
}
