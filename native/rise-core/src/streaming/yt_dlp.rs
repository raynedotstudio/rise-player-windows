//! Runs yt-dlp, which finds what plays behind a YouTube link. It is the listener's own copy: the
//! app does not come with one.

use std::io::{self, Read};
use std::path::{Path, PathBuf};
use std::process::{Child, Command, Stdio};
use std::sync::{mpsc, Arc, OnceLock};
use std::thread;
use std::time::Duration;

use crate::tasks::{Shared, Slots};

/// What the app calls itself when it asks for a stream. A stream's address can be signed for it.
pub(crate) const USER_AGENT: &str = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) RiseMediaPlayer/1.0";

const PATIENCE: Duration = Duration::from_secs(30);

/// Work the listener waits for has places of its own, so that a long album being got ready never
/// holds up the song that was just picked.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Urgency {
    Background,
    Now,
}

/// Runs a program and gives what it printed, or why there is nothing.
pub(crate) type Runner =
    dyn Fn(&Path, Vec<String>, Urgency) -> Result<String, String> + Send + Sync;

pub(crate) struct YtDlp {
    program: OnceLock<Option<PathBuf>>,
    folder: PathBuf,
    /// Its own cache, which saves a download and a puzzle for each video. `None` when it cannot be
    /// used.
    cache: OnceLock<Option<PathBuf>>,
    background: Slots,
    urgent: Slots,
    runner: Arc<Runner>,
}

impl std::fmt::Debug for YtDlp {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("YtDlp")
            .field("program", &self.program)
            .finish_non_exhaustive()
    }
}

impl YtDlp {
    /// `folder` is where yt-dlp may keep its cache.
    pub fn new(folder: PathBuf) -> Self {
        Self {
            program: OnceLock::new(),
            folder,
            cache: OnceLock::new(),
            background: Slots::new(4),
            urgent: Slots::new(2),
            runner: Arc::new(run),
        }
    }

    #[cfg(test)]
    pub fn fake(folder: PathBuf, runner: Arc<Runner>) -> Self {
        Self {
            program: OnceLock::from(Some(PathBuf::from("yt-dlp"))),
            runner,
            ..Self::new(folder)
        }
    }

    pub fn program(&self) -> Option<&Path> {
        self.program.get_or_init(find).as_deref()
    }

    pub fn cache(&self) -> Option<&Path> {
        self.cache
            .get_or_init(|| {
                std::fs::create_dir_all(&self.folder).ok()?;
                // mpv is told this folder in a list with commas, so one with a comma cannot be.
                let has_comma = self.folder.to_str().map_or(true, |path| path.contains(','));
                (!has_comma).then(|| self.folder.clone())
            })
            .as_deref()
    }

    /// Runs it, and gives what it printed; `Ok(None)` when it is not installed.
    pub async fn ask(&self, args: &[&str], urgency: Urgency) -> Result<Option<String>, String> {
        let Some(program) = self.program() else {
            return Ok(None);
        };
        let mut all = vec!["--no-config".to_owned()];
        match self.cache().and_then(Path::to_str) {
            Some(cache) => all.extend(["--cache-dir".to_owned(), cache.to_owned()]),
            None => all.push("--no-cache-dir".to_owned()),
        }
        all.extend(["--user-agent".to_owned(), USER_AGENT.to_owned()]);
        all.push("--no-warnings".to_owned());
        all.extend(args.iter().map(|&arg| arg.to_owned()));

        let slots = match urgency {
            Urgency::Background => &self.background,
            Urgency::Now => &self.urgent,
        };
        let _slot = slots.take().await;
        // Waiting for a process takes a thread, which is there only while the process is.
        let answer = Shared::<Option<Result<String, String>>>::empty();
        let (out, program, runner) = (answer.clone(), program.to_owned(), self.runner.clone());
        let started = thread::Builder::new()
            .name("yt-dlp".to_owned())
            .spawn(move || out.finish(Some(runner(&program, all, urgency))));
        if let Err(error) = started {
            return Err(format!("yt-dlp could not run: {error}"));
        }
        answer
            .get()
            .await
            .unwrap_or_else(|| Err("yt-dlp could not run.".to_owned()))
            .map(Some)
    }
}

fn find() -> Option<PathBuf> {
    let path = std::env::var_os("PATH")?;
    let found = std::env::split_paths(&path)
        .flat_map(|folder| [folder.join("yt-dlp.exe"), folder.join("yt-dlp")])
        .find(|file| file.is_file());
    found
}

#[cfg(windows)]
fn prepare(command: &mut Command, urgency: Urgency) {
    use std::os::windows::process::CommandExt;
    const CREATE_NO_WINDOW: u32 = 0x0800_0000;
    const BELOW_NORMAL_PRIORITY_CLASS: u32 = 0x4000;
    // Background searches must never make the player feel slow.
    command.creation_flags(match urgency {
        Urgency::Background => CREATE_NO_WINDOW | BELOW_NORMAL_PRIORITY_CLASS,
        Urgency::Now => CREATE_NO_WINDOW,
    });
}

#[cfg(unix)]
fn prepare(command: &mut Command, _: Urgency) {
    use std::os::unix::process::CommandExt;
    // A group of its own, so that it can be stopped with whatever it started.
    command.process_group(0);
}

/// Stops a process and what it started: yt-dlp is often a launcher for another process.
fn stop(child: &mut Child) {
    let id = child.id();
    #[cfg(windows)]
    let mut killer = Command::new("taskkill");
    #[cfg(windows)]
    killer.args(["/T", "/F", "/PID", &id.to_string()]);
    #[cfg(unix)]
    let mut killer = Command::new("kill");
    #[cfg(unix)]
    killer.args(["-9", "--", &format!("-{id}")]);
    prepare(&mut killer, Urgency::Now);
    let _ = killer
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .status();
    let _ = child.kill();
    let _ = child.wait();
}

fn read_all(mut pipe: impl Read + Send + 'static) -> mpsc::Receiver<Vec<u8>> {
    let (send, receive) = mpsc::channel();
    thread::spawn(move || {
        let mut bytes = Vec::new();
        let _ = pipe.read_to_end(&mut bytes);
        let _ = send.send(bytes);
    });
    receive
}

// It is owned by the thread that runs this, as `Runner` asks.
#[allow(clippy::needless_pass_by_value)]
fn run(program: &Path, args: Vec<String>, urgency: Urgency) -> Result<String, String> {
    run_for(program, &args, urgency, PATIENCE)
}

fn run_for(
    program: &Path,
    args: &[String],
    urgency: Urgency,
    patience: Duration,
) -> Result<String, String> {
    let could_not = |error: io::Error| format!("yt-dlp could not run: {error}");
    let mut command = Command::new(program);
    command
        .args(args)
        .stdin(Stdio::null())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped());
    prepare(&mut command, urgency);
    let mut child = command.spawn().map_err(could_not)?;
    // Both pipes are read together, so that it cannot stall on one that is full.
    let errors = child.stderr.take().map(read_all);
    let output = child.stdout.take().map(read_all);
    // The output ends with the process.
    let output = output.map_or(Ok(Vec::new()), |pipe| pipe.recv_timeout(patience));
    let Ok(output) = output else {
        stop(&mut child);
        return Err("yt-dlp took too long and was stopped.".to_owned());
    };
    let status = child.wait().map_err(could_not)?;
    if status.success() {
        return Ok(String::from_utf8_lossy(&output).into_owned());
    }
    let errors = errors
        .and_then(|pipe| pipe.recv_timeout(Duration::from_secs(1)).ok())
        .unwrap_or_default();
    // It ends with the reason it failed; what comes before is progress.
    let errors = String::from_utf8_lossy(&errors);
    let reason = errors.lines().map(str::trim).rfind(|line| !line.is_empty());
    let code = status.code().unwrap_or(-1);
    Err(format!(
        "yt-dlp failed ({code}): {}",
        reason.unwrap_or("no reason given")
    ))
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Instant;

    /// A command of the system's own shell.
    fn shell(line: &str, patience: Duration) -> Result<String, String> {
        let (program, first) = if cfg!(windows) {
            ("cmd", "/C")
        } else {
            ("sh", "-c")
        };
        let args = [first.to_owned(), line.to_owned()];
        run_for(Path::new(program), &args, Urgency::Background, patience)
    }

    #[test]
    fn a_program_is_run_and_its_failure_explained() {
        let patience = Duration::from_secs(20);
        assert_eq!(
            shell("echo hello", patience).as_deref().map(str::trim),
            Ok("hello")
        );
        let failure = shell("echo first 1>&2 && echo why 1>&2 && exit 3", patience);
        assert_eq!(failure, Err("yt-dlp failed (3): why".to_owned()));
        let missing = run_for(Path::new("no-such-program"), &[], Urgency::Now, patience);
        assert!(missing
            .expect_err("missing")
            .starts_with("yt-dlp could not run"));
    }

    #[test]
    fn a_program_that_hangs_is_stopped_with_what_it_started() {
        let started = Instant::now();
        let wait = if cfg!(windows) {
            "ping -n 20 127.0.0.1"
        } else {
            "sleep 20; echo done"
        };
        let answer = shell(wait, Duration::from_millis(300));
        assert_eq!(
            answer,
            Err("yt-dlp took too long and was stopped.".to_owned())
        );
        assert!(started.elapsed() < Duration::from_secs(10));
    }
}
