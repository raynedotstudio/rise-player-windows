//! The original Magnetosphere, a preset for listeners who have taken it out of their own copy of
//! iTunes. It runs in a program of its own, `rise-magnetosphere`, as it is Intel code: this asks for
//! pictures.

use std::fs::File;
use std::io::{Error, ErrorKind, Read, Result, Write};
use std::path::Path;
use std::process::{Child, ChildStdin, Command, Stdio};
use std::sync::atomic::{AtomicU32, Ordering};
use std::sync::mpsc::{channel, Receiver};
use std::time::Duration;

use rise_eel::Sound;

use crate::sys::{leave_out_window, Shared};

/// Beside the component.
const PROGRAM: &str = if cfg!(windows) {
    "rise-magnetosphere.exe"
} else {
    "rise-magnetosphere"
};
/// What the memory's name begins with. macOS has room for 31 letters in all.
const NAME: &str = if cfg!(windows) {
    "Local\\rise-magnetosphere-"
} else {
    "/rise-mag-"
};
const COMPONENT: &str = "VisualizerService";
/// The most pixels there is room for. `rise-magnetosphere` has to agree.
const MOST_PIXELS: usize = 1 << 20;
/// How many styles it has. It begins with the first and only knows how to go on to the next.
const STYLES: u32 = 20;
/// How many of the newest samples it is given.
const SAMPLES: usize = 512;
/// It compiles its shaders before the first picture.
const STARTS_WITHIN: Duration = Duration::from_secs(20);
const DRAWS_WITHIN: Duration = Duration::from_secs(3);
/// What it answers when its picture is from the bottom row up. Its first version turned pictures
/// around itself, and answered with another number.
const UPSIDE_DOWN: u8 = 2;

/// What a picture is drawn from.
#[derive(Debug, Clone, Copy, PartialEq)]
pub(crate) struct Wanted {
    pub size: (u32, u32),
    /// Another number is another song.
    pub song: u32,
    /// Which of its [`STYLES`]. Without one, it goes on to the next with each song.
    pub style: Option<u32>,
}

pub(crate) struct Magnetosphere {
    child: Child,
    requests: ChildStdin,
    answers: Receiver<u8>,
    shared: Shared,
    request: Vec<u8>,
    /// The size of the picture that is being drawn meanwhile.
    awaited: Option<(u32, u32)>,
    has_drawn: bool,
    is_upside_down: bool,
    /// The song it was told of last, and the style it has since.
    song: Option<u32>,
    style: u32,
}

/// Whether a preset's file is Apple's component rather than a preset that is drawn here.
pub(crate) fn is_component(file: &Path) -> bool {
    file.file_name().is_some_and(|name| name == COMPONENT)
}

impl Magnetosphere {
    pub fn start(component: &Path) -> Result<Self> {
        static STARTED: AtomicU32 = AtomicU32::new(0);
        let folder = component.parent().ok_or(ErrorKind::NotFound)?;
        let name = format!(
            "{NAME}{}-{}",
            std::process::id(),
            STARTED.fetch_add(1, Ordering::Relaxed)
        );
        let shared = Shared::new(&name, MOST_PIXELS)?;
        // What it has to say about the driver, or about why it stopped.
        let log = File::create(folder.join("log.txt")).map_or_else(|_| Stdio::null(), Stdio::from);
        let mut command = Command::new(folder.join(PROGRAM));
        command
            .arg(component)
            .arg(&name)
            .current_dir(folder)
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(log);
        let mut child = leave_out_window(&mut command).spawn()?;
        let (Some(requests), Some(mut said)) = (child.stdin.take(), child.stdout.take()) else {
            return Err(ErrorKind::BrokenPipe.into());
        };
        let (answer, answers) = channel();
        // Waiting for a pipe can take forever, and this gives up.
        std::thread::Builder::new()
            .name("Magnetosphere".into())
            .stack_size(64 << 10)
            .spawn(move || {
                let mut byte = [0];
                while said.read_exact(&mut byte).is_ok() && answer.send(byte[0]).is_ok() {}
            })?;
        Ok(Self {
            child,
            requests,
            answers,
            shared,
            request: Vec::with_capacity(16 + 2 * SAMPLES * 4),
            awaited: None,
            has_drawn: false,
            is_upside_down: false,
            song: None,
            style: 0,
        })
    }

    /// Shows the next picture to `take`, as `0x..RRGGBB`, and whether it starts with its bottom row.
    /// The one after is drawn while this one is shown, so what is wanted shows a picture later.
    pub fn draw(
        &mut self,
        wanted: Wanted,
        sound: &Sound,
        take: impl FnOnce(&[u32], bool),
    ) -> Result<()> {
        if self.awaited.is_none() {
            self.ask(wanted, sound)?;
        }
        if self.awaited.is_some_and(|awaited| awaited != wanted.size) {
            self.wait()?;
            self.ask(wanted, sound)?;
        }
        self.wait()?;
        // The other program does not write before it is asked again. `ask` has seen to there being
        // room for so many.
        let count = wanted.size.0 as usize * wanted.size.1 as usize;
        take(&self.shared.pixels()[..count], self.is_upside_down);
        self.ask(wanted, sound)
    }

    fn ask(&mut self, wanted: Wanted, sound: &Sound) -> Result<()> {
        let Wanted { size, song, style } = wanted;
        if size.0 as usize * size.1 as usize > MOST_PIXELS {
            return Err(ErrorKind::InvalidInput.into());
        }
        // It is not told of songs while its style is to stay, as each would change it.
        let song = match (self.song, style) {
            (Some(last), Some(_)) => last,
            _ => song,
        };
        if self.song.is_some_and(|last| last != song) {
            self.style = (self.style + 1) % STYLES;
        }
        let modes = style.map_or(0, |style| (style % STYLES + STYLES - self.style) % STYLES);
        self.style = (self.style + modes) % STYLES;
        self.song = Some(song);
        self.request.clear();
        for number in [size.0, size.1, song, modes] {
            self.request.extend(number.to_le_bytes());
        }
        for side in &sound.waveform {
            for sample in &side[Sound::SAMPLES - SAMPLES..] {
                self.request.extend(sample.to_le_bytes());
            }
        }
        self.requests.write_all(&self.request)?;
        self.awaited = Some(size);
        Ok(())
    }

    fn wait(&mut self) -> Result<()> {
        let within = if self.has_drawn {
            DRAWS_WITHIN
        } else {
            STARTS_WITHIN
        };
        let answer = self.answers.recv_timeout(within);
        let answer = answer.map_err(|_| Error::from(ErrorKind::TimedOut))?;
        self.is_upside_down = answer == UPSIDE_DOWN;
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

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Instant;

    /// Needs the listener's own files, which `get.ps1` or `get.sh` of `rise-magnetosphere` leaves in
    /// `target/magnetosphere`, or in the folder that `RISE_MAGNETOSPHERE` names. Pictures go to the
    /// folder that `RISE_PICTURES` names, as rows of `0xAARRGGBB`.
    #[test]
    #[ignore = "needs Magnetosphere from a copy of iTunes"]
    fn magnetosphere_draws_each_of_its_modes() {
        let folder = std::env::var_os("RISE_PICTURES").map(std::path::PathBuf::from);
        let component = std::env::var_os("RISE_MAGNETOSPHERE").map_or_else(
            || Path::new(env!("CARGO_MANIFEST_DIR")).join("../target/magnetosphere"),
            std::path::PathBuf::from,
        );
        let component = component.join(COMPONENT);
        let mut magnetosphere = Magnetosphere::start(&component).expect("started");
        let mut pixels = vec![];
        let mut sound = Sound::default();
        let mut wanted = Wanted {
            size: (640, 360),
            song: 1,
            style: None,
        };
        let (began, mut worst) = (Instant::now(), Duration::ZERO);
        for mode in 0..STYLES {
            wanted.style = Some(mode);
            let mut drawn = 0;
            for frame in 0..110 {
                // A drum twice a second over a chord.
                let time = (mode * 110 + frame) as f32 / 60.0;
                let beat = (time * 2.0).fract();
                for (side, samples) in sound.waveform.iter_mut().enumerate() {
                    for (n, sample) in samples.iter_mut().enumerate() {
                        let t = time + n as f32 / 44_100.0;
                        let tone = |hertz: f32| (t * hertz * std::f32::consts::TAU).sin();
                        *sample = tone(55.0) * (-9.0 * beat).exp() * 0.7
                            + (tone(330.0 + side as f32 * 110.0) + tone(1760.0)) * 0.1;
                    }
                }
                let asked = Instant::now();
                magnetosphere
                    .draw(wanted, &sound, |drawn, _| pixels = drawn.to_vec())
                    .expect("drawn");
                if mode + frame > 0 {
                    worst = worst.max(asked.elapsed());
                }
                // More than its background, which is one colour.
                drawn = drawn.max(pixels.iter().filter(|p| **p != pixels[0]).count());
                std::thread::sleep(Duration::from_millis(16).saturating_sub(asked.elapsed()));
            }
            assert!(drawn > 2000, "{drawn} pixels are drawn in mode {mode}");
            if let Some(folder) = &folder {
                let rows = pixels.chunks_exact(640).rev().flatten();
                let bytes: Vec<u8> = rows.flat_map(|p| p.to_le_bytes()).collect();
                std::fs::write(folder.join(format!("mode{mode:02}.bgra")), bytes).expect("written");
            }
        }
        println!(
            "2200 pictures in {:?}, at most {worst:?} each",
            began.elapsed()
        );
        // Another size, and another song.
        (wanted.size, wanted.song) = ((1280, 720), 2);
        let (began, mut count) = (Instant::now(), 0);
        for _ in 0..120 {
            magnetosphere
                .draw(wanted, &sound, |drawn, _| count = drawn.len())
                .expect("drawn");
        }
        println!("120 large pictures in {:?}", began.elapsed());
        assert_eq!(count, 1280 * 720);
    }
}
