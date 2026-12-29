//! Runs Soloist, Spotify's player for other programs to control, and carries messages to and from
//! it. What is said is up to `rise-core`.

use std::io::{self, Read, Write};
use std::net::{Ipv4Addr, TcpStream};
use std::path::Path;
use std::process::{Child, Command, Stdio};
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
use std::thread;
use std::time::{Duration, Instant};

use rise_core::streaming::client::SoloistOrder;
use serde_json::Value;

const START_PATIENCE: Duration = Duration::from_secs(20);
const LOOK_EVERY: Duration = Duration::from_millis(15);
/// Far more than the longest queue it tells of.
const MOST_BYTES: u64 = 16 * 1024 * 1024;

/// What happened to the player.
#[derive(Debug)]
pub enum Happened {
    Said(Value),
    /// It ended by itself, with this exit code if there is one.
    Lost(Option<i32>),
}

type Tell = Arc<dyn Fn(Happened) + Send + Sync>;

/// The program while it runs.
struct Run {
    child: Mutex<Child>,
    /// Set once it listens. What is said before that waits in `early`.
    line: Mutex<Line>,
    is_stopped: Mutex<bool>,
    #[cfg(windows)]
    _job: Option<job::Job>,
}

#[derive(Default)]
struct Line {
    stream: Option<TcpStream>,
    early: Vec<String>,
}

pub struct Soloist {
    tell: Tell,
    run: Mutex<Option<Arc<Run>>>,
}

impl std::fmt::Debug for Soloist {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("Soloist").finish_non_exhaustive()
    }
}

fn lock<T>(mutex: &Mutex<T>) -> MutexGuard<'_, T> {
    mutex.lock().unwrap_or_else(PoisonError::into_inner)
}

impl Soloist {
    pub fn new(tell: Tell) -> Self {
        Self {
            tell,
            run: Mutex::new(None),
        }
    }

    /// `done` is called once, on any thread.
    pub fn order(&self, order: &SoloistOrder, done: Box<dyn FnOnce(Result<(), String>) + Send>) {
        match order {
            SoloistOrder::Run {
                program,
                args,
                input,
            } => {
                let (program, args, input) = (program.clone(), args.clone(), input.clone());
                thread::spawn(move || done(run(&program, &args, &input)));
            }
            SoloistOrder::Start {
                program,
                args,
                data,
            } => {
                self.stop();
                let port = data.join("ws.port");
                // One that was stopped has left its own.
                let _ = std::fs::remove_file(&port);
                match start(program, args) {
                    Ok(run) => {
                        *lock(&self.run) = Some(Arc::clone(&run));
                        let tell = Arc::clone(&self.tell);
                        thread::spawn(move || follow(&run, &port, &tell));
                        done(Ok(()));
                    }
                    Err(error) => {
                        // The one that gave the order is not done with it yet.
                        let tell = Arc::clone(&self.tell);
                        thread::spawn(move || tell(Happened::Lost(None)));
                        done(Err(error.to_string()));
                    }
                }
            }
            SoloistOrder::Say(text) => {
                if let Some(run) = &*lock(&self.run) {
                    let mut line = lock(&run.line);
                    match &mut line.stream {
                        // When it is gone, that is told by what reads from it.
                        Some(stream) => drop(say(stream, TEXT, text.as_bytes())),
                        None => line.early.push(text.clone()),
                    }
                }
                done(Ok(()));
            }
            SoloistOrder::Stop => {
                self.stop();
                done(Ok(()));
            }
            SoloistOrder::StartLibrespot(_) => done(Err("That is another player.".into())),
        }
    }

    fn stop(&self) {
        if let Some(run) = lock(&self.run).take() {
            *lock(&run.is_stopped) = true;
            let mut child = lock(&run.child);
            let _ = child.kill();
            let _ = child.wait();
        }
    }
}

impl Drop for Soloist {
    fn drop(&mut self) {
        self.stop();
    }
}

fn hide(command: &mut Command) -> &mut Command {
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        const CREATE_NO_WINDOW: u32 = 0x0800_0000;
        command.creation_flags(CREATE_NO_WINDOW);
    }
    command
}

fn run(program: &Path, args: &[String], input: &str) -> Result<(), String> {
    let mut command = Command::new(program);
    command
        .args(args)
        .stdin(Stdio::piped())
        .stdout(Stdio::null())
        .stderr(Stdio::piped());
    let mut child = hide(&mut command).spawn().map_err(|e| e.to_string())?;
    if let Some(mut pipe) = child.stdin.take() {
        // It may have ended before it read this; then it says why.
        let _ = pipe.write_all(input.as_bytes());
    }
    let output = child.wait_with_output().map_err(|e| e.to_string())?;
    if output.status.success() {
        return Ok(());
    }
    let why = String::from_utf8_lossy(&output.stderr).into_owned();
    let last = why.lines().map(str::trim).rfind(|line| !line.is_empty());
    Err(last.unwrap_or("no reason given").to_owned())
}

fn start(program: &Path, args: &[String]) -> io::Result<Arc<Run>> {
    let mut command = Command::new(program);
    command
        .args(args)
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null());
    let child = hide(&mut command).spawn()?;
    Ok(Arc::new(Run {
        #[cfg(windows)]
        _job: job::Job::holding(&child),
        child: Mutex::new(child),
        line: Mutex::default(),
        is_stopped: Mutex::new(false),
    }))
}

/// Passes on what the program says until it ends.
fn follow(run: &Run, port: &Path, tell: &Tell) {
    if let Some(mut stream) = connect(run, port) {
        let writer = stream.try_clone();
        if let Ok(mut writer) = writer {
            let mut line = lock(&run.line);
            for text in std::mem::take(&mut line.early) {
                let _ = say(&mut writer, TEXT, text.as_bytes());
            }
            line.stream = Some(writer);
        }
        let pong = |bytes: &[u8]| {
            if let Some(writer) = &mut lock(&run.line).stream {
                // As below, when it is gone the next read tells.
                let _ = say(writer, PONG, bytes);
            }
        };
        while let Ok(Some(text)) = hear(&mut stream, pong) {
            if let Ok(message) = serde_json::from_slice(&text) {
                if *lock(&run.is_stopped) {
                    return;
                }
                tell(Happened::Said(message));
            }
        }
    }
    if *lock(&run.is_stopped) {
        return;
    }
    // Without its messages it is of no use, even if it still runs.
    let code = {
        let mut child = lock(&run.child);
        let ended = child.try_wait().ok().flatten();
        let _ = child.kill();
        ended.or_else(|| child.wait().ok()).and_then(|s| s.code())
    };
    tell(Happened::Lost(code));
}

fn connect(run: &Run, port: &Path) -> Option<TcpStream> {
    let began = Instant::now();
    while began.elapsed() < START_PATIENCE && !*lock(&run.is_stopped) {
        if matches!(lock(&run.child).try_wait(), Ok(Some(_))) {
            return None;
        }
        let number = std::fs::read_to_string(port).ok();
        let number = number.and_then(|text| text.trim().parse::<u16>().ok());
        if let Some(stream) = number.and_then(|number| shake_hands(number).ok()) {
            return Some(stream);
        }
        thread::sleep(LOOK_EVERY);
    }
    None
}

// The WebSocket protocol, as far as a program on the same computer needs it (RFC 6455).

const TEXT: u8 = 1;
const CLOSE: u8 = 8;
const PING: u8 = 9;
const PONG: u8 = 10;

fn broken(why: &str) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidData, why)
}

fn shake_hands(port: u16) -> io::Result<TcpStream> {
    let mut stream = TcpStream::connect((Ipv4Addr::LOCALHOST, port))?;
    stream.set_nodelay(true)?;
    stream.set_read_timeout(Some(Duration::from_secs(5)))?;
    // The key only keeps web caches from answering, and there are none in between.
    write!(
        stream,
        "GET / HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n\
         Sec-WebSocket-Key: cmlzZSBtZWRpYSBwbGF5ZQ==\r\nSec-WebSocket-Version: 13\r\n\r\n"
    )?;
    // A byte at a time, as the first message can come right after.
    let mut head = Vec::new();
    let mut byte = [0];
    while !head.ends_with(b"\r\n\r\n") {
        stream.read_exact(&mut byte)?;
        head.push(byte[0]);
        if head.len() > 8 * 1024 {
            return Err(broken("the answer is too long"));
        }
    }
    if !head.starts_with(b"HTTP/1.1 101") {
        return Err(broken("the connection was refused"));
    }
    stream.set_read_timeout(None)?;
    Ok(stream)
}

fn say(stream: &mut impl Write, kind: u8, bytes: &[u8]) -> io::Result<()> {
    let mut frame = vec![0x80 | kind];
    match bytes.len() {
        length @ 0..=125 => frame.push(0x80 | length as u8),
        length @ 126..=0xFFFF => {
            frame.push(0x80 | 126);
            frame.extend((length as u16).to_be_bytes());
        }
        length => {
            frame.push(0x80 | 127);
            frame.extend((length as u64).to_be_bytes());
        }
    }
    // What a client says has to be masked, which a mask of zeros does without changing it.
    frame.extend([0; 4]);
    frame.extend(bytes);
    stream.write_all(&frame)
}

/// The next message; `None` when it said goodbye. A ping, which can come between the parts of a
/// message, is given to `pong` to be answered.
fn hear(stream: &mut impl Read, mut pong: impl FnMut(&[u8])) -> io::Result<Option<Vec<u8>>> {
    let mut text = Vec::new();
    loop {
        let mut head = [0; 2];
        stream.read_exact(&mut head)?;
        let (is_last, kind) = (head[0] & 0x80 != 0, head[0] & 0x0F);
        let length = match head[1] & 0x7F {
            126 => {
                let mut more = [0; 2];
                stream.read_exact(&mut more)?;
                u64::from(u16::from_be_bytes(more))
            }
            127 => {
                let mut more = [0; 8];
                stream.read_exact(&mut more)?;
                u64::from_be_bytes(more)
            }
            length => u64::from(length),
        };
        if text.len() as u64 + length > MOST_BYTES {
            return Err(broken("the message is too long"));
        }
        let mut bytes = vec![0; length as usize];
        stream.read_exact(&mut bytes)?;
        match kind {
            CLOSE => return Ok(None),
            PING => pong(&bytes),
            PONG => {}
            _ => {
                text.extend(bytes);
                if is_last {
                    return Ok(Some(text));
                }
            }
        }
    }
}

/// Ends the program with this one, however this one ends.
#[cfg(windows)]
mod job {
    use std::os::windows::io::AsRawHandle;
    use std::process::Child;

    use windows::core::PCWSTR;
    use windows::Win32::Foundation::{CloseHandle, HANDLE};
    use windows::Win32::System::JobObjects::{
        AssignProcessToJobObject, CreateJobObjectW, JobObjectExtendedLimitInformation,
        SetInformationJobObject, JOBOBJECT_EXTENDED_LIMIT_INFORMATION,
        JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE,
    };

    pub struct Job(HANDLE);

    // SAFETY: a handle can be used and closed on any thread.
    unsafe impl Send for Job {}
    // SAFETY: as above; nothing is done with it but closing it.
    unsafe impl Sync for Job {}

    impl Job {
        pub fn holding(child: &Child) -> Option<Self> {
            // SAFETY: neither a name nor rights are given.
            let job = Self(unsafe { CreateJobObjectW(None, PCWSTR::null()) }.ok()?);
            let mut limits = JOBOBJECT_EXTENDED_LIMIT_INFORMATION::default();
            limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            // SAFETY: the pointer and length are those of `limits`, and both handles are open.
            unsafe {
                SetInformationJobObject(
                    job.0,
                    JobObjectExtendedLimitInformation,
                    std::ptr::addr_of!(limits).cast(),
                    size_of_val(&limits) as u32,
                )
                .ok()?;
                AssignProcessToJobObject(job.0, HANDLE(child.as_raw_handle())).ok()?;
            }
            Some(job)
        }
    }

    impl Drop for Job {
        fn drop(&mut self) {
            // SAFETY: it was opened here, and is closed once.
            let _ = unsafe { CloseHandle(self.0) };
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_message_is_heard_as_it_was_said() {
        for length in [0, 5, 125, 126, 70_000] {
            let mut frame = Vec::new();
            say(&mut frame, TEXT, &vec![b'a'; length]).expect("said");
            // What a server says is not masked.
            let masked = frame[1] & 0x7F;
            let at = 2 + match masked {
                126 => 2,
                127 => 8,
                _ => 0,
            };
            frame[1] = masked;
            frame.drain(at..at + 4);
            let text = hear(&mut frame.as_slice(), |_| {}).expect("heard");
            assert_eq!(text.map(|text| text.len()), Some(length));
        }
    }

    #[test]
    fn a_message_in_parts_is_put_together() {
        let frames = [
            &[0x01, 2, b'a', b'b'][..],
            &[0x89, 1, b'!'],
            &[0x80, 1, b'c'],
            &[0x88, 0],
        ]
        .concat();
        let mut source = frames.as_slice();
        let mut pongs = Vec::new();
        let mut next = || hear(&mut source, |bytes| pongs.push(bytes.to_vec())).expect("heard");
        assert_eq!(next(), Some(b"abc".to_vec()));
        assert_eq!(next(), None);
        assert_eq!(pongs, [b"!".to_vec()]);
    }

    #[test]
    fn a_program_that_cannot_run_is_lost() {
        let (send, receive) = std::sync::mpsc::channel();
        let soloist = Soloist::new(Arc::new(move |happened| {
            if let Happened::Lost(_) = happened {
                let _ = send.send(());
            }
        }));
        let order = SoloistOrder::Start {
            program: "no-such-program".into(),
            args: Vec::new(),
            data: std::env::temp_dir().join("no-such-folder"),
        };
        soloist.order(&order, Box::new(|result| assert!(result.is_err())));
        assert!(receive.recv_timeout(Duration::from_secs(5)).is_ok());
    }
}
