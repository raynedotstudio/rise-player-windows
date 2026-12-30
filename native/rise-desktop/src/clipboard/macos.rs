use std::io;
use std::process::{Command, Stdio};

use super::give;

pub fn copy_text(text: &str) -> io::Result<()> {
    // It takes the text to be in the language of the terminal, of which an app has none.
    give(
        "/usr/bin/env",
        &["LC_CTYPE=UTF-8", "/usr/bin/pbcopy"],
        text.as_bytes(),
    )
}

/// `pbcopy` only knows text.
pub fn copy_picture(png: &[u8]) -> io::Result<()> {
    let file = std::env::temp_dir().join(format!("rise-copy-{}.png", std::process::id()));
    std::fs::write(&file, png)?;
    let lines = [
        "on run given",
        "set the clipboard to (read (POSIX file (item 1 of given)) as \u{ab}class PNGf\u{bb})",
        "end run",
    ];
    let mut copy = Command::new("/usr/bin/osascript");
    for line in lines {
        copy.args(["-e", line]);
    }
    let copied = copy
        .arg(&file)
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .status();
    let _ = std::fs::remove_file(&file);
    if copied?.success() {
        Ok(())
    } else {
        Err(io::Error::other("the picture was not copied"))
    }
}
