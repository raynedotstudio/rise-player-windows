//! Shows and opens files and pages with what the desktop has for them.

use std::ffi::OsStr;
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

/// Opens a page in the browser, or an address of another app's in that app. False when nothing opens
/// it, and for a file: links come from the internet too, and must not start a program.
pub fn open_link(address: &str) -> bool {
    can_open_link(address) && sys::open_link(address).is_ok()
}

/// Whether something is there to open a link like this one.
pub fn can_open_link(address: &str) -> bool {
    scheme(address).is_some_and(|scheme| sys::can_open_link(address, scheme))
}

/// What a link starts with. `None` for anything that is a file or no link.
fn scheme(address: &str) -> Option<&str> {
    let (scheme, _) = address.split_once(':')?;
    let is_scheme = scheme.starts_with(|letter: char| letter.is_ascii_alphabetic())
        && scheme
            .chars()
            .all(|c| c.is_ascii_alphanumeric() || "+-.".contains(c));
    // One letter is a drive.
    let is_file = scheme.len() == 1 || scheme.eq_ignore_ascii_case("file");
    (is_scheme && !is_file).then_some(scheme)
}

/// Shows a device that is no drive in the file manager, by what the system knows it by. Only Windows
/// shows such devices there.
pub fn open_device(id: &str) -> io::Result<()> {
    #[cfg(windows)]
    return sys::open_device(id);
    #[cfg(not(windows))]
    Err(io::Error::new(io::ErrorKind::NotFound, id.to_owned()))
}

/// Opens a file with the app that is for it. Nothing happens when it is not there.
pub fn open(path: &Path) -> io::Result<()> {
    if path.is_file() {
        sys::open(path)
    } else {
        Ok(())
    }
}

/// Starts a program.
pub fn start_program(program: &Path, arguments: &[&OsStr]) -> io::Result<()> {
    #[cfg(windows)]
    return sys::start(program, arguments);
    #[cfg(unix)]
    start(program, arguments)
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

/// Files to share, under a title.
#[derive(Debug, Clone, PartialEq, Eq, serde::Serialize)]
pub struct ToShare {
    pub files: Vec<String>,
    pub title: String,
}

/// Those that are there. Without a title they go by the name of the first.
pub fn to_share(paths: &[String], title: &str) -> ToShare {
    let files: Vec<String> = paths
        .iter()
        .filter(|path| Path::new(path).is_file())
        .cloned()
        .collect();
    let first = files.first().and_then(|file| Path::new(file).file_name());
    let title = match first {
        Some(name) if title.is_empty() => name.to_string_lossy().into_owned(),
        _ => title.to_owned(),
    };
    ToShare { files, title }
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
fn start(program: impl AsRef<OsStr>, arguments: &[&OsStr]) -> io::Result<()> {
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
    fn only_files_that_are_there_are_shared() {
        let here = std::env::current_exe().expect("a program");
        let name = here
            .file_name()
            .expect("a name")
            .to_string_lossy()
            .into_owned();
        let paths = [
            here.to_string_lossy().into_owned(),
            "no such file".to_owned(),
        ];
        let shared = to_share(&paths, "");
        assert_eq!((shared.files.as_slice(), shared.title), (&paths[..1], name));
        assert_eq!(to_share(&paths, "Mine").title, "Mine");
        assert!(to_share(&paths[1..], "").files.is_empty());
    }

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

    #[test]
    fn only_a_link_is_opened_as_one() {
        assert_eq!(scheme("https://a.b/c:d"), Some("https"));
        assert_eq!(scheme("ms-settings:defaultapps"), Some("ms-settings"));
        for no in [
            r"C:\a.exe",
            "c:a.exe",
            "file:///C:/a.exe",
            "FILE:a",
            r"\\a\b",
            "a.exe",
            "",
            ":a",
            "a b:c",
        ] {
            assert_eq!(scheme(no), None, "{no}");
            assert!(!open_link(no), "{no}");
        }
        assert!(!open_link("rise-nobody-has-this://open"));
    }

    #[cfg(windows)]
    #[test]
    fn links_have_an_app() {
        assert!(can_open_link("https://example.com"));
        assert!(can_open_link("ms-settings:defaultapps"));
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
