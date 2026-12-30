use super::start;
use objc2_app_kit::NSWorkspace;
use objc2_foundation::{NSString, NSURL};
use std::io;
use std::path::Path;

pub fn reveal(path: &Path) -> io::Result<()> {
    start("open", &["-R".as_ref(), path.as_os_str()])
}

pub fn open_folder(path: &Path) -> io::Result<()> {
    start("open", &[path.as_os_str()])
}

pub fn open_link(address: &str) -> io::Result<()> {
    start("open", &[address.as_ref()])
}

pub fn open(path: &Path) -> io::Result<()> {
    start("open", &[path.as_os_str()])
}

pub fn can_open_link(address: &str, _scheme: &str) -> bool {
    NSURL::URLWithString(&NSString::from_str(address)).is_some_and(|link| {
        let app = NSWorkspace::sharedWorkspace().URLForApplicationToOpenURL(&link);
        app.is_some()
    })
}

/// Runs lines of AppleScript with the path as what they are given, never as a part of them.
fn script(lines: &[&str], path: &Path) -> io::Result<()> {
    let mut arguments: Vec<&std::ffi::OsStr> = Vec::new();
    for line in lines {
        arguments.extend::<[&std::ffi::OsStr; 2]>(["-e".as_ref(), line.as_ref()]);
    }
    arguments.push(path.as_os_str());
    start("osascript", &arguments)
}

pub fn open_with(path: &Path) -> io::Result<()> {
    script(
        &[
            "on run given",
            "set chosen to choose application as alias",
            "do shell script \"open -a \" & quoted form of POSIX path of chosen & \" \" & quoted form of item 1 of given",
            "end run",
        ],
        path,
    )
}

pub fn properties(path: &Path, _window: isize) -> io::Result<()> {
    script(
        &[
            "on run given",
            "set shown to POSIX file (item 1 of given) as alias",
            "tell application \"Finder\"",
            "open information window of shown",
            "activate",
            "end tell",
            "end run",
        ],
        path,
    )
}

pub fn default_app(path: &Path, _ending: &str) -> Option<String> {
    let file = NSURL::fileURLWithPath(&NSString::from_str(path.to_str()?));
    let app = NSWorkspace::sharedWorkspace().URLForApplicationToOpenURL(&file)?;
    let app = app.path()?.to_string();
    Some(Path::new(&app).file_stem()?.to_str()?.to_owned())
}
