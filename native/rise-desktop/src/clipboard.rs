//! Puts text and pictures on the clipboard, for other programs to paste.

use std::fs;
use std::io;
use std::path::Path;

#[cfg(target_os = "linux")]
#[path = "clipboard/linux.rs"]
mod sys;
#[cfg(target_os = "macos")]
#[path = "clipboard/macos.rs"]
mod sys;
#[cfg(windows)]
#[path = "clipboard/windows.rs"]
mod sys;

pub fn copy_text(text: &str) -> io::Result<()> {
    sys::copy_text(text)
}

/// Copies what is in a PNG file, which can be deleted after this.
pub fn copy_picture(file: &Path) -> io::Result<()> {
    sys::copy_picture(&fs::read(file)?)
}

/// Has a program take what is on its input, and waits until it has.
#[cfg(unix)]
fn give(program: &str, arguments: &[&str], content: &[u8]) -> io::Result<()> {
    use std::io::Write;
    use std::process::{Command, Stdio};
    let mut child = Command::new(program)
        .args(arguments)
        .stdin(Stdio::piped())
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .spawn()?;
    // Dropped here, which ends the input.
    if let Some(mut input) = child.stdin.take() {
        input.write_all(content)?;
    }
    if child.wait()?.success() {
        Ok(())
    } else {
        Err(io::Error::other(format!("{program} did not copy it")))
    }
}
