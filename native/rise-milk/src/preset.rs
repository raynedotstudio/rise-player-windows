//! Reads a `.milk` file: numbers by name, and scripts and shaders in numbered lines.

use crate::shader;
use std::collections::HashMap;

/// `MilkDrop` 2 has four of each. What came after it has more, and so have presets made for that.
const MOST_PARTS: usize = 16;

/// `whole` numbers lose what is behind the point, and `switch`es are 0 or 1.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Kind {
    Real,
    Whole,
    Switch,
}

macro_rules! numbers {
    ($($name:ident $kind:ident $key:literal $script:literal $default:literal;)*) => {
        /// The numbers of a preset that hold for the whole picture.
        #[derive(Debug, Clone, Copy, PartialEq, Eq)]
        pub(crate) enum Number { $($name,)* }

        /// By [`Number`]: how it is read, its name in the file and in scripts (or nothing, where a
        /// script cannot get at it), and what it is when the file does not say.
        const NUMBERS: &[(Kind, &str, &str, f32)] = &[$((Kind::$kind, $key, $script, $default),)*];
    };
}

numbers! {
    Decay Real "fDecay" "decay" 0.98;
    Gamma Real "fGammaAdj" "gamma" 2.0;
    EchoZoom Real "fVideoEchoZoom" "echo_zoom" 2.0;
    EchoAlpha Real "fVideoEchoAlpha" "echo_alpha" 0.0;
    EchoOrientation Whole "nVideoEchoOrientation" "echo_orient" 0.0;
    Brighten Switch "bBrighten" "brighten" 0.0;
    Darken Switch "bDarken" "darken" 0.0;
    Solarize Switch "bSolarize" "solarize" 0.0;
    Invert Switch "bInvert" "invert" 0.0;
    HueShader Real "fShader" "" 0.0;
    Blur1Min Real "b1n" "blur1_min" 0.0;
    Blur2Min Real "b2n" "blur2_min" 0.0;
    Blur3Min Real "b3n" "blur3_min" 0.0;
    Blur1Max Real "b1x" "blur1_max" 1.0;
    Blur2Max Real "b2x" "blur2_max" 1.0;
    Blur3Max Real "b3x" "blur3_max" 1.0;
    Blur1EdgeDarken Real "b1ed" "blur1_edge_darken" 0.25;
    WaveMode Whole "nWaveMode" "wave_mode" 0.0;
    WaveAdditive Switch "bAdditiveWaves" "wave_additive" 0.0;
    WaveDots Switch "bWaveDots" "wave_usedots" 0.0;
    WaveThick Switch "bWaveThick" "wave_thick" 0.0;
    WaveAlphaByVolume Switch "bModWaveAlphaByVolume" "" 0.0;
    WaveBrighten Switch "bMaximizeWaveColor" "wave_brighten" 1.0;
    WaveAlpha Real "fWaveAlpha" "wave_a" 0.8;
    WaveScale Real "fWaveScale" "" 1.0;
    WaveSmoothing Real "fWaveSmoothing" "" 0.75;
    WaveMystery Real "fWaveParam" "wave_mystery" 0.0;
    WaveAlphaStart Real "fModWaveAlphaStart" "" 0.75;
    WaveAlphaEnd Real "fModWaveAlphaEnd" "" 0.95;
    WaveR Real "wave_r" "wave_r" 0.0;
    WaveG Real "wave_g" "wave_g" 0.0;
    WaveB Real "wave_b" "wave_b" 0.0;
    WaveX Real "wave_x" "wave_x" 0.0;
    WaveY Real "wave_y" "wave_y" 0.0;
    VectorsX Real "nMotionVectorsX" "mv_x" 12.0;
    VectorsY Real "nMotionVectorsY" "mv_y" 9.0;
    VectorsDx Real "mv_dx" "mv_dx" 0.0;
    VectorsDy Real "mv_dy" "mv_dy" 0.0;
    VectorsLength Real "mv_l" "mv_l" 0.9;
    VectorsR Real "mv_r" "mv_r" 1.0;
    VectorsG Real "mv_g" "mv_g" 1.0;
    VectorsB Real "mv_b" "mv_b" 1.0;
    VectorsA Real "mv_a" "mv_a" 0.0;
    Zoom Real "zoom" "zoom" 1.0;
    ZoomExponent Real "fZoomExponent" "zoomexp" 1.0;
    Rotation Real "rot" "rot" 0.0;
    Warp Real "warp" "warp" 1.0;
    CentreX Real "cx" "cx" 0.5;
    CentreY Real "cy" "cy" 0.5;
    PushX Real "dx" "dx" 0.0;
    PushY Real "dy" "dy" 0.0;
    StretchX Real "sx" "sx" 1.0;
    StretchY Real "sy" "sy" 1.0;
    Wrap Switch "bTexWrap" "wrap" 1.0;
    DarkenCentre Switch "bDarkenCenter" "darken_center" 0.0;
    WarpSpeed Real "fWarpAnimSpeed" "" 1.0;
    WarpScale Real "fWarpScale" "" 1.0;
    OuterSize Real "ob_size" "ob_size" 0.01;
    OuterR Real "ob_r" "ob_r" 0.0;
    OuterG Real "ob_g" "ob_g" 0.0;
    OuterB Real "ob_b" "ob_b" 0.0;
    OuterA Real "ob_a" "ob_a" 0.0;
    InnerSize Real "ib_size" "ib_size" 0.01;
    InnerR Real "ib_r" "ib_r" 0.25;
    InnerG Real "ib_g" "ib_g" 0.25;
    InnerB Real "ib_b" "ib_b" 0.25;
    InnerA Real "ib_a" "ib_a" 0.0;
}

impl Number {
    pub(crate) const COUNT: usize = NUMBERS.len();

    /// What scripts call each number, in the order of the numbers.
    pub(crate) fn script_names() -> impl Iterator<Item = &'static str> {
        NUMBERS.iter().map(|(_, _, name, _)| *name)
    }
}

/// The numbers of a preset, by [`Number`].
#[derive(Debug, Clone)]
pub(crate) struct Numbers(pub(crate) [f32; Number::COUNT]);

impl Numbers {
    pub(crate) fn get(&self, number: Number) -> f32 {
        self.0[number as usize]
    }

    pub(crate) fn is_on(&self, number: Number) -> bool {
        self.get(number) != 0.0
    }
}

/// A line of its own, drawn from the sound by a script.
#[derive(Debug, Clone)]
pub(crate) struct Wave {
    pub(crate) samples: i32,
    pub(crate) separation: i32,
    pub(crate) is_spectrum: bool,
    pub(crate) has_dots: bool,
    pub(crate) is_thick: bool,
    pub(crate) is_additive: bool,
    pub(crate) scaling: f32,
    pub(crate) smoothing: f32,
    pub(crate) colour: [f32; 4],
    pub(crate) init: String,
    pub(crate) per_frame: String,
    pub(crate) per_point: String,
}

impl Wave {
    fn read(lines: &Lines<'_>, at: usize) -> Option<Self> {
        let key = |name: &str| format!("wavecode_{at}_{name}");
        if !lines.switch(&key("enabled"), false) {
            return None;
        }
        Some(Self {
            samples: lines.whole(&key("samples"), 512),
            separation: lines.whole(&key("sep"), 0),
            is_spectrum: lines.switch(&key("bSpectrum"), false),
            has_dots: lines.switch(&key("bUseDots"), false),
            is_thick: lines.switch(&key("bDrawThick"), false),
            is_additive: lines.switch(&key("bAdditive"), false),
            scaling: lines.real(&key("scaling"), 1.0),
            smoothing: lines.real(&key("smoothing"), 0.5),
            colour: ["r", "g", "b", "a"].map(|name| lines.real(&key(name), 1.0)),
            init: lines.script(&format!("wave_{at}_init")),
            per_frame: lines.script(&format!("wave_{at}_per_frame")),
            per_point: lines.script(&format!("wave_{at}_per_point")),
        })
    }
}

/// What a script can change of a shape: its name in the file and in scripts, and its default.
pub(crate) const SHAPE_NUMBERS: [(&str, &str, f32); 23] = [
    ("x", "x", 0.5),
    ("y", "y", 0.5),
    ("rad", "rad", 0.1),
    ("ang", "ang", 0.0),
    ("tex_ang", "tex_ang", 0.0),
    ("tex_zoom", "tex_zoom", 1.0),
    ("sides", "sides", 4.0),
    ("textured", "textured", 0.0),
    ("additive", "additive", 0.0),
    ("thickOutline", "thick", 0.0),
    ("num_inst", "num_inst", 1.0),
    ("r", "r", 1.0),
    ("g", "g", 0.0),
    ("b", "b", 0.0),
    ("a", "a", 1.0),
    ("r2", "r2", 0.0),
    ("g2", "g2", 1.0),
    ("b2", "b2", 0.0),
    ("a2", "a2", 0.0),
    ("border_r", "border_r", 1.0),
    ("border_g", "border_g", 1.0),
    ("border_b", "border_b", 1.0),
    ("border_a", "border_a", 0.1),
];

/// A figure with equal sides, drawn as often as it has instances.
#[derive(Debug, Clone)]
pub(crate) struct Shape {
    /// In the order of [`SHAPE_NUMBERS`].
    pub(crate) numbers: [f32; SHAPE_NUMBERS.len()],
    pub(crate) instances: usize,
    pub(crate) init: String,
    pub(crate) per_frame: String,
}

impl Shape {
    const MOST_INSTANCES: i32 = 1024;

    fn read(lines: &Lines<'_>, at: usize) -> Option<Self> {
        let key = |name: &str| format!("shapecode_{at}_{name}");
        if !lines.switch(&key("enabled"), false) {
            return None;
        }
        let instances = lines.whole(&key("num_inst"), 1);
        Some(Self {
            numbers: SHAPE_NUMBERS.map(|(name, _, default)| lines.real(&key(name), default)),
            instances: instances.clamp(0, Self::MOST_INSTANCES) as usize,
            init: lines.script(&format!("shape_{at}_init")),
            per_frame: lines.script(&format!("shape_{at}_per_frame")),
        })
    }
}

/// A `MilkDrop` preset, as its file has it.
#[derive(Debug, Clone)]
pub struct Preset {
    pub(crate) numbers: Numbers,
    pub(crate) init: String,
    pub(crate) per_frame: String,
    pub(crate) per_vertex: String,
    pub(crate) waves: Vec<Wave>,
    pub(crate) shapes: Vec<Shape>,
    /// None is how `MilkDrop` 1 draws: without shaders.
    pub(crate) warp_shader: Option<String>,
    pub(crate) composite_shader: Option<String>,
}

impl Preset {
    /// Reads the text of a `.milk` file. What is missing is as `MilkDrop` has it.
    pub fn read(text: &str) -> Self {
        let lines = Lines::read(text);
        let numbers = numbers(&lines);
        let (has_warp, has_composite) = has_shaders(&lines);
        let shader = |prefix: &str, default: fn(&Numbers) -> String| {
            let text = lines.shader(prefix);
            if text.is_empty() {
                default(&numbers)
            } else {
                text
            }
        };
        Self {
            warp_shader: has_warp.then(|| shader("warp_", shader::default_warp)),
            composite_shader: has_composite.then(|| shader("comp_", shader::default_composite)),
            init: lines.script("per_frame_init_"),
            per_frame: lines.script("per_frame_"),
            per_vertex: lines.script("per_pixel_"),
            waves: (0..MOST_PARTS)
                .filter_map(|at| Wave::read(&lines, at))
                .collect(),
            shapes: (0..MOST_PARTS)
                .filter_map(|at| Shape::read(&lines, at))
                .collect(),
            numbers,
        }
    }
}

fn numbers(lines: &Lines<'_>) -> Numbers {
    let mut numbers = [0.0; Number::COUNT];
    for (number, (kind, key, _, default)) in numbers.iter_mut().zip(NUMBERS) {
        *number = match kind {
            Kind::Real => lines.real(key, *default),
            Kind::Whole => lines.whole(key, *default as i32) as f32,
            Kind::Switch => f32::from(u8::from(lines.switch(key, *default != 0.0))),
        };
    }
    // Before motion vectors had an opacity, they were on or off.
    let are_on = lines.switch("bMotionVectorsOn", false);
    let opacity = lines.real("mv_a", f32::from(u8::from(are_on)));
    numbers[Number::VectorsA as usize] = opacity;
    Numbers(numbers)
}

/// Whether a preset has a warp and a composite shader.
fn has_shaders(lines: &Lines<'_>) -> (bool, bool) {
    match lines.whole("MILKDROP_PRESET_VERSION", 100) {
        i32::MIN..=199 => (false, false),
        200 => {
            let has = lines.whole("PSVERSION", 2) > 0;
            (has, has)
        }
        _ => (
            lines.whole("PSVERSION_WARP", 2) > 0,
            lines.whole("PSVERSION_COMP", 2) > 0,
        ),
    }
}

/// The lines of a preset: what is behind the first `=` or space, by what is before it.
struct Lines<'a>(HashMap<&'a str, &'a str>);

impl<'a> Lines<'a> {
    fn read(text: &'a str) -> Self {
        let mut lines = HashMap::new();
        for line in text.split(['\r', '\n']) {
            if let Some((name, value)) = line.split_once(['=', ' ']) {
                lines.entry(name).or_insert(value);
            }
        }
        Self(lines)
    }

    fn real(&self, name: &str, default: f32) -> f32 {
        self.0
            .get(name)
            .and_then(|value| leading_number(value))
            .unwrap_or(default)
    }

    fn whole(&self, name: &str, default: i32) -> i32 {
        self.real(name, default as f32) as i32
    }

    fn switch(&self, name: &str, default: bool) -> bool {
        self.whole(name, i32::from(default)) != 0
    }

    /// The lines whose names are `prefix` and 1, 2 and so on, without the quote some start with.
    fn numbered<'b>(&'b self, prefix: &'b str) -> impl Iterator<Item = &'a str> + 'b {
        (1..).map_while(move |line: usize| {
            let line = *self.0.get(format!("{prefix}{line}").as_str())?;
            Some(line.strip_prefix('`').unwrap_or(line))
        })
    }

    /// `MilkDrop` joins the lines of a script with nothing in between, so that a word can go on in
    /// the next. A comment ends with its line.
    fn script(&self, prefix: &str) -> String {
        let mut script = String::new();
        for line in self.numbered(prefix) {
            let end = ["//", "\\\\"].iter().filter_map(|start| line.find(start));
            script.push_str(&line[..end.min().unwrap_or(line.len())]);
        }
        script
    }

    fn shader(&self, prefix: &str) -> String {
        let mut shader = String::new();
        for line in self.numbered(prefix) {
            shader.push_str(line);
            shader.push('\n');
        }
        shader
    }
}

/// The number a text starts with, whatever is behind it.
fn leading_number(text: &str) -> Option<f32> {
    let text = text.trim_start();
    let is_part = |c: char| c.is_ascii_digit() || matches!(c, '.' | '+' | '-' | 'e' | 'E');
    let mut number = &text[..text.find(|c| !is_part(c)).unwrap_or(text.len())];
    while !number.is_empty() {
        if let Ok(number) = number.parse::<f32>() {
            return number.is_finite().then_some(number);
        }
        number = &number[..number.len() - 1];
    }
    None
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn what_is_missing_has_its_default() {
        let preset = Preset::read("");
        assert_eq!(preset.numbers.get(Number::Decay), 0.98);
        assert_eq!(preset.numbers.get(Number::Gamma), 2.0);
        assert_eq!(preset.numbers.get(Number::VectorsA), 0.0);
        assert!(preset.waves.is_empty() && preset.shapes.is_empty());
        assert!(preset.warp_shader.is_none() && preset.composite_shader.is_none());
    }

    #[test]
    fn numbers_are_read_as_far_as_they_go() {
        let text =
            "[preset00]\r\nfDecay=0.9xyz\r\nnWaveMode=6.7\nbInvert=1\nzoom 1.5\nrot=x\nzoom=3";
        let numbers = Preset::read(text).numbers;
        assert_eq!(numbers.get(Number::Decay), 0.9);
        assert_eq!(numbers.get(Number::WaveMode), 6.0);
        assert!(numbers.is_on(Number::Invert));
        assert_eq!(numbers.get(Number::Zoom), 1.5);
        assert_eq!(numbers.get(Number::Rotation), 0.0);
        assert_eq!(leading_number("-1e-2,"), Some(-0.01));
        assert_eq!(leading_number("--"), None);
    }

    #[test]
    fn scripts_go_on_until_a_line_is_missing() {
        let text = "per_frame_1=a = 1; // one\nper_frame_2=b=lon\nper_frame_3=g;\nper_frame_5=c=1;";
        assert_eq!(Preset::read(text).per_frame, "a = 1; b=long;");
    }

    #[test]
    fn shaders_need_a_version() {
        let shader =
            "PSVERSION_WARP=3\nPSVERSION_COMP=0\nwarp_1=`shader_body {\nwarp_2=`ret = 0; }\n";
        assert!(Preset::read(shader).warp_shader.is_none());
        let preset = Preset::read(&format!("MILKDROP_PRESET_VERSION=201\n{shader}"));
        assert_eq!(
            preset.warp_shader.as_deref(),
            Some("shader_body {\nret = 0; }\n")
        );
        assert!(preset.composite_shader.is_none());
    }

    #[test]
    fn only_parts_that_are_on_are_kept() {
        let text = "wavecode_0_enabled=0\nwavecode_1_enabled=1\nwavecode_1_samples=20\n\
                    shapecode_2_enabled=1\nshapecode_2_num_inst=9999\nshape_2_per_frame1=x=0;";
        let preset = Preset::read(text);
        assert_eq!(preset.waves.len(), 1);
        assert_eq!(preset.waves[0].samples, 20);
        assert_eq!(preset.shapes[0].instances, 1024);
        assert_eq!(preset.shapes[0].per_frame, "x=0;");
    }
}
