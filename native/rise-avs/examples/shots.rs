//! Draws all presets of a folder with made up music, writes some pictures of each and says how long
//! a frame takes.
//!
//! `cargo run --release -p rise-avs --example shots -- <presets> <pictures> [width height]`

use std::error::Error;
use std::f64::consts::PI;
use std::fs;
use std::path::Path;
use std::time::Instant;

use rise_avs::Avs;
use rise_eel::Sound;

const RATE: f64 = 44_100.0;
const FRAMES_A_SECOND: usize = 40;
const SECONDS: usize = 4;

/// The pictures are of these moments.
const SHOTS: [usize; 3] = [20, 80, 159];

fn main() -> Result<(), Box<dyn Error>> {
    let arguments: Vec<String> = std::env::args().skip(1).collect();
    let [presets, pictures, rest @ ..] = arguments.as_slice() else {
        return Err("give a folder of presets and one for the pictures".into());
    };
    let (width, height) = match rest {
        [width, height, ..] => (width.parse()?, height.parse()?),
        _ => (640, 360),
    };
    fs::create_dir_all(pictures)?;
    let mut music = Music::default();
    let sounds: Vec<Sound> = (0..FRAMES_A_SECOND * SECONDS)
        .map(|frame| music.at(frame as f64 / FRAMES_A_SECOND as f64))
        .collect();

    let mut files: Vec<_> = fs::read_dir(presets)?
        .filter_map(Result::ok)
        .map(|entry| entry.path())
        .filter(|path| path.extension().is_some_and(|kind| kind == "avs"))
        .collect();
    files.sort();
    for path in files {
        let name = path.file_stem().unwrap_or_default().to_string_lossy();
        let Some(mut avs) = Avs::read(&fs::read(&path)?) else {
            println!("not a preset  {name}");
            continue;
        };
        let mut time = 0.0;
        let mut longest: f64 = 0.0;
        let mut notes = String::new();
        for (frame, sound) in sounds.iter().enumerate() {
            let seconds = frame as f64 / FRAMES_A_SECOND as f64;
            let start = Instant::now();
            let image = avs.draw(sound, seconds, width, height);
            let taken = start.elapsed().as_secs_f64() * 1000.0;
            time += taken;
            longest = longest.max(taken);
            if let Some(shot) = SHOTS.iter().position(|shot| *shot == frame) {
                let lit = image.iter().filter(|pixel| **pixel != 0).count();
                notes += &format!(" {:5.1}%", lit as f64 * 100.0 / image.len() as f64);
                let file = format!("{name}.{shot}.bmp");
                write_picture(&Path::new(pictures).join(file), image, width)?;
            }
        }
        let mean = time / sounds.len() as f64;
        println!("{mean:6.2} ms, at most {longest:6.2}, lit{notes}  {name}");
    }
    Ok(())
}

fn write_picture(path: &Path, image: &[u32], width: usize) -> std::io::Result<()> {
    let size = image.len() as u32 * 4;
    let mut file = b"BM".to_vec();
    for value in [54 + size, 0, 54, 40, width as u32] {
        file.extend(value.to_le_bytes());
    }
    // Less than no height means that the first line is the top one.
    file.extend((-((image.len() / width) as i32)).to_le_bytes());
    file.extend([1, 0, 32, 0]);
    file.extend([0; 24]);
    file.extend(image.iter().flat_map(|pixel| pixel.to_le_bytes()));
    fs::write(path, file)
}

/// A drum on each beat, a bass, hats and a melody, 120 beats a minute.
#[derive(Default)]
struct Music {
    noise: u32,
}

impl Music {
    fn noise(&mut self) -> f64 {
        self.noise = self
            .noise
            .wrapping_mul(1_664_525)
            .wrapping_add(1_013_904_223);
        f64::from(self.noise >> 8) / f64::from(1 << 23) - 1.0
    }

    fn sample(&mut self, time: f64, side: usize) -> f64 {
        let beat = time % 0.5;
        let drum = (2.0 * PI * (50.0 * beat - 20.0 * (-beat * 30.0).exp() / 3.0)).sin();
        let drum = drum * (-beat * 9.0).exp() * 0.8;
        let bass_note = [55.0, 55.0, 82.4, 73.4][(time * 2.0) as usize % 4];
        let bass = (2.0 * PI * bass_note * time).sin() + 0.4 * (4.0 * PI * bass_note * time).sin();
        let hat = self.noise() * (-((time + 0.25) % 0.25) * 40.0).exp() * 0.25;
        let note = [440.0, 523.3, 659.3, 587.3, 784.0, 659.3, 523.3, 493.9];
        let note = note[(time * 4.0) as usize % 8] * if side == 0 { 1.0 } else { 1.005 };
        let melody: f64 = (1..6)
            .map(|over| (2.0 * PI * note * f64::from(over) * time).sin() / f64::from(over))
            .sum();
        (drum + bass * 0.22 + hat + melody * 0.14 * (-(time % 0.25) * 4.0).exp()).clamp(-1.0, 1.0)
    }

    /// What is heard at a time: 576 samples, and how loud 576 frequencies are.
    fn at(&mut self, time: f64) -> Sound {
        const COUNT: usize = 1152;
        let mut sound = Sound::default();
        for side in 0..2 {
            let samples: Vec<f64> = (0..COUNT)
                .map(|at| self.sample(time + at as f64 / RATE, side))
                .collect();
            for (to, from) in sound.waveform[side].iter_mut().zip(&samples) {
                *to = *from as f32;
            }
            for (band, to) in sound.spectrum[side].iter_mut().enumerate() {
                let step = PI * band as f64 / Sound::SAMPLES as f64;
                let (mut real, mut imaginary) = (0.0, 0.0);
                for (at, sample) in samples.iter().enumerate() {
                    let window = 0.5 - 0.5 * (2.0 * PI * at as f64 / COUNT as f64).cos();
                    let (sin, cos) = (step * at as f64).sin_cos();
                    real += sample * window * cos;
                    imaginary += sample * window * sin;
                }
                *to = (real.hypot(imaginary) / 160.0).min(1.0) as f32;
            }
        }
        sound
    }
}
