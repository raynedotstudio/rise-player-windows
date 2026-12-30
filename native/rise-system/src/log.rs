//! The files that say what went wrong, and how long things took.

use std::fs::OpenOptions;
use std::io::{self, Write};
use std::path::Path;

/// Adds a line to a log, after the time of day.
pub fn append(file: &Path, message: &str) -> io::Result<()> {
    // One write, so that lines that come at the same time stay whole.
    let line = format!("[{}] {message}\n", now());
    let mut file = OpenOptions::new().create(true).append(true).open(file)?;
    file.write_all(line.as_bytes())
}

/// The time here, as `18:05:09.123`.
#[cfg(windows)]
fn now() -> String {
    // SAFETY: It only gives the time.
    let time = unsafe { windows::Win32::System::SystemInformation::GetLocalTime() };
    let (hour, minute, second) = (time.wHour, time.wMinute, time.wSecond);
    format!(
        "{hour:02}:{minute:02}:{second:02}.{:03}",
        time.wMilliseconds
    )
}

#[cfg(unix)]
fn now() -> String {
    use std::time::{SystemTime, UNIX_EPOCH};
    let since = SystemTime::now().duration_since(UNIX_EPOCH);
    let since = since.unwrap_or_default();
    let seconds = libc::time_t::try_from(since.as_secs()).unwrap_or(0);
    // SAFETY: Both are valid for the call, and all zeros is a valid time.
    let time = unsafe {
        let mut time: libc::tm = std::mem::zeroed();
        libc::localtime_r(&seconds, &mut time);
        time
    };
    let (hour, minute, second) = (time.tm_hour, time.tm_min, time.tm_sec);
    format!(
        "{hour:02}:{minute:02}:{second:02}.{:03}",
        since.subsec_millis()
    )
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_log_grows_by_lines_with_the_time() {
        let file = std::env::temp_dir().join(format!("rise-log-{}.log", std::process::id()));
        let _ = std::fs::remove_file(&file);
        append(&file, "first").expect("written");
        append(&file, "second").expect("written");
        let text = std::fs::read_to_string(&file).expect("read");
        let _ = std::fs::remove_file(&file);
        let lines: Vec<&str> = text.lines().collect();
        assert_eq!(lines.len(), 2);
        assert_eq!(&lines[1]["[18:05:09.123] ".len()..], "second");
        assert_eq!(
            (&lines[0][..1], &lines[0][3..4], &lines[0][9..10]),
            ("[", ":", ".")
        );
    }
}
