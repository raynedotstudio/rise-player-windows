//! What more than one part needs of Linux and macOS.

use std::fs::{File, OpenOptions};
use std::io;
use std::os::unix::fs::OpenOptionsExt;
use std::path::{Path, PathBuf};
use std::process::{Command, Stdio};

/// Opens a drive or device by its path. It opens without a disc in it too.
pub fn open_device(path: &str) -> io::Result<File> {
    OpenOptions::new()
        .read(true)
        .custom_flags(libc::O_NONBLOCK)
        .open(path)
}

/// Runs one of the system's own tools, and gives what it wrote. `None` when it is not there or
/// could not do it.
pub fn run(program: &str, arguments: &[&str]) -> Option<Vec<u8>> {
    let mut command = Command::new(program);
    command.args(arguments).stdin(Stdio::null());
    let done = command.stderr(Stdio::null()).output().ok()?;
    done.status.success().then_some(done.stdout)
}

/// The devices whose files can be read now, and the folders these are in.
#[cfg(not(target_os = "macos"))]
pub fn mounts() -> Vec<(String, PathBuf)> {
    let table = std::fs::read("/proc/self/mounts").unwrap_or_default();
    mounts_in(&table)
}

#[cfg(target_os = "macos")]
pub fn mounts() -> Vec<(String, PathBuf)> {
    let mut list = std::ptr::null_mut();
    static ONE_AT_A_TIME: std::sync::Mutex<()> = std::sync::Mutex::new(());
    let _turn = ONE_AT_A_TIME.lock();
    // SAFETY: the system sets the list, which stays its own until the next call. The lock keeps
    // other calls of ours away while it is copied.
    let count = unsafe { libc::getmntinfo(&mut list, libc::MNT_NOWAIT) };
    if list.is_null() {
        return Vec::new();
    }
    let text = |chars: &[libc::c_char]| {
        let bytes = chars.iter().map(|char| *char as u8);
        let bytes: Vec<u8> = bytes.take_while(|byte| *byte != 0).collect();
        String::from_utf8_lossy(&bytes).into_owned()
    };
    // SAFETY: the system gave this many.
    let list = unsafe { std::slice::from_raw_parts(list, usize::try_from(count).unwrap_or(0)) };
    list.iter()
        .map(|mount| (text(&mount.f_mntfromname), text(&mount.f_mntonname).into()))
        .collect()
}

/// Reads `/proc/self/mounts`, in which `\040` is a space.
#[cfg_attr(target_os = "macos", allow(dead_code))]
fn mounts_in(table: &[u8]) -> Vec<(String, PathBuf)> {
    use std::ffi::OsString;
    use std::os::unix::ffi::OsStringExt;
    let plain = |field: &[u8]| {
        let mut plain = Vec::with_capacity(field.len());
        let mut rest = field;
        while let Some((&byte, after)) = rest.split_first() {
            let code = after
                .get(..3)
                .and_then(|code| std::str::from_utf8(code).ok());
            let code = code.and_then(|code| u8::from_str_radix(code, 8).ok());
            match code.filter(|_| byte == b'\\') {
                Some(code) => {
                    plain.push(code);
                    rest = &after[3..];
                }
                None => {
                    plain.push(byte);
                    rest = after;
                }
            }
        }
        plain
    };
    let lines = table.split(|byte| *byte == b'\n');
    lines
        .filter_map(|line| {
            let mut fields = line.split(|byte| *byte == b' ');
            let device = String::from_utf8(plain(fields.next()?)).ok()?;
            let folder = OsString::from_vec(plain(fields.next()?));
            Some((device, folder.into()))
        })
        .collect()
}

/// The folder with the files of a device, or of a part of it.
pub fn folder_of(device: &str) -> Option<PathBuf> {
    // Links such as `/dev/cdrom` lead to the device itself.
    let device = std::fs::canonicalize(device)
        .map_or(device.into(), |path| path.to_string_lossy().into_owned());
    let is_part = |name: &str| {
        let rest = name.strip_prefix(&device);
        rest.is_some_and(|rest| rest.is_empty() || rest.starts_with('s'))
    };
    let found = mounts().into_iter().find(|(name, _)| is_part(name));
    found.map(|(_, folder)| folder)
}

/// The device whose files are in a folder: `/dev/sdb1`.
#[cfg_attr(not(target_os = "linux"), allow(dead_code))]
pub fn device_of(root: &Path) -> Option<String> {
    let root = std::fs::canonicalize(root).ok()?;
    // Of two in the same place, the later one is seen.
    let found = mounts()
        .into_iter()
        .rev()
        .find(|(_, folder)| *folder == root);
    let (device, _) = found?;
    device.starts_with("/dev/").then_some(device)
}

/// All the space where a folder is, and what is free of it.
pub fn space(root: &Path) -> Option<(u64, u64)> {
    use std::os::unix::ffi::OsStrExt;
    let path = std::ffi::CString::new(root.as_os_str().as_bytes()).ok()?;
    // SAFETY: zeros are a valid value, which the call replaces.
    let mut about: libc::statvfs = unsafe { std::mem::zeroed() };
    // SAFETY: the path is terminated, and the structure writable.
    if unsafe { libc::statvfs(path.as_ptr(), &mut about) } != 0 {
        return None;
    }
    // Their widths differ between systems.
    #[allow(clippy::unnecessary_cast, clippy::cast_lossless)]
    let of = |blocks| (blocks as u64).saturating_mul(about.f_frsize as u64);
    Some((of(about.f_blocks), of(about.f_bavail)))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn mounts_are_read() {
        let table = b"/dev/sr0 /media/ana/My\\040Disc iso9660 ro 0 0\nproc /proc proc rw 0 0\n\\";
        assert_eq!(
            mounts_in(table),
            [
                ("/dev/sr0".to_owned(), PathBuf::from("/media/ana/My Disc")),
                ("proc".to_owned(), PathBuf::from("/proc")),
            ]
        );
        assert!(mounts().iter().any(|(_, folder)| folder == Path::new("/")));
    }

    #[test]
    fn a_folder_that_is_no_mount_has_no_device() {
        assert_eq!(device_of(Path::new("/no such folder")), None);
        assert_eq!(folder_of("/dev/none"), None);
    }

    #[test]
    fn a_folder_has_space() {
        let (all, free) = space(Path::new("/")).expect("space");
        assert!(all > 0 && free <= all);
        assert_eq!(space(Path::new("/no such folder")), None);
    }

    #[test]
    fn tools_are_run() {
        assert_eq!(run("echo", &["a"]).as_deref(), Some(&b"a\n"[..]));
        assert_eq!(run("false", &[]), None);
        assert_eq!(run("no-such-tool", &[]), None);
    }
}
