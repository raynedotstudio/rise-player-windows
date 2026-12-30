//! What OpenGL draws has to look like what Direct3D draws.

use super::*;
use crate::preset::Preset;
use rise_eel::Sound;
use std::sync::{Mutex, MutexGuard, PoisonError};

const SIZE: [u32; 2] = [160, 90];

fn sound() -> Sound {
    let mut sound = Sound::default();
    for channel in &mut sound.waveform {
        for (n, sample) in channel.iter_mut().enumerate() {
            *sample = (n as f32 * 0.1).sin() * 0.5;
        }
    }
    sound
}

/// Goes last, once the card is closed.
struct Turn(Card, #[allow(dead_code)] MutexGuard<'static, ()>);

impl std::ops::Deref for Turn {
    type Target = Card;

    fn deref(&self) -> &Card {
        &self.0
    }
}

/// Computers that only run tests can be without any OpenGL. One test at a time has it, as a driver
/// was seen to crash when several threads each had their own.
fn card() -> Option<Turn> {
    static TURN: Mutex<()> = Mutex::new(());
    let turn = TURN.lock().unwrap_or_else(PoisonError::into_inner);
    Card::open()
        .map_err(|problem| println!("There is no OpenGL here: {problem}"))
        .ok()
        .map(|card| Turn(card, turn))
}

/// The colours after some pictures, and what was wrong.
fn drawn(card: &Card, preset: &str) -> (Vec<u32>, Vec<String>) {
    let mut renderer = Renderer::<Card>::new(card).expect("a renderer");
    renderer.seed(7);
    renderer.load(Preset::read(preset));
    let canvas = card.canvas(SIZE).expect("a canvas");
    for _ in 0..4 {
        let drawn = renderer.draw(&sound(), 1.0 / 60.0, canvas.target(), SIZE[0], SIZE[1]);
        drawn.expect("a picture");
    }
    let mut pixels = Vec::new();
    card.read(&canvas, &mut pixels);
    (pixels, renderer.problems().to_vec())
}

fn is_near(is: u32, should: u32) -> bool {
    let pairs = is.to_be_bytes().into_iter().zip(should.to_be_bytes());
    pairs.into_iter().all(|(is, should)| is.abs_diff(should) < 3)
}

#[test]
fn shaders_get_their_numbers() {
    let Some(card) = card() else { return };
    let (pixels, problems) = drawn(
        &card,
        "MILKDROP_PRESET_VERSION=201\nPSVERSION=2\nfWaveAlpha=0\n\
         per_frame_1=q5=0.5;\n\
         warp_1=`shader_body { ret = float3(q5, 0, 0.25); }\n\
         comp_1=`float own = 0.25;\n\
         comp_2=`shader_body {\n\
         comp_3=`ret = GetPixel(uv) + float3(0, texsize.x / 640, 0) + GetBlur1(uv)*own;\n\
         comp_4=`}",
    );
    assert_eq!(problems, [""; 0]);
    let middle = pixels[45 * 160 + 80];
    assert!(is_near(middle, 0xFF9F_4050), "{middle:08x}");
}

#[test]
fn the_top_is_at_the_top() {
    let Some(card) = card() else { return };
    let (pixels, problems) = drawn(
        &card,
        "MILKDROP_PRESET_VERSION=201\nPSVERSION=2\nfWaveAlpha=0\n\
         warp_1=`shader_body { ret = float3(uv.x, uv.y, 0); }\n\
         comp_1=`shader_body { ret = tex2D(sampler_main, uv).xyz; }",
    );
    assert_eq!(problems, [""; 0]);
    let at = |x: usize, y: usize| pixels[y * 160 + x];
    assert!(at(155, 3) >> 16 & 0xFF > 230 && at(155, 3) >> 8 & 0xFF < 20);
    assert!(at(3, 86) >> 16 & 0xFF < 20 && at(3, 86) >> 8 & 0xFF > 230);
}

#[test]
fn broken_shaders_are_replaced() {
    let Some(card) = card() else { return };
    let (pixels, problems) = drawn(
        &card,
        "MILKDROP_PRESET_VERSION=201\nPSVERSION=2\nwave_a=1\n\
         warp_1=`shader_body { ret = nothing; }\n\
         comp_1=`shader_body { ret = tex2D(sampler_main, uv).xyz + 0.2; }",
    );
    assert_eq!(problems.len(), 1);
    assert!(problems[0].contains("nothing"), "{problems:?}");
    assert!(pixels.iter().all(|pixel| pixel >> 16 & 0xFF >= 50));
}

/// The colours that Direct3D has after the same pictures.
#[cfg(windows)]
mod beside_direct3d {
    use super::*;
    use crate::d3d11::tests::device;

    const MANY: [u32; 2] = [320, 180];
    const PICTURES: u32 = 20;

    fn theirs(card: &crate::d3d11::Card, preset: &str) -> (Vec<u32>, Vec<String>) {
        let mut renderer = Renderer::<crate::d3d11::Card>::on(card.clone()).expect("a renderer");
        renderer.seed(7);
        renderer.load(Preset::read(preset));
        let canvas = crate::card::Card::canvas(card, MANY).expect("a canvas");
        for _ in 0..PICTURES {
            let drawn = renderer.draw(&sound(), 1.0 / 60.0, &canvas.target, MANY[0], MANY[1]);
            drawn.expect("a picture");
        }
        let colours = card.colours(&canvas).expect("its colours");
        let pixels = colours
            .iter()
            .map(|[red, green, blue, alpha]| u32::from_be_bytes([*alpha, *red, *green, *blue]));
        (pixels.collect(), renderer.problems().to_vec())
    }

    fn ours(card: &Card, preset: &str) -> (Vec<u32>, Vec<String>) {
        let mut renderer = Renderer::<Card>::new(card).expect("a renderer");
        renderer.seed(7);
        renderer.load(Preset::read(preset));
        let canvas = card.canvas(MANY).expect("a canvas");
        for _ in 0..PICTURES {
            let drawn = renderer.draw(&sound(), 1.0 / 60.0, canvas.target(), MANY[0], MANY[1]);
            drawn.expect("a picture");
        }
        let mut pixels = Vec::new();
        card.read(&canvas, &mut pixels);
        (pixels, renderer.problems().to_vec())
    }

    /// How far two pictures are apart, of 255. Each is made a quarter as wide and high first, as
    /// chaos moves single pixels.
    fn apart(one: &[u32], other: &[u32]) -> f32 {
        const PART: usize = 4;
        let (width, height) = (MANY[0] as usize, MANY[1] as usize);
        let small = |pixels: &[u32]| {
            let mut sums = vec![0_u32; (width / PART) * (height / PART) * 3];
            for (at, pixel) in pixels.iter().enumerate() {
                let (x, y) = (at % width / PART, at / width / PART);
                for (part, shift) in [16, 8, 0].into_iter().enumerate() {
                    sums[(y * (width / PART) + x) * 3 + part] += pixel >> shift & 0xFF;
                }
            }
            sums
        };
        let (one, other) = (small(one), small(other));
        let sum: u32 = one.iter().zip(&other).map(|(a, b)| a.abs_diff(*b)).sum();
        sum as f32 / (one.len() * PART * PART) as f32
    }

    #[test]
    fn plain_presets_look_the_same() {
        let Some(card) = card() else { return };
        let direct3d = crate::d3d11::Card::new(&device()).expect("a card");
        for preset in [
            "nWaveMode=0\nfWaveAlpha=1\nzoom=1.02",
            "nWaveMode=6\nfWaveAlpha=1\nbAdditiveWaves=1\nfVideoEchoAlpha=0.5\nfVideoEchoZoom=2\n\
             nVideoEchoOrientation=3\nrot=0.1\nwarp=1",
            "nMotionVectorsX=12\nnMotionVectorsY=9\nmv_a=1\nob_size=0.05\nob_a=1\nob_r=1\n\
             bInvert=1\nfDecay=0.9",
        ] {
            let ((one, _), (other, _)) = (ours(&card, preset), theirs(&direct3d, preset));
            let apart = apart(&one, &other);
            assert!(apart < 2.0, "{apart}: {preset}");
        }
    }

    /// What is no number, or no end of one, becomes the same colour. `uv.x - 2` is always below 0, and
    /// neither compiler knows.
    #[test]
    fn odd_numbers_look_the_same() {
        let Some(card) = card() else { return };
        let direct3d = crate::d3d11::Card::new(&device()).expect("a card");
        let mut wrong = Vec::new();
        for what in [
            "sqrt(uv.x - 2)",
            "1 / sqrt(uv.x - 2)",
            "0.5 + 0.1 / sqrt(uv.x - 2)",
            "saturate(sqrt(uv.x - 2)) + 0.5",
            "abs(sqrt(uv.x - 2)) + 0.5",
            "pow(uv.x - 2, 0.5) + 0.5",
            "pow(uv.x - 2, 2) * 0.2",
            "pow(uv.x - 2, 3) * -0.1",
            "pow(uv.x - 2, q1) + 0.5",
            "pow(uv.x * 0, q1) + 0.5",
            "pow(uv.x * 0, q2) * 0.5",
            "log(uv.x - 2) + 0.5",
            "max(sqrt(uv.x - 2), 0.5)",
            "min(sqrt(uv.x - 2), 0.5)",
            "clamp(sqrt(uv.x - 2), 0.2, 0.7)",
            "lerp(sqrt(uv.x - 2), 0.5, 0.5)",
            "normalize(uv * 0).x + 0.5",
            "0.5 / (uv.x * 0)",
            "(uv.x * 0) / (uv.y * 0) + 0.5",
            "sqrt(uv.x - 2) > 0 ? 0.3 : 0.6",
            "asin(uv.x + 2) + 0.5",
            "atan2(uv.x * 0, uv.y * 0) + 0.5",
            "fmod(uv.x, uv.y * 0) + 0.5",
            "tan(uv.x * 0 + 1.5707963) * 0.0001",
            "frac(sqrt(uv.x - 2)) + 0.5",
            "tex2D(sampler_noise_lq, sqrt(uv - 2)).x * 0 + 0.5",
        ] {
            let preset = format!(
                "MILKDROP_PRESET_VERSION=201\nPSVERSION=2\nfWaveAlpha=0\nper_frame_1=q1=0.5;q2=0;\n\
                 warp_1=`shader_body {{ ret = 0; }}\ncomp_1=`shader_body {{ ret = {what}; }}"
            );
            let ((one, _), (other, _)) = (ours(&card, &preset), theirs(&direct3d, &preset));
            let at = (MANY[1] / 2 * MANY[0] + MANY[0] / 2) as usize;
            if !is_near(one[at], other[at]) {
                wrong.push(format!("{what}: {:08x}, not {:08x}", one[at], other[at]));
            }
        }
        assert!(wrong.is_empty(), "{wrong:#?}");
    }

    /// `RISE_PRESETS` says where the presets are. `RISE_PART` (`1/4`) is for only a part of them.
    #[test]
    #[ignore = "needs a folder of presets"]
    fn real_presets_look_the_same() {
        let folder = std::env::var_os("RISE_PRESETS").expect("RISE_PRESETS");
        let part = std::env::var("RISE_PART").unwrap_or("0/1".into());
        let (part, parts) = part.split_once('/').expect("a part");
        let (part, parts): (usize, usize) = (part.parse().unwrap(), parts.parse().unwrap());
        let card = card().expect("OpenGL");
        let direct3d = crate::d3d11::Card::new(&device()).expect("a card");
        let files = std::fs::read_dir(folder).expect("a folder").flatten();
        let mut files: Vec<_> = files.map(|file| file.path()).collect();
        files.retain(|file| file.extension().is_some_and(|end| end == "milk"));
        files.sort();
        let mut counts = [0; 4];
        let mut refused = 0;
        for file in files.iter().skip(part).step_by(parts) {
            let text = std::fs::read(file).expect("a preset");
            let text = String::from_utf8_lossy(&text);
            let ((one, problems), (other, others)) = (ours(&card, &text), theirs(&direct3d, &text));
            let apart = apart(&one, &other);
            let name = file.file_stem().unwrap_or_default().to_string_lossy();
            if problems.len() > others.len() {
                refused += 1;
                println!("REFUSED {name}: {problems:?}");
            }
            let grade = [2.0, 8.0, 20.0].iter().filter(|most| apart > **most).count();
            counts[grade] += 1;
            if grade > 1 {
                let light = |pixels: &[u32]| {
                    let sum: u64 = pixels.iter().map(|p| u64::from(p >> 8 & 0xFF)).sum();
                    sum / pixels.len() as u64
                };
                let (one, other) = (light(&one), light(&other));
                println!("{apart:6.1} {name}: {one} bright, not {other}");
            }
        }
        println!("under 2, 8, 20, above: {counts:?}, refused by OpenGL only: {refused}");
        assert_eq!(refused, 0);
    }
}
