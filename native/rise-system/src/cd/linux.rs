//! The CD drives of Linux, which take the commands of the drive itself (MMC).

use std::ffi::{c_int, c_uchar, c_uint, c_ushort, c_void};
use std::fs::{self, File};
use std::io;
use std::os::fd::AsRawFd;
use std::path::PathBuf;

use rise_core::cd::SECTOR_BYTES;
use rise_core::CoreResult;

use crate::refused;
use crate::unix::{folder_of, open_device, run};

const FORMAT_TOC: u8 = 0;
const FORMAT_CD_TEXT: u8 = 5;
const TOC_BYTES: u16 = 804;
/// Drives count in 16 bits, and some refuse the very most.
const CD_TEXT_BYTES: u16 = 0xFFFC;
const TRIES: u32 = 3;
const TIMEOUT_MS: c_uint = 30_000;

/// `sg_io_hdr` of `scsi/sg.h`.
#[repr(C)]
struct Request {
    interface_id: c_int,
    direction: c_int,
    command_length: c_uchar,
    sense_room: c_uchar,
    parts: c_ushort,
    length: c_uint,
    data: *mut c_void,
    command: *const c_uchar,
    sense: *mut c_uchar,
    timeout: c_uint,
    flags: c_uint,
    id: c_int,
    user: *mut c_void,
    status: c_uchar,
    masked_status: c_uchar,
    message_status: c_uchar,
    sense_length: c_uchar,
    host_status: c_ushort,
    driver_status: c_ushort,
    left_over: c_int,
    duration: c_uint,
    info: c_uint,
}

#[derive(Debug)]
pub struct Drive(File);

impl Drive {
    pub fn open(device: &str) -> CoreResult<Self> {
        open_device(device)
            .map(Self)
            .map_err(|error| refused(format!("Unable to open CD drive {device}: {error}")))
    }

    pub fn toc(&self) -> CoreResult<Vec<u8>> {
        self.ask(FORMAT_TOC, TOC_BYTES).map_err(|error| {
            refused(format!(
                "Unable to read the disc table of contents: {error}"
            ))
        })
    }

    pub fn cd_text(&self) -> Option<Vec<u8>> {
        self.ask(FORMAT_CD_TEXT, CD_TEXT_BYTES).ok()
    }

    fn ask(&self, format: u8, room: u16) -> io::Result<Vec<u8>> {
        let mut answer = vec![0; usize::from(room)];
        let length = self.command(&read_toc(format, room), &mut answer)?;
        answer.truncate(length);
        Ok(answer)
    }

    pub fn read(&self, first: i32, buffer: &mut [u8]) -> bool {
        let command = read_cd(first, (buffer.len() / SECTOR_BYTES) as u32);
        (0..TRIES).any(|_| {
            let read = self.command(&command, buffer);
            read.is_ok_and(|length| length == buffer.len())
        })
    }

    /// Sends a command, and gives how many bytes of `answer` the drive filled.
    fn command(&self, command: &[u8], answer: &mut [u8]) -> io::Result<usize> {
        const SG_IO: libc::Ioctl = 0x2285;
        const FROM_DRIVE: c_int = -3;
        let mut sense = [0; 32];
        // SAFETY: all zeros is a valid value of every part.
        let mut request: Request = unsafe { std::mem::zeroed() };
        request.interface_id = c_int::from(b'S');
        request.direction = FROM_DRIVE;
        request.command_length = command.len() as c_uchar;
        request.sense_room = sense.len() as c_uchar;
        request.length = answer.len() as c_uint;
        request.data = answer.as_mut_ptr().cast();
        request.command = command.as_ptr();
        request.sense = sense.as_mut_ptr();
        request.timeout = TIMEOUT_MS;
        // SAFETY: the drive is open, and every buffer is as long as is said and outlives the call.
        let sent = unsafe { libc::ioctl(self.0.as_raw_fd(), SG_IO, &mut request) };
        if sent < 0 {
            return Err(io::Error::last_os_error());
        }
        if request.status != 0 || request.host_status != 0 || request.driver_status & 0x0F != 0 {
            return Err(io::Error::other(reason(&sense)));
        }
        let left_over = usize::try_from(request.left_over).unwrap_or(0);
        Ok(answer.len().saturating_sub(left_over))
    }
}

/// Why a drive refused, from what it says about it.
fn reason(sense: &[u8]) -> &'static str {
    const NOT_READY: u8 = 2;
    const MEDIUM_ERROR: u8 = 3;
    const NO_DISC: u8 = 0x3A;
    match (sense[2] & 0x0F, sense[12]) {
        (_, NO_DISC) => "There is no disc in the drive.",
        (NOT_READY, _) => "The drive is not ready.",
        (MEDIUM_ERROR, _) => "The disc is damaged.",
        _ => "The drive refused.",
    }
}

/// `READ TOC/PMA/ATIP`, with places in sectors.
fn read_toc(format: u8, room: u16) -> [u8; 10] {
    let [high, low] = room.to_be_bytes();
    [0x43, 0, format, 0, 0, 0, 0, high, low, 0]
}

/// `READ CD` for whole sectors of any kind.
fn read_cd(first: i32, count: u32) -> [u8; 12] {
    const WHOLE_SECTORS: u8 = 0xF8;
    let [a, b, c, d] = first.to_be_bytes();
    let [_, e, f, g] = count.to_be_bytes();
    [0xBE, 0, a, b, c, d, e, f, g, WHOLE_SECTORS, 0, 0]
}

pub fn eject(device: &str) -> CoreResult<()> {
    const CDROMEJECT: libc::Ioctl = 0x5309;
    // It stays in while its files can be read. If that does not end, the drive says so.
    if folder(device).is_some() {
        run("udisksctl", &["unmount", "--block-device", device]);
    }
    let drive = Drive::open(device)?;
    // SAFETY: the drive is open, and this takes nothing else.
    if unsafe { libc::ioctl(drive.0.as_raw_fd(), CDROMEJECT) } < 0 {
        return Err(refused(io::Error::last_os_error().to_string()));
    }
    Ok(())
}

/// The drives for discs, as `/dev/sr0`.
pub fn drives() -> Vec<String> {
    let entries = fs::read_dir("/sys/class/block").into_iter().flatten();
    let names = entries.filter_map(|entry| entry.ok()?.file_name().into_string().ok());
    let mut drives: Vec<_> = names
        .filter(|name| name.starts_with("sr"))
        .map(|name| format!("/dev/{name}"))
        .collect();
    drives.sort();
    drives
}

/// Where the files of a disc are, when it is mounted.
pub fn folder(device: &str) -> Option<PathBuf> {
    folder_of(device)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn commands_are_as_the_drive_takes_them() {
        assert_eq!(
            read_toc(5, 0x1234)[..],
            [0x43, 0, 5, 0, 0, 0, 0, 0x12, 0x34, 0]
        );
        assert_eq!(
            read_cd(0x0102_0304, 16)[..],
            [0xBE, 0, 1, 2, 3, 4, 0, 0, 16, 0xF8, 0, 0]
        );
        #[cfg(target_pointer_width = "64")]
        assert_eq!(size_of::<Request>(), 88);
    }

    #[test]
    fn what_is_no_drive_refuses() {
        let drive = Drive::open("/dev/null").expect("open");
        assert!(drive.toc().is_err() && drive.cd_text().is_none());
        assert!(!drive.read(0, &mut [0; SECTOR_BYTES]));
    }

    #[test]
    fn the_drive_says_why() {
        let mut sense = [0; 32];
        sense[2] = 2;
        assert_eq!(reason(&sense), "The drive is not ready.");
        sense[12] = 0x3A;
        assert_eq!(reason(&sense), "There is no disc in the drive.");
    }
}
