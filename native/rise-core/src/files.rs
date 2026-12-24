//! Writing files so that nobody ever reads one half written, and naming them.

use std::fmt::Write as _;
use std::fs;
use std::io;
use std::path::{Path, PathBuf};
use std::time::UNIX_EPOCH;

use sha2::{Digest, Sha256};

use crate::error::{CoreError, CoreResult};
use crate::text::case_key;

/// Writes a file aside and moves it into place, making its folder if needed.
pub fn write_whole(path: &Path, bytes: &[u8]) -> io::Result<()> {
    if let Some(folder) = path.parent() {
        fs::create_dir_all(folder)?;
    }
    let mut aside = path.as_os_str().to_owned();
    aside.push(".tmp");
    fs::write(&aside, bytes)?;
    fs::rename(&aside, path)
}

/// A file name that stands for any text: 32 hexadecimal digits, always the same for the same text.
pub(crate) fn name_for(text: &str) -> String {
    name_for_bytes(text.as_bytes())
}

/// As [`name_for`], for what is in a file.
pub fn name_for_bytes(bytes: &[u8]) -> String {
    let mut name = String::with_capacity(32);
    for byte in &Sha256::digest(bytes)[..16] {
        let _ = write!(name, "{byte:02x}");
    }
    name
}

/// Text as a file name that Windows, macOS and Linux all allow; `None` when nothing of it is left.
pub fn safe_file_name(text: &str) -> Option<String> {
    let is_bad = |c: char| c.is_control() || r#"<>:"/\|?*"#.contains(c);
    let name = text.replace(is_bad, "_");
    let name = name.trim().trim_end_matches(['.', ' ']);
    (!name.is_empty()).then(|| name.to_owned())
}

/// A name for something made from a file, such as its cover. It changes when the file does.
pub fn media_key(path: &str) -> CoreResult<String> {
    // Ticks of 100 ns since the year 1, as in the names released versions made.
    const UNIX_EPOCH_TICKS: u128 = 621_355_968_000_000_000;
    let written = fs::metadata(path).and_then(|file| file.modified());
    let written = written.map_err(|e| CoreError::io(path, e))?;
    let since = written.duration_since(UNIX_EPOCH).unwrap_or_default();
    let ticks = UNIX_EPOCH_TICKS + since.as_nanos() / 100;
    Ok(name_for(&format!("{path}|{ticks}")))
}

/// Keeps a picture in a folder under a key, and gives its file.
pub fn keep_picture(folder: &Path, key: &str, picture: &[u8]) -> CoreResult<PathBuf> {
    let path = folder.join(format!("{key}.img"));
    write_whole(&path, picture).map_err(|e| CoreError::io(&path, e))?;
    Ok(path)
}

/// The two to four numbers of a version; `None` for any other text.
pub(crate) fn version_numbers(version: &str) -> Option<[u32; 4]> {
    let mut numbers = [0; 4];
    let mut count = 0;
    for part in version.split('.') {
        *numbers.get_mut(count)? = part.parse().ok()?;
        count += 1;
    }
    (count >= 2).then_some(numbers)
}

/// Whether a version comes after another. Those that are not numbers are compared as text.
pub(crate) fn is_newer(version: &str, than: &str) -> bool {
    match (version_numbers(version), version_numbers(than)) {
        (Some(new), Some(old)) => new > old,
        _ => case_key(version) > case_key(than),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_file_is_replaced_whole() {
        let folder = std::env::temp_dir().join(format!("rise-files-{}", std::process::id()));
        let file = folder.join("inner").join("file.img");
        write_whole(&file, b"one").expect("write");
        write_whole(&file, b"two").expect("write");
        assert_eq!(fs::read(&file).expect("read"), b"two");
        assert_eq!(fs::read_dir(folder.join("inner")).expect("list").count(), 1);
        let _ = fs::remove_dir_all(&folder);
    }

    #[test]
    fn versions_are_compared_by_number() {
        assert!(is_newer("1.10", "1.9.0.0"));
        assert!(is_newer("0.2.1.0", "0.2.0.9"));
        assert!(!is_newer("1.2", "1.2.0.0"));
        assert!(!is_newer("1.0", "1.0.0.1"));
        assert_eq!(version_numbers("3-beta"), None);
        assert_eq!(version_numbers("3"), None);
        assert_eq!(version_numbers("1.2.3.4.5"), None);
        assert!(is_newer("1.0-b", "1.0-A") && !is_newer("1.0-a", "1.0-A"));
    }

    #[test]
    fn a_media_key_is_the_one_released_versions_made() {
        let file = std::env::temp_dir().join(format!("rise-key-{}", std::process::id()));
        fs::write(&file, b"1").expect("write");
        let time = UNIX_EPOCH + std::time::Duration::new(1_700_000_000, 123_456_700);
        let open = fs::File::options().write(true).open(&file).expect("open");
        open.set_modified(time).expect("time");
        drop(open);
        let path = file.to_str().expect("path");
        let expected = name_for(&format!("{path}|638355968001234567"));
        assert_eq!(media_key(path).expect("key"), expected);
        fs::remove_file(&file).expect("remove");
        assert!(media_key(path).is_err());
    }

    #[test]
    fn names_are_the_start_of_the_sha_256() {
        assert_eq!(name_for("abc"), "ba7816bf8f01cfea414140de5dae2223");
    }
}
