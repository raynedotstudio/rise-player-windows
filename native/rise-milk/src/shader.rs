//! Turns the shaders in a preset into complete HLSL, as `MilkDrop` does, and says what the names
//! they use stand for.

use crate::dialect;
use crate::noise;
use crate::preset::{Number, Numbers};
use std::fmt::Write;

/// The name of the function a preset's shader becomes.
pub(crate) const ENTRY: &str = "PS";

/// The shader's inputs and output are the same for both, and so is what draws them.
const INCLUDE: &str = include_str!("shaders/include.hlsl");
const WARP: &str = "#define rad _rad_ang.x\n#define ang _rad_ang.y\n\
                    #define uv _uv.xy\n#define uv_orig _uv.zw\n";
const COMPOSITE: &str = "#define rad _rad_ang.x\n#define ang _rad_ang.y\n\
                         #define uv _uv.xy\n#define uv_orig _uv.xy\n\
                         #define hue_shader _vDiffuse.xyz\n";
const PARAMETERS: &str = "float4 _vDiffuse : COLOR, float4 _uv : TEXCOORD0, \
                          float2 _rad_ang : TEXCOORD1, out float4 _return_value : SV_Target";

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Stage {
    /// Makes the next picture from the last.
    Warp,
    /// Shows a picture on the screen.
    Composite,
}

impl Stage {
    /// What `MilkDrop` draws if a shader does not work.
    pub(crate) fn instead(self) -> &'static str {
        match self {
            Self::Warp => "shader_body { ret = tex2D(sampler_main, uv).xyz; ret -= 0.004; }",
            Self::Composite => "shader_body { ret = tex2D(sampler_main, uv).xyz; }",
        }
    }
}

/// The whole text of a preset's shader, after `change` to its own part. None is one that has no
/// body.
pub(crate) fn assemble(
    stage: Stage,
    text: &str,
    change: impl Fn(&str) -> String,
) -> Option<String> {
    const BODY: &str = "shader_body";
    let text = change(&dialect::without_comments(text));
    let body = text.find(BODY)?;
    let (globals, body) = (&text[..body], &text[body + BODY.len()..]);
    let start = body.find('{')?;
    let end = body.rfind('}').filter(|end| *end > start)?;
    let defines = match stage {
        Stage::Warp => WARP,
        Stage::Composite => COMPOSITE,
    };
    Some(format!(
        "{INCLUDE}{defines}{globals}\nvoid {ENTRY}({PARAMETERS})\n{}{{\nfloat3 ret = 0;\n{}\n\
         _return_value = float4(ret.xyz, _vDiffuse.w);\n}}\n",
        &body[..start],
        &body[start + 1..end],
    ))
}

/// Compiles a preset's shader, changed for the compilers of today or else as it is.
pub(crate) fn either_way<T>(
    stage: Stage,
    text: &str,
    compile: impl Fn(&str) -> Result<T, String>,
) -> Result<T, String> {
    // Many times the length of the longest there are.
    const LONGEST: usize = 200_000;
    let compile = |change: fn(&str) -> String| {
        let text = assemble(stage, text, change).ok_or("There is no shader_body.")?;
        if text.len() > LONGEST {
            return Err("It is too long.".to_owned());
        }
        compile(&text)
    };
    compile(dialect::modern).or_else(|_| compile(str::to_owned))
}

/// The warp shader of a preset that should have one but does not.
pub(crate) fn default_warp(numbers: &Numbers) -> String {
    let wrap = if numbers.is_on(Number::Wrap) {
        ""
    } else {
        "_fc"
    };
    let decay = numbers.get(Number::Decay);
    format!("shader_body {{\nret = tex2D(sampler{wrap}_main, uv).xyz;\nret *= {decay:.2};\n}}")
}

/// The composite shader of a preset that should have one but does not.
pub(crate) fn default_composite(numbers: &Numbers) -> String {
    let mut text = String::from("shader_body {\nret = tex2D(sampler_main, uv).xyz;\n");
    let mut line = |line: std::fmt::Arguments<'_>| {
        // Writing to a string does not fail.
        let _ = writeln!(text, "{line}");
    };
    let echo = numbers.get(Number::EchoAlpha);
    if echo > 0.001 {
        let zoom = 1.0 / numbers.get(Number::EchoZoom);
        let orientation = numbers.get(Number::EchoOrientation) as i32;
        let x = if orientation % 2 == 0 { 1 } else { -1 };
        let y = if orientation >= 2 { -1 } else { 1 };
        line(format_args!(
            "float2 uv_echo = (uv - 0.5)*{zoom:.3}*float2({x},{y}) + 0.5;"
        ));
        line(format_args!(
            "ret = lerp(ret, tex2D(sampler_main, uv_echo).xyz, {echo:.2});"
        ));
    }
    line(format_args!("ret *= {:.2};", numbers.get(Number::Gamma)));
    let hue = numbers.get(Number::HueShader);
    if hue >= 1.0 {
        line(format_args!("ret *= hue_shader;"));
    } else if hue > 0.001 {
        line(format_args!(
            "ret *= {:.2} + {hue:.2}*hue_shader;",
            1.0 - hue
        ));
    }
    for (number, effect) in [
        (Number::Brighten, "ret = sqrt(ret);"),
        (Number::Darken, "ret *= ret;"),
        (Number::Solarize, "ret = ret*(1-ret)*4;"),
        (Number::Invert, "ret = 1 - ret;"),
    ] {
        if numbers.is_on(number) {
            line(format_args!("{effect}"));
        }
    }
    text.push('}');
    text
}

/// What a shader reads a picture from.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Source {
    /// The last picture.
    Main,
    /// Its blurred copies, from 0.
    Blur(usize),
    /// A picture of its own, by name. There are files for none.
    Named,
}

/// How a shader reads a picture.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) struct Sampler<'a> {
    pub(crate) source: Source,
    pub(crate) name: &'a str,
    /// Starts again beyond the edges, rather than going on with their colour.
    pub(crate) wraps: bool,
    pub(crate) is_smooth: bool,
}

impl<'a> Sampler<'a> {
    /// `sampler_fw_main`: two letters may say how it reads (filter or point, wrap or clamp).
    pub(crate) fn named(name: &'a str) -> Self {
        let name = name.strip_prefix("sampler_").unwrap_or(name);
        let mut read = Self {
            source: Source::Named,
            name,
            wraps: true,
            is_smooth: true,
        };
        let mut is_told = false;
        if name.len() > 3 && name.as_bytes()[2] == b'_' {
            read.name = &name[3..];
            let way = name[..2].to_ascii_uppercase();
            is_told = matches!(
                way.as_str(),
                "FW" | "WF" | "FC" | "CF" | "PW" | "WP" | "PC" | "CP"
            );
            if is_told {
                read.wraps = way.contains('W');
                read.is_smooth = way.contains('F');
            }
        }
        read.source = source(read.name);
        if matches!(read.source, Source::Blur(_)) && !is_told {
            read.wraps = false;
        }
        read
    }
}

fn source(name: &str) -> Source {
    match name {
        "main" => Source::Main,
        "blur1" => Source::Blur(0),
        "blur2" => Source::Blur(1),
        "blur3" => Source::Blur(2),
        _ => Source::Named,
    }
}

/// What a number in a shader stands for.
#[derive(Debug, Clone, Copy, PartialEq)]
pub(crate) enum Uniform {
    RandomFrame,
    RandomPreset,
    /// `_c0` to `_c13`.
    Constant(usize),
    /// `_qa` to `_qh`: four of `q1` to `q32`.
    Q(usize),
    /// `rot_s1` to `rot_rand4`.
    Rotation(usize),
    /// The size of a picture.
    Size(Source),
    /// The size of a noise picture, which does not change.
    Fixed(f32),
}

impl Uniform {
    pub(crate) const CONSTANTS: usize = 14;
    pub(crate) const BANKS: usize = 8;

    pub(crate) fn named(name: &str) -> Option<Self> {
        if let Some(number) = name.strip_prefix("_c") {
            let number = number.parse().ok()?;
            return (number < Self::CONSTANTS).then_some(Self::Constant(number));
        }
        if let Some(bank) = name.strip_prefix("_q") {
            let bank = usize::from(bank.bytes().next()?.checked_sub(b'a')?);
            return (bank < Self::BANKS).then_some(Self::Q(bank));
        }
        if let Some(rotation) = name.strip_prefix("rot_") {
            let (kind, number) = rotation.split_at_checked(rotation.len().checked_sub(1)?)?;
            let kinds = ["s", "d", "f", "vf", "uf", "rand"];
            let kind = kinds.iter().position(|known| *known == kind)?;
            let number: usize = number.parse().ok()?;
            return (1..=4)
                .contains(&number)
                .then(|| Self::Rotation(kind * 4 + number - 1));
        }
        if let Some(picture) = name.strip_prefix("texsize_") {
            return Some(match source(picture) {
                Source::Named => Self::Fixed(noise::size(picture) as f32),
                source => Self::Size(source),
            });
        }
        match name {
            "rand_frame" => Some(Self::RandomFrame),
            "rand_preset" => Some(Self::RandomPreset),
            _ => None,
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::preset::Preset;

    #[test]
    fn a_shader_becomes_a_function() {
        let text = "float3 mine; // }\nshader_body\n{ /* x */ ret = 1/2; }\nrest";
        let text = assemble(Stage::Warp, text, dialect::modern).expect("a shader");
        let own = &text[text.find("float3 mine;").expect("its own part")..];
        assert!(own.starts_with("float3 mine; \n\nvoid PS("));
        assert!(own.contains("{\nfloat3 ret = 0;\n   ret = 1/2; \n_return_value"));
        assert!(own.ends_with("_vDiffuse.w);\n}\n"));
        assert!(text.contains("#define uv_orig _uv.zw"));
    }

    #[test]
    fn what_has_no_body_is_no_shader() {
        for text in ["", "shader_body", "shader_body }{", "{ ret = 1; }", "/*"] {
            assert!(
                assemble(Stage::Composite, text, dialect::modern).is_none(),
                "{text}"
            );
        }
    }

    #[test]
    fn old_effects_become_shaders() {
        let preset = Preset::read(
            "fVideoEchoAlpha=0.5\nfVideoEchoZoom=2\nnVideoEchoOrientation=3\nfShader=0.5\n\
             bInvert=1\nbTexWrap=0\nfDecay=0.955",
        );
        let text = default_composite(&preset.numbers);
        assert!(text.contains("(uv - 0.5)*0.500*float2(-1,-1) + 0.5"));
        assert!(text.contains("ret *= 0.50 + 0.50*hue_shader;"));
        assert!(text.contains("ret = 1 - ret;"));
        assert!(default_warp(&preset.numbers).contains("sampler_fc_main"));
    }

    #[test]
    fn samplers_say_how_they_read() {
        let main = Sampler::named("sampler_PC_main");
        assert_eq!(main.source, Source::Main);
        assert!(!main.wraps && !main.is_smooth);
        let blur = Sampler::named("sampler_blur2");
        assert_eq!(blur.source, Source::Blur(1));
        assert!(!blur.wraps && blur.is_smooth);
        assert!(Sampler::named("sampler_fw_blur1").wraps);
        let own = Sampler::named("sampler_clouds");
        assert_eq!((own.source, own.name), (Source::Named, "clouds"));
        assert!(own.wraps && own.is_smooth);
    }

    #[test]
    fn numbers_are_known_by_name() {
        let named = Uniform::named;
        assert_eq!(named("_c13"), Some(Uniform::Constant(13)));
        assert_eq!(named("_c14"), None);
        assert_eq!(named("_qh"), Some(Uniform::Q(7)));
        assert_eq!(named("_qi"), None);
        assert_eq!(named("rot_s1"), Some(Uniform::Rotation(0)));
        assert_eq!(named("rot_rand4"), Some(Uniform::Rotation(23)));
        assert_eq!(named("rot_"), None);
        assert_eq!(named("texsize_noise_lq_lite"), Some(Uniform::Fixed(32.0)));
        assert_eq!(named("texsize_rand00"), Some(Uniform::Fixed(256.0)));
        assert_eq!(named("texsize_main"), Some(Uniform::Size(Source::Main)));
        assert_eq!(named("mine"), None);
    }
}
