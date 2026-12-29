//! Compiles HLSL, and finds out what a preset's shader wants to know.

use crate::dialect;
use crate::shader::{self, Sampler, Source, Stage, Uniform};
use std::ffi::c_void;
use windows::core::{s, Interface, PCSTR};
use windows::Win32::Graphics::Direct3D::Fxc::{
    D3DCompile, D3DReflect, D3DCOMPILE_ENABLE_BACKWARDS_COMPATIBILITY,
};
use windows::Win32::Graphics::Direct3D::{
    ID3DBlob, D3D_SIT_SAMPLER, D3D_SIT_TEXTURE, D3D_SRV_DIMENSION_TEXTURE3D, D3D_SVF_USED,
};
use windows::Win32::Graphics::Direct3D11::{
    ID3D11ShaderReflection, ID3D11ShaderReflectionConstantBuffer, D3D11_SHADER_BUFFER_DESC,
    D3D11_SHADER_DESC, D3D11_SHADER_INPUT_BIND_DESC, D3D11_SHADER_VARIABLE_DESC,
};

/// How many of a kind a shader can have.
pub(super) const SLOTS: usize = 16;

/// How large the numbers of a shader may get, so that a damaged preset does not take it all.
const MOST_REGISTERS: usize = 4096;

/// A shader the graphics card can be given.
#[derive(Debug)]
pub(super) struct Binary(Vec<u8>);

impl Binary {
    pub(super) fn bytes(&self) -> &[u8] {
        &self.0
    }
}

fn bytes(blob: &ID3DBlob) -> &[u8] {
    // SAFETY: The blob owns this many bytes there, and does not change while it is borrowed.
    unsafe {
        std::slice::from_raw_parts(blob.GetBufferPointer().cast::<u8>(), blob.GetBufferSize())
    }
}

#[derive(Debug, Clone, Copy)]
pub(super) enum Kind {
    Vertex,
    Pixel,
}

/// The error is what the compiler has to say.
pub(super) fn compile(text: &str, entry: PCSTR, kind: Kind) -> Result<Binary, String> {
    let target = match kind {
        Kind::Vertex => s!("vs_4_0"),
        Kind::Pixel => s!("ps_4_0"),
    };
    let (mut code, mut errors) = (None, None);
    // SAFETY: The text is as long as is said, both names end with a zero, and what is written to
    // lives until the call is over.
    let result = unsafe {
        D3DCompile(
            text.as_ptr().cast(),
            text.len(),
            None,
            None,
            None,
            entry,
            target,
            // Presets are written for Direct3D 9.
            D3DCOMPILE_ENABLE_BACKWARDS_COMPATIBILITY,
            0,
            &mut code,
            Some(&mut errors),
        )
    };
    match (result, code) {
        (Ok(()), Some(code)) => Ok(Binary(bytes(&code).to_vec())),
        (result, _) => Err(match errors {
            Some(errors) => errors_in(&String::from_utf8_lossy(bytes(&errors))),
            None => format!("{result:?}"),
        }),
    }
}

/// What the compiler says without its warnings, of which it has many for old shaders, and without
/// where it is, as that is not a line of the preset.
fn errors_in(text: &str) -> String {
    let errors = text.lines().filter_map(|line| line.split_once("error X"));
    let errors: Vec<_> = errors.map(|(_, error)| format!("X{error}")).collect();
    if errors.is_empty() {
        let error = text.rsplit("): ").next().unwrap_or(text);
        return error.trim_end_matches(['\0', '\n']).to_owned();
    }
    errors.join("\n")
}

/// Compiles a preset's shader. If that does not work, there is what `MilkDrop` draws then, and what
/// the compiler has to say.
pub(super) fn compile_preset(stage: Stage, text: &str) -> (Option<Binary>, Option<String>) {
    // Many times the length of the longest there are.
    const LONGEST: usize = 200_000;
    let compile = |text: &str, change: fn(&str) -> String| {
        let text = shader::assemble(stage, text, change).ok_or("There is no shader_body.")?;
        if text.len() > LONGEST {
            return Err("It is too long.".to_owned());
        }
        debug_assert_eq!(shader::ENTRY, "PS");
        compile(&text, s!("PS"), Kind::Pixel)
    };
    let compiled = compile(text, dialect::modern).or_else(|_| compile(text, str::to_owned));
    match compiled {
        Ok(binary) => (Some(binary), None),
        Err(problem) => (
            compile(stage.instead(), str::to_owned).ok(),
            Some(format!("{stage:?} shader: {problem}")),
        ),
    }
}

/// Does this for all of `texts` at once, as each can take a tenth of a second.
pub(super) fn compile_presets<const N: usize>(
    texts: [(Stage, Option<&str>); N],
) -> [(Option<Binary>, Option<String>); N] {
    // The compiler calls itself for what is nested, and damaged presets can have a lot of that.
    const STACK: usize = 64 << 20;
    std::thread::scope(|scope| {
        texts
            .map(|(stage, text)| {
                let text = text?;
                let thread = std::thread::Builder::new().stack_size(STACK);
                thread
                    .spawn_scoped(scope, move || compile_preset(stage, text))
                    .ok()
            })
            .map(|thread| thread.and_then(|thread| thread.join().ok()))
            .map(Option::unwrap_or_default)
    })
}

/// What a shader reads.
#[derive(Debug, Default)]
pub(super) struct Wants {
    /// The numbers it starts with. Those of [`Wants::uniforms`] are replaced for every picture.
    pub(super) registers: Vec<[f32; 4]>,
    /// What is known by a name, and its first register.
    pub(super) uniforms: Vec<(Uniform, usize)>,
    pub(super) pictures: Vec<Picture>,
    /// The slot of each sampler, whether it wraps and whether it is smooth.
    pub(super) samplers: Vec<(usize, bool, bool)>,
}

/// A picture a shader reads.
#[derive(Debug)]
pub(super) struct Picture {
    pub(super) slot: usize,
    pub(super) source: Source,
    pub(super) name: String,
    pub(super) is_cube: bool,
}

impl Wants {
    /// How many of the blurred copies are needed.
    pub(super) fn blur_levels(&self) -> usize {
        let level = |source| match source {
            Source::Blur(level) => level + 1,
            _ => 0,
        };
        let pictures = self.pictures.iter().map(|picture| level(picture.source));
        pictures.max().unwrap_or(0)
    }

    pub(super) fn of(binary: &Binary) -> windows::core::Result<Self> {
        let code = binary.bytes();
        let mut reflection: *mut c_void = std::ptr::null_mut();
        // SAFETY: The code is as long as is said, and the pointer gets what the interface id says.
        let reflection = unsafe {
            D3DReflect(
                code.as_ptr().cast(),
                code.len(),
                &ID3D11ShaderReflection::IID,
                &mut reflection,
            )?;
            ID3D11ShaderReflection::from_raw(reflection)
        };
        let mut whole = D3D11_SHADER_DESC::default();
        // SAFETY: What is written to is there until the call is over.
        unsafe { reflection.GetDesc(&mut whole)? };
        let mut wants = Self::default();
        if whole.ConstantBuffers > 0 {
            // SAFETY: There is a first buffer. It lives as long as the reflection does.
            if let Some(buffer) = unsafe { reflection.GetConstantBufferByIndex(0) } {
                wants.read_numbers(&buffer)?;
            }
        }
        for index in 0..whole.BoundResources {
            let mut bound = D3D11_SHADER_INPUT_BIND_DESC::default();
            // SAFETY: The index is below what the description says. The name in it lives as long
            // as the reflection does.
            let name = unsafe {
                reflection.GetResourceBindingDesc(index, &mut bound)?;
                text(bound.Name)
            };
            wants.read_binding(&name, &bound);
        }
        Ok(wants)
    }

    fn read_numbers(
        &mut self,
        buffer: &ID3D11ShaderReflectionConstantBuffer,
    ) -> windows::core::Result<()> {
        const REGISTER: usize = size_of::<[f32; 4]>();
        let mut whole = D3D11_SHADER_BUFFER_DESC::default();
        // SAFETY: What is written to is there until the call is over.
        unsafe { buffer.GetDesc(&mut whole)? };
        let registers = (whole.Size as usize).div_ceil(REGISTER);
        self.registers = vec![[0.0; 4]; registers.min(MOST_REGISTERS)];
        for index in 0..whole.Variables {
            let mut number = D3D11_SHADER_VARIABLE_DESC::default();
            // SAFETY: The index is below what the description says. The name and starting value in
            // it live as long as the reflection does, and the value has the size that is said.
            let (name, start) = unsafe {
                let Some(variable) = buffer.GetVariableByIndex(index) else {
                    continue;
                };
                variable.GetDesc(&mut number)?;
                let count = if number.DefaultValue.is_null() {
                    0
                } else {
                    number.Size as usize / size_of::<f32>()
                };
                let start: Vec<f32> = (0..count)
                    .map(|n| number.DefaultValue.cast::<f32>().add(n).read_unaligned())
                    .collect();
                (text(number.Name), start)
            };
            if number.uFlags & D3D_SVF_USED.0 as u32 == 0 {
                continue;
            }
            let offset = number.StartOffset as usize;
            if let Some(uniform) = Uniform::named(&name) {
                self.uniforms.push((uniform, offset / REGISTER));
                continue;
            }
            let first = offset / size_of::<f32>();
            for (n, value) in start.into_iter().enumerate() {
                if let Some(register) = self.registers.get_mut((first + n) / 4) {
                    register[(first + n) % 4] = value;
                }
            }
        }
        Ok(())
    }

    fn read_binding(&mut self, name: &str, bound: &D3D11_SHADER_INPUT_BIND_DESC) {
        let sampler = Sampler::named(name);
        let first = bound.BindPoint as usize;
        for slot in (first..SLOTS).take(bound.BindCount as usize) {
            if bound.Type == D3D_SIT_TEXTURE {
                self.pictures.push(Picture {
                    slot,
                    source: sampler.source,
                    name: sampler.name.to_ascii_lowercase(),
                    is_cube: bound.Dimension == D3D_SRV_DIMENSION_TEXTURE3D,
                });
            } else if bound.Type == D3D_SIT_SAMPLER {
                self.samplers.push((slot, sampler.wraps, sampler.is_smooth));
            }
        }
    }
}

/// # Safety
/// The name must be null, or end with a zero.
unsafe fn text(name: PCSTR) -> String {
    if name.is_null() {
        return String::new();
    }
    // SAFETY: As the caller promises.
    String::from_utf8_lossy(unsafe { name.as_bytes() }).into_owned()
}
