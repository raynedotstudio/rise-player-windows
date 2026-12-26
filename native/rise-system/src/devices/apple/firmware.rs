//! Putting software on an iPhone, iPad or iPod touch, which `idevicerestore` does. That is a
//! program of its own beside libimobiledevice, or on Linux and macOS one the user has installed.

use std::io::{BufRead, BufReader, Read};
use std::path::{Path, PathBuf};
use std::process::{Child, Command, Stdio};
use std::sync::mpsc::{channel, RecvTimeoutError, Sender};
use std::time::Duration;

use rise_core::devices::firmware::{arguments, Restoring};

/// How often it is asked whether to go on while nothing is said.
const STOP_CHECK: Duration = Duration::from_millis(100);

/// What to put on which device.
#[derive(Debug, Clone, Copy)]
pub struct Restore<'a> {
    /// The folder with libimobiledevice in it.
    pub libraries: &'a Path,
    pub udid: &'a str,
    /// The software. Without it the newest is downloaded by the tool.
    pub file: Option<&'a str>,
    pub is_erased: bool,
}

/// Why a device has no new software.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Failure {
    /// It was asked to stop.
    Stopped,
    /// In words for the listener.
    Failed(String),
}

fn failed(message: impl Into<String>) -> Failure {
    Failure::Failed(message.into())
}

/// Updates or restores a device. The calling thread waits for all of it. `goes_on` is told what is
/// being done, and how far it is in percent when that is known, and gives whether to go on; it is
/// given nothing when it is only asked that.
pub fn restore(
    restore: &Restore<'_>,
    mut goes_on: impl FnMut(Option<(&str, Option<f64>)>) -> bool,
) -> Result<(), Failure> {
    let tool =
        find_tool(restore.libraries).ok_or_else(|| failed("idevicerestore was not found."))?;
    sys::prepare(restore.libraries, &mut goes_on)?;
    let arguments = arguments(restore.udid, restore.file, restore.is_erased);
    run(&tool, &arguments, goes_on)
}

fn find_tool(libraries: &Path) -> Option<PathBuf> {
    let name = format!("idevicerestore{}", std::env::consts::EXE_SUFFIX);
    let own = [libraries.join(&name), sys::built(libraries).join(&name)];
    let path = std::env::var_os("PATH").unwrap_or_default();
    let installed = std::env::split_paths(&path).chain(sys::USUAL.iter().map(PathBuf::from));
    let mut all = own
        .into_iter()
        .chain(installed.map(|folder| folder.join(&name)));
    all.find(|tool| tool.is_absolute() && tool.is_file())
}

fn run(
    tool: &Path,
    arguments: &[String],
    mut goes_on: impl FnMut(Option<(&str, Option<f64>)>) -> bool,
) -> Result<(), Failure> {
    if !goes_on(None) {
        return Err(Failure::Stopped);
    }
    let mut command = Command::new(tool);
    command
        .args(arguments)
        .current_dir(tool.parent().unwrap_or(Path::new(".")))
        .stdin(Stdio::null())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped());
    sys::apart(&mut command);
    let mut child = command
        .spawn()
        .map_err(|error| failed(format!("idevicerestore could not be started: {error}")))?;
    let (sender, lines) = channel();
    if let Some(output) = child.stdout.take() {
        listen(output, false, sender.clone());
    }
    if let Some(output) = child.stderr.take() {
        listen(output, true, sender);
    }
    let mut said = Restoring::default();
    loop {
        let is_wanted = match lines.recv_timeout(STOP_CHECK) {
            Ok((line, is_error)) => match said.read(&line, is_error) {
                Some((line, percent)) => goes_on(Some((&line, percent))),
                None => true,
            },
            Err(RecvTimeoutError::Timeout) => goes_on(None),
            Err(RecvTimeoutError::Disconnected) => break,
        };
        if !is_wanted {
            end(&mut child);
            return Err(Failure::Stopped);
        }
    }
    // It has closed its output, so it is over or about to be.
    match child.wait() {
        Ok(status) if status.success() => Ok(()),
        Ok(status) => Err(failed(said.failure(status.code()))),
        Err(error) => Err(failed(error.to_string())),
    }
}

/// Passes on each line, as progress bars write them too: ended by a return alone.
fn listen(output: impl Read + Send + 'static, is_error: bool, lines: Sender<(String, bool)>) {
    std::thread::spawn(move || {
        let mut output = BufReader::new(output);
        let mut line = Vec::new();
        while let Ok(ready) = output.fill_buf() {
            if ready.is_empty() {
                break;
            }
            let end = ready.iter().position(|byte| matches!(byte, b'\r' | b'\n'));
            line.extend_from_slice(&ready[..end.unwrap_or(ready.len())]);
            let used = end.map_or(ready.len(), |end| end + 1);
            output.consume(used);
            if end.is_some() {
                let text = String::from_utf8_lossy(&line).into_owned();
                if lines.send((text, is_error)).is_err() {
                    return;
                }
                line.clear();
            }
        }
        // Nobody may be listening any more.
        let _ = lines.send((String::from_utf8_lossy(&line).into_owned(), is_error));
    });
}

/// Ends the tool with all it has started, so that it lets go of the device.
fn end(child: &mut Child) {
    sys::end_all(child.id());
    // Either fails when it is over already.
    let _ = child.kill();
    let _ = child.wait();
}

#[cfg(windows)]
mod sys {
    use std::os::windows::ffi::OsStrExt;
    use std::os::windows::io::{FromRawHandle, OwnedHandle};
    use std::os::windows::process::CommandExt;
    use std::path::{Path, PathBuf};
    use std::process::Command;

    use windows::core::{w, PCWSTR};
    use windows::Win32::Foundation::{ERROR_CANCELLED, HANDLE, WAIT_TIMEOUT};
    use windows::Win32::System::Threading::{GetExitCodeProcess, WaitForSingleObject};
    use windows::Win32::UI::Shell::{
        ShellExecuteExW, SEE_MASK_NOASYNC, SEE_MASK_NOCLOSEPROCESS, SHELLEXECUTEINFOW,
    };

    use super::{failed, Failure, STOP_CHECK};

    /// Nothing is installed in a usual place.
    pub const USUAL: &[&str] = &[];
    const CREATE_NO_WINDOW: u32 = 0x0800_0000;
    const DRIVER: &str = "apple-recovery-winusb";

    /// Where the tool is while the extension runs from its source.
    pub fn built(libraries: &Path) -> PathBuf {
        libraries.join("Native").join(built_for())
    }

    fn built_for() -> &'static str {
        if cfg!(target_arch = "aarch64") {
            "win-arm64"
        } else {
            "win-x64"
        }
    }

    pub fn apart(command: &mut Command) {
        command.creation_flags(CREATE_NO_WINDOW);
    }

    pub fn end_all(id: u32) {
        // The tool itself is ended by its handle after this, whatever becomes of it.
        let _ = Command::new("taskkill.exe")
            .args(["/T", "/F", "/PID", &id.to_string()])
            .creation_flags(CREATE_NO_WINDOW)
            .output();
    }

    /// A device being restored is another one to Windows, for which it needs a driver.
    pub fn prepare(
        libraries: &Path,
        goes_on: &mut impl FnMut(Option<(&str, Option<f64>)>) -> bool,
    ) -> Result<(), Failure> {
        let Some(folder) = driver_folder(libraries) else {
            return Ok(());
        };
        if is_installed() {
            return Ok(());
        }
        if !goes_on(Some(("Installing Recovery/DFU USB driver...", None))) {
            return Err(Failure::Stopped);
        }
        install(&folder, goes_on)
    }

    fn driver_folder(libraries: &Path) -> Option<PathBuf> {
        let places = [
            libraries.join("..").join("..").join("winusb"),
            libraries.join("Native").join("winusb"),
            libraries.join("winusb"),
        ];
        let is_whole = |folder: &PathBuf| {
            ["inf", "cer"]
                .iter()
                .all(|kind| folder.join(format!("{DRIVER}.{kind}")).is_file())
        };
        places.into_iter().find(is_whole)
    }

    /// Without an answer the driver is installed again, which does no harm.
    fn is_installed() -> bool {
        let listed = Command::new("pnputil.exe")
            .arg("/enum-drivers")
            .creation_flags(CREATE_NO_WINDOW)
            .output();
        listed.is_ok_and(|listed| {
            let listed = String::from_utf8_lossy(&listed.stdout).to_ascii_lowercase();
            listed.contains(&format!("{DRIVER}.inf")) || listed.contains("usbaapl")
        })
    }

    pub(super) fn script(folder: &Path) -> String {
        let file = |kind: &str| {
            let path = folder.join(format!("{DRIVER}.{kind}"));
            path.display().to_string().replace('\'', "''")
        };
        let trust = |store: &str| {
            format!(
                "Import-Certificate -FilePath '{}' -CertStoreLocation 'Cert:\\LocalMachine\\{store}' | Out-Null",
                file("cer")
            )
        };
        format!(
            "{}; {}; & pnputil.exe /add-driver '{}' /install",
            trust("Root"),
            trust("TrustedPublisher"),
            file("inf")
        )
    }

    fn wide(text: &str) -> Vec<u16> {
        let text = std::ffi::OsStr::new(text).encode_wide();
        text.chain(Some(0)).collect()
    }

    /// Only an administrator can install a driver, so Windows asks the user first.
    fn install(
        folder: &Path,
        goes_on: &mut impl FnMut(Option<(&str, Option<f64>)>) -> bool,
    ) -> Result<(), Failure> {
        let arguments = wide(&format!(
            "-NoProfile -ExecutionPolicy Bypass -Command \"{}\"",
            script(folder)
        ));
        let mut asked = SHELLEXECUTEINFOW {
            cbSize: std::mem::size_of::<SHELLEXECUTEINFOW>() as u32,
            fMask: SEE_MASK_NOCLOSEPROCESS | SEE_MASK_NOASYNC,
            lpVerb: w!("runas"),
            lpFile: w!("powershell.exe"),
            lpParameters: PCWSTR(arguments.as_ptr()),
            // `nShow` stays 0, which hides its window.
            ..Default::default()
        };
        // SAFETY: the structure is whole, and its texts outlive the call.
        if let Err(error) = unsafe { ShellExecuteExW(&mut asked) } {
            return Err(failed(if error.code() == ERROR_CANCELLED.to_hresult() {
                "Administrator permission is required to install the Recovery/DFU USB driver."
                    .to_owned()
            } else {
                format!(
                    "Recovery/DFU USB driver installation failed: {}",
                    error.message()
                )
            }));
        }
        // Copied out first, as 32-bit Windows packs the structure and its fields cannot be borrowed there.
        let process = asked.hProcess;
        if process.is_invalid() {
            return Err(failed("Failed to start Recovery/DFU USB driver installer."));
        }
        // SAFETY: Windows gave this handle to the caller, and it is closed once.
        let _owner = unsafe { OwnedHandle::from_raw_handle(process.0) };
        wait(process, goes_on)
    }

    fn wait(
        process: HANDLE,
        goes_on: &mut impl FnMut(Option<(&str, Option<f64>)>) -> bool,
    ) -> Result<(), Failure> {
        // SAFETY: the caller keeps the handle open.
        while unsafe { WaitForSingleObject(process, STOP_CHECK.as_millis() as u32) } == WAIT_TIMEOUT
        {
            if !goes_on(None) {
                return Err(Failure::Stopped);
            }
        }
        let mut code = u32::MAX;
        // SAFETY: as above, and the code is a local.
        let read = unsafe { GetExitCodeProcess(process, &mut code) };
        match (read, code) {
            (Ok(()), 0) => Ok(()),
            _ => Err(failed(format!(
                "Recovery/DFU USB driver installation failed (exit code {code})."
            ))),
        }
    }
}

#[cfg(unix)]
mod sys {
    use std::os::unix::process::CommandExt;
    use std::path::{Path, PathBuf};
    use std::process::Command;

    use super::Failure;

    /// An app started from the desktop may not have these in its `PATH`.
    pub const USUAL: &[&str] = &["/opt/homebrew/bin", "/usr/local/bin", "/usr/bin"];

    pub fn built(libraries: &Path) -> PathBuf {
        libraries.to_owned()
    }

    /// In a group of its own, which can be ended whole.
    pub fn apart(command: &mut Command) {
        command.process_group(0);
    }

    pub fn end_all(id: u32) {
        if let Ok(group) = i32::try_from(id) {
            // SAFETY: only a signal is sent, to the group made for the tool, which is not waited
            // for yet and so still has this number.
            unsafe { libc::killpg(group, libc::SIGKILL) };
        }
    }

    /// Neither system needs a driver.
    pub fn prepare(
        _libraries: &Path,
        _goes_on: &mut impl FnMut(Option<(&str, Option<f64>)>) -> bool,
    ) -> Result<(), Failure> {
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use std::fs;
    use std::time::Instant;

    use super::*;

    /// A folder with a pretend tool in it, which is deleted again.
    struct Tool(PathBuf, PathBuf);

    impl Tool {
        fn new(name: &str, windows: &str, unix: &str) -> Self {
            let folder = std::env::temp_dir().join(format!("rise-{name}-{}", std::process::id()));
            fs::create_dir_all(&folder).expect("a folder");
            let tool = folder.join(if cfg!(windows) { "tool.cmd" } else { "tool" });
            if cfg!(windows) {
                fs::write(&tool, format!("@echo off\r\n{windows}\r\n")).expect("written");
            } else {
                fs::write(&tool, format!("#!/bin/sh\n{unix}\n")).expect("written");
            }
            #[cfg(unix)]
            {
                use std::os::unix::fs::PermissionsExt;
                fs::set_permissions(&tool, fs::Permissions::from_mode(0o755)).expect("allowed");
            }
            Self(folder, tool)
        }
    }

    impl Drop for Tool {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }

    #[test]
    fn what_the_tool_says_is_passed_on() {
        let tool = Tool::new(
            "restore-says",
            "echo Asked %1 %2\r\necho Sending 12.5%%\r\necho ERROR: No such thing 1>&2\r\nexit /b 3",
            "echo Asked $1 $2\nprintf 'Sending 5%%\\rSending 12.5%%\\n'\necho 'ERROR: No such thing' >&2\nexit 3",
        );
        let mut lines = Vec::new();
        let arguments = ["-e".to_owned(), "a b.ipsw".to_owned()];
        let result = run(&tool.1, &arguments, |line| {
            lines.extend(line.map(|(line, percent)| (line.replace('"', ""), percent)));
            true
        });
        assert_eq!(result, Err(failed("ERROR: No such thing")));
        assert!(lines.contains(&("Asked -e a b.ipsw".to_owned(), None)));
        assert!(lines.contains(&("Sending 12.5%".to_owned(), Some(12.5))));
        #[cfg(unix)]
        assert!(lines.contains(&("Sending 5%".to_owned(), Some(5.0))));
    }

    #[test]
    fn a_tool_that_is_stopped_ends_with_what_it_started() {
        let tool = Tool::new(
            "restore-stops",
            "echo Started\r\nping -n 30 127.0.0.1 >nul",
            "echo Started\nsleep 30",
        );
        let since = Instant::now();
        let mut has_started = false;
        let result = run(&tool.1, &[], |line| {
            has_started |= line.is_some();
            !has_started
        });
        assert_eq!(result, Err(Failure::Stopped));
        assert!(since.elapsed() < Duration::from_secs(10));
        // Windows would not delete a folder that something still runs in.
        fs::remove_dir_all(&tool.0).expect("nothing uses it");
        assert_eq!(run(&tool.1, &[], |_| false), Err(Failure::Stopped));
    }

    #[cfg(windows)]
    #[test]
    fn a_path_cannot_end_the_text_it_is_in() {
        let script = sys::script(Path::new(r"C:\It's here"));
        assert!(script.contains(r"'C:\It''s here\apple-recovery-winusb.cer'"));
        assert!(script.ends_with(r"/add-driver 'C:\It''s here\apple-recovery-winusb.inf' /install"));
        assert!(!script.contains('"'));
    }
}
