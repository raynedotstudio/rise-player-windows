//! The original Magnetosphere, a preset for listeners who have taken it out of their own copy of
//! iTunes. It runs in a program of its own, `rise-magnetosphere`, as it is Intel code: this asks for
//! pictures.

use std::fs::File;
use std::io::{Error, ErrorKind, Read, Result, Write};
use std::os::windows::process::CommandExt;
use std::path::Path;
use std::process::{Child, ChildStdin, Command, Stdio};
use std::sync::atomic::{AtomicU32, Ordering};
use std::sync::mpsc::{channel, Receiver};
use std::time::Duration;

use rise_eel::Sound;
use windows::core::HSTRING;
use windows::Win32::Foundation::{CloseHandle, HANDLE, INVALID_HANDLE_VALUE};
use windows::Win32::System::Memory::{
    CreateFileMappingW, MapViewOfFile, UnmapViewOfFile, FILE_MAP_READ, MEMORY_MAPPED_VIEW_ADDRESS,
    PAGE_READWRITE,
};
use windows::Win32::System::Threading::CREATE_NO_WINDOW;

/// Beside the component.
const PROGRAM: &str = "rise-magnetosphere.exe";
pub(super) const COMPONENT: &str = "VisualizerService";
/// The most pixels there is room for. `rise-magnetosphere` has to agree.
const MOST_PIXELS: usize = 1 << 20;
/// How many of the newest samples it is given.
const SAMPLES: usize = 512;
/// It compiles its shaders before the first picture.
const STARTS_WITHIN: Duration = Duration::from_secs(20);
const DRAWS_WITHIN: Duration = Duration::from_secs(3);

/// What a picture is drawn from.
#[derive(Debug, Clone, Copy, PartialEq)]
pub(super) struct Wanted {
    pub width: u32,
    pub height: u32,
    /// Another number is another song.
    pub song: u32,
    /// How many of its modes to go on.
    pub modes: u32,
}

/// Memory that both programs see.
struct Shared {
    handle: HANDLE,
    view: MEMORY_MAPPED_VIEW_ADDRESS,
}

pub(super) struct Magnetosphere {
    child: Child,
    requests: ChildStdin,
    answers: Receiver<()>,
    shared: Shared,
    /// The size of the picture that is being drawn meanwhile.
    awaited: Option<(u32, u32)>,
    has_drawn: bool,
}

/// Whether a preset's file is Apple's component rather than a preset that is drawn here.
pub(super) fn is_component(file: &Path) -> bool {
    file.file_name().is_some_and(|name| name == COMPONENT)
}

impl Magnetosphere {
    pub fn start(component: &Path) -> Result<Self> {
        static STARTED: AtomicU32 = AtomicU32::new(0);
        let folder = component.parent().ok_or(ErrorKind::NotFound)?;
        let name = format!(
            "Local\\rise-magnetosphere-{}-{}",
            std::process::id(),
            STARTED.fetch_add(1, Ordering::Relaxed)
        );
        let shared = Shared::new(&name)?;
        // What it has to say about the driver, or about why it stopped.
        let log = File::create(folder.join("log.txt")).map_or_else(|_| Stdio::null(), Stdio::from);
        let mut child = Command::new(folder.join(PROGRAM))
            .arg(component)
            .arg(&name)
            .current_dir(folder)
            .creation_flags(CREATE_NO_WINDOW.0)
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(log)
            .spawn()?;
        let (Some(requests), Some(mut said)) = (child.stdin.take(), child.stdout.take()) else {
            return Err(ErrorKind::BrokenPipe.into());
        };
        let (answer, answers) = channel();
        // Waiting for a pipe can take forever, and this gives up.
        std::thread::Builder::new()
            .name("Magnetosphere".into())
            .spawn(move || {
                let mut byte = [0];
                while said.read_exact(&mut byte).is_ok() && answer.send(()).is_ok() {}
            })?;
        Ok(Self {
            child,
            requests,
            answers,
            shared,
            awaited: None,
            has_drawn: false,
        })
    }

    /// Leaves the next picture in `pixels`, as `0x..RRGGBB` from the top row down. The one after is
    /// drawn while this one is shown, so what is wanted shows a picture later.
    pub fn draw(&mut self, wanted: Wanted, sound: &Sound, pixels: &mut Vec<u32>) -> Result<()> {
        let size = (wanted.width, wanted.height);
        if self.awaited.is_none() {
            self.ask(wanted, sound)?;
        }
        if self.awaited.is_some_and(|awaited| awaited != size) {
            self.wait()?;
            self.ask(Wanted { modes: 0, ..wanted }, sound)?;
        }
        self.wait()?;
        let count = wanted.width as usize * wanted.height as usize;
        pixels.clear();
        if pixels.capacity() < count {
            // Growing it would take up to twice as much, and keep it.
            *pixels = Vec::with_capacity(count);
        }
        // SAFETY: there is room for `MOST_PIXELS`, which `ask` has seen to, and the other program
        // does not write before it is asked again.
        pixels.extend_from_slice(unsafe {
            std::slice::from_raw_parts(self.shared.view.Value.cast::<u32>(), count)
        });
        self.ask(wanted, sound)
    }

    fn ask(&mut self, wanted: Wanted, sound: &Sound) -> Result<()> {
        let Wanted {
            width,
            height,
            song,
            modes,
        } = wanted;
        if width as usize * height as usize > MOST_PIXELS {
            return Err(ErrorKind::InvalidInput.into());
        }
        let mut request = Vec::with_capacity(16 + 2 * SAMPLES * 4);
        for number in [width, height, song, modes] {
            request.extend(number.to_le_bytes());
        }
        for side in &sound.waveform {
            for sample in &side[Sound::SAMPLES - SAMPLES..] {
                request.extend(sample.to_le_bytes());
            }
        }
        self.requests.write_all(&request)?;
        self.awaited = Some((width, height));
        Ok(())
    }

    fn wait(&mut self) -> Result<()> {
        let within = if self.has_drawn {
            DRAWS_WITHIN
        } else {
            STARTS_WITHIN
        };
        self.answers
            .recv_timeout(within)
            .map_err(|_| Error::from(ErrorKind::TimedOut))?;
        self.has_drawn = true;
        self.awaited = None;
        Ok(())
    }
}

impl Drop for Magnetosphere {
    fn drop(&mut self) {
        // It has nothing to save.
        let _ = self.child.kill();
        let _ = self.child.wait();
    }
}

impl Shared {
    fn new(name: &str) -> Result<Self> {
        let size = (MOST_PIXELS * 4) as u32;
        // SAFETY: this makes new memory, and the name lives through the call.
        unsafe {
            let handle = CreateFileMappingW(
                INVALID_HANDLE_VALUE,
                None,
                PAGE_READWRITE,
                0,
                size,
                &HSTRING::from(name),
            )?;
            let view = MapViewOfFile(handle, FILE_MAP_READ, 0, 0, size as usize);
            let shared = Self { handle, view };
            if shared.view.Value.is_null() {
                return Err(Error::last_os_error());
            }
            Ok(shared)
        }
    }
}

impl Drop for Shared {
    fn drop(&mut self) {
        // SAFETY: both are this one's, and nothing is read from them any more.
        unsafe {
            if !self.view.Value.is_null() {
                let _ = UnmapViewOfFile(self.view);
            }
            let _ = CloseHandle(self.handle);
        }
    }
}
