//! Shows and opens files and pages with what the desktop has for them.

use std::io;
use std::path::Path;

#[cfg(target_os = "linux")]
#[path = "shell/linux.rs"]
mod sys;
#[cfg(target_os = "macos")]
#[path = "shell/macos.rs"]
mod sys;
#[cfg(windows)]
#[path = "shell/windows.rs"]
mod sys;

/// Shows a file in the file manager, selected.
pub fn reveal(path: &Path) -> io::Result<()> {
    sys::reveal(path)
}

/// Opens a folder in the file manager.
pub fn open_folder(path: &Path) -> io::Result<()> {
    sys::open_folder(path)
}

/// Opens a file with the app that is for it. Nothing happens when it is not there.
pub fn open(path: &Path) -> io::Result<()> {
    if path.is_file() {
        sys::open(path)
    } else {
        Ok(())
    }
}

/// Has the listener choose the app to open a file with.
pub fn open_with(path: &Path) -> io::Result<()> {
    if path.is_file() {
        sys::open_with(path)
    } else {
        Ok(())
    }
}

/// Shows what the system itself knows of a file. `window` is what it belongs to on Windows.
pub fn properties(path: &Path, window: isize) -> io::Result<()> {
    if path.is_file() {
        sys::properties(path, window)
    } else {
        Ok(())
    }
}

/// The name of the app that opens files like this one. `None` when there is none, or no ending.
pub fn default_app(path: &Path) -> Option<String> {
    let ending = path.extension()?.to_str()?;
    sys::default_app(path, ending).filter(|name| !name.is_empty())
}

/// A file as an address.
pub fn file_address(path: &Path) -> String {
    let path = path.to_string_lossy();
    let path = if cfg!(windows) {
        format!("/{}", path.replace('\\', "/"))
    } else {
        path.into_owned()
    };
    let mut address = String::from("file://");
    for byte in path.bytes() {
        match byte {
            b'a'..=b'z' | b'A'..=b'Z' | b'0'..=b'9' | b'/' | b'-' | b'_' | b'.' | b'~' => {
                address.push(char::from(byte));
            }
            // A drive on Windows.
            b':' if cfg!(windows) => address.push(':'),
            _ => address.push_str(&format!("%{byte:02X}")),
        }
    }
    address
}

/// Starts another program and does not wait for it. A thread does, so that it does not stay on in
/// the system's list once it has ended.
#[cfg(unix)]
fn start(program: &str, arguments: &[&std::ffi::OsStr]) -> io::Result<()> {
    use std::process::{Command, Stdio};
    let mut child = Command::new(program)
        .args(arguments)
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .spawn()?;
    std::thread::spawn(move || child.wait());
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_file_has_an_address() {
        #[cfg(windows)]
        assert_eq!(
            file_address(Path::new(r"C:\My Music\é#1.mp3")),
            "file:///C:/My%20Music/%C3%A9%231.mp3"
        );
        #[cfg(unix)]
        assert_eq!(
            file_address(Path::new("/My Music/é#1.mp3")),
            "file:///My%20Music/%C3%A9%231.mp3"
        );
    }

    #[test]
    fn a_file_that_is_not_there_is_left_alone() {
        let path = Path::new("there is no such file.mp3");
        open(path).expect("nothing to do");
        open_with(path).expect("nothing to do");
        properties(path, 0).expect("nothing to do");
        assert_eq!(default_app(Path::new("without an ending")), None);
    }

    #[cfg(windows)]
    #[test]
    fn text_files_have_an_app() {
        assert!(default_app(Path::new("a.txt")).is_some());
        assert_eq!(
            default_app(Path::new("a.mp3")),
            default_app(Path::new(".x.mp3"))
        );
    }
}
