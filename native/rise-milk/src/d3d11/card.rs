//! The few things that are asked of Direct3D 11, in a way that cannot go wrong.

use super::compile::{compile, compile_presets, read_wants, Binary, Kind};
use crate::card::{Blend, Canvas, Made, Own, Sight, SLOTS};
use crate::mesh::Point;
use crate::noise::{self, Noise};
use crate::shader::Stage;
use crate::sketch::{Join, Vertex};
use std::cell::OnceCell;
use windows::core::{s, Error, Interface, Result, PCSTR};
use windows::Win32::Foundation::{BOOL, E_FAIL, E_INVALIDARG};
use windows::Win32::Graphics::Direct3D::{
    D3D_PRIMITIVE_TOPOLOGY, D3D_PRIMITIVE_TOPOLOGY_LINELIST, D3D_PRIMITIVE_TOPOLOGY_LINESTRIP,
    D3D_PRIMITIVE_TOPOLOGY_POINTLIST, D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST,
};
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::{
    DXGI_FORMAT, DXGI_FORMAT_R16_UINT, DXGI_FORMAT_R32G32B32A32_FLOAT, DXGI_FORMAT_R32G32_FLOAT,
    DXGI_FORMAT_R8G8B8A8_UNORM, DXGI_SAMPLE_DESC,
};

/// What can be copied to the graphics card byte by byte.
///
/// # Safety
/// There must be no unused bytes in it.
unsafe trait Plain: Copy {}

// SAFETY: Only one number.
unsafe impl Plain for u16 {}
// SAFETY: Only numbers of the same size.
unsafe impl Plain for [f32; 2] {}
// SAFETY: Only numbers of the same size.
unsafe impl Plain for [f32; 4] {}
// SAFETY: Four numbers of the same size, in the order they are declared in.
unsafe impl Plain for Point {}
// SAFETY: Four numbers of four bytes, and then four bytes, in the order they are declared in.
unsafe impl Plain for Vertex {}

/// A graphics card, and what it is to do.
#[derive(Debug, Clone)]
pub struct Card {
    device: ID3D11Device,
    context: ID3D11DeviceContext,
    /// What is the same for all that is drawn, once it was needed.
    fixed: OnceCell<Fixed>,
}

#[derive(Debug, Clone)]
struct Fixed {
    opacity: ID3D11BlendState,
    add: ID3D11BlendState,
    rasterizer: ID3D11RasterizerState,
    warp: Corners,
    composite: Corners,
    mark: Corners,
    full: Corners,
}

/// What works out the points, and how it is given them.
#[derive(Debug, Clone)]
struct Corners {
    shader: ID3D11VertexShader,
    layout: Option<ID3D11InputLayout>,
}

#[derive(Debug)]
pub struct Shader {
    corners: Corners,
    pixels: ID3D11PixelShader,
}

#[derive(Debug)]
pub struct Grid {
    points: Option<ID3D11Buffer>,
    sources: Option<Stream>,
    triangles: ID3D11Buffer,
    count: u32,
}

/// What is written anew for every picture.
#[derive(Debug)]
pub struct Stream {
    kind: D3D11_BIND_FLAG,
    buffer: Option<ID3D11Buffer>,
    bytes: usize,
}

impl Stream {
    fn new(kind: D3D11_BIND_FLAG) -> Self {
        Self {
            kind,
            buffer: None,
            bytes: 0,
        }
    }
}

/// The object a call gave back. Calls that succeed always do.
fn made<T>(object: Option<T>) -> Result<T> {
    object.ok_or_else(|| Error::from(E_FAIL))
}

/// The format for pictures with 8 bits for each part of a colour. The missing precision is part of
/// how presets look: it lets what fades go out.
const FORMAT: DXGI_FORMAT = DXGI_FORMAT_R8G8B8A8_UNORM;

impl Card {
    pub(crate) fn new(device: &ID3D11Device) -> Result<Self> {
        Ok(Self {
            device: device.clone(),
            // SAFETY: Only gives back an object.
            context: unsafe { device.GetImmediateContext()? },
            fixed: OnceCell::new(),
        })
    }

    fn fixed(&self) -> Result<&Fixed> {
        if let Some(fixed) = self.fixed.get() {
            return Ok(fixed);
        }
        let corners = |entry, parts: &[_]| {
            let binary = self.own_binary(entry, Kind::Vertex)?;
            Ok::<_, Error>(Corners {
                shader: self.vertex_shader(&binary)?,
                layout: if parts.is_empty() {
                    None
                } else {
                    Some(self.layout(&binary, parts)?)
                },
            })
        };
        let point = (s!("POINT"), DXGI_FORMAT_R32G32B32A32_FLOAT, 0, 0);
        let fixed = Fixed {
            opacity: self.blend(Blend::Opacity)?,
            add: self.blend(Blend::Add)?,
            rasterizer: self.rasterizer()?,
            warp: corners(
                s!("warp_vertex"),
                &[point, (s!("SOURCE"), DXGI_FORMAT_R32G32_FLOAT, 1, 0)],
            )?,
            composite: corners(s!("composite_vertex"), &[point])?,
            mark: corners(
                s!("mark_vertex"),
                &[
                    (s!("POINT"), DXGI_FORMAT_R32G32_FLOAT, 0, 0),
                    (s!("TEXCOORD"), DXGI_FORMAT_R32G32_FLOAT, 0, 8),
                    (s!("COLOR"), DXGI_FORMAT_R8G8B8A8_UNORM, 0, 16),
                ],
            )?,
            full: corners(s!("full_vertex"), &[])?,
        };
        Ok(self.fixed.get_or_init(|| fixed))
    }

    /// Forgets all that was set, by this or by others.
    fn reset(&self) {
        // SAFETY: Needs nothing.
        unsafe { self.context.ClearState() };
    }

    fn pixel_shader(&self, binary: &Binary) -> Result<ID3D11PixelShader> {
        let mut shader = None;
        // SAFETY: The bytes come from the compiler, for this kind of shader.
        unsafe {
            self.device
                .CreatePixelShader(binary.bytes(), None, Some(&mut shader))?;
        }
        made(shader)
    }

    fn vertex_shader(&self, binary: &Binary) -> Result<ID3D11VertexShader> {
        let mut shader = None;
        // SAFETY: The bytes come from the compiler, for this kind of shader.
        unsafe {
            self.device
                .CreateVertexShader(binary.bytes(), None, Some(&mut shader))?;
        }
        made(shader)
    }

    /// `parts` has the name, format, buffer and place of each input.
    fn layout(
        &self,
        binary: &Binary,
        parts: &[(PCSTR, DXGI_FORMAT, u32, u32)],
    ) -> Result<ID3D11InputLayout> {
        let parts: Vec<_> = parts
            .iter()
            .map(|&(name, format, slot, offset)| D3D11_INPUT_ELEMENT_DESC {
                SemanticName: name,
                SemanticIndex: 0,
                Format: format,
                InputSlot: slot,
                AlignedByteOffset: offset,
                InputSlotClass: D3D11_INPUT_PER_VERTEX_DATA,
                InstanceDataStepRate: 0,
            })
            .collect();
        let mut layout = None;
        // SAFETY: The names are literals that end with a zero, and the bytes are a shader's.
        unsafe {
            self.device
                .CreateInputLayout(&parts, binary.bytes(), Some(&mut layout))?;
        }
        made(layout)
    }

    fn sampler(&self, wraps: bool, is_smooth: bool) -> Result<ID3D11SamplerState> {
        let edge = if wraps {
            D3D11_TEXTURE_ADDRESS_WRAP
        } else {
            D3D11_TEXTURE_ADDRESS_CLAMP
        };
        let description = D3D11_SAMPLER_DESC {
            Filter: if is_smooth {
                D3D11_FILTER_MIN_MAG_MIP_LINEAR
            } else {
                D3D11_FILTER_MIN_MAG_MIP_POINT
            },
            AddressU: edge,
            AddressV: edge,
            AddressW: edge,
            MaxAnisotropy: 1,
            ComparisonFunc: D3D11_COMPARISON_NEVER,
            MaxLOD: f32::MAX,
            ..Default::default()
        };
        let mut sampler = None;
        // SAFETY: Reads the description, and writes the object.
        unsafe {
            self.device
                .CreateSamplerState(&description, Some(&mut sampler))?;
        }
        made(sampler)
    }

    fn blend(&self, blend: Blend) -> Result<ID3D11BlendState> {
        // Pictures are never transparent themselves.
        const COLOURS: i32 = D3D11_COLOR_WRITE_ENABLE_RED.0
            | D3D11_COLOR_WRITE_ENABLE_GREEN.0
            | D3D11_COLOR_WRITE_ENABLE_BLUE.0;
        let mut description = D3D11_BLEND_DESC::default();
        description.RenderTarget[0] = D3D11_RENDER_TARGET_BLEND_DESC {
            BlendEnable: BOOL::from(blend != Blend::None),
            SrcBlend: D3D11_BLEND_SRC_ALPHA,
            DestBlend: if blend == Blend::Add {
                D3D11_BLEND_ONE
            } else {
                D3D11_BLEND_INV_SRC_ALPHA
            },
            BlendOp: D3D11_BLEND_OP_ADD,
            SrcBlendAlpha: D3D11_BLEND_ONE,
            DestBlendAlpha: D3D11_BLEND_ZERO,
            BlendOpAlpha: D3D11_BLEND_OP_ADD,
            RenderTargetWriteMask: COLOURS as u8,
        };
        let mut state = None;
        // SAFETY: Reads the description, and writes the object.
        unsafe {
            self.device
                .CreateBlendState(&description, Some(&mut state))?;
        }
        made(state)
    }

    /// Draws both sides of triangles.
    fn rasterizer(&self) -> Result<ID3D11RasterizerState> {
        let description = D3D11_RASTERIZER_DESC {
            FillMode: D3D11_FILL_SOLID,
            CullMode: D3D11_CULL_NONE,
            DepthClipEnable: BOOL::from(true),
            ..Default::default()
        };
        let mut state = None;
        // SAFETY: Reads the description, and writes the object.
        unsafe {
            self.device
                .CreateRasterizerState(&description, Some(&mut state))?;
        }
        made(state)
    }

    pub(super) fn canvas(&self, size: [u32; 2]) -> Result<Canvas<Self>> {
        let description = D3D11_TEXTURE2D_DESC {
            Width: size[0],
            Height: size[1],
            MipLevels: 1,
            ArraySize: 1,
            Format: FORMAT,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            Usage: D3D11_USAGE_DEFAULT,
            BindFlags: (D3D11_BIND_RENDER_TARGET.0 | D3D11_BIND_SHADER_RESOURCE.0) as u32,
            ..Default::default()
        };
        let (mut texture, mut picture, mut target) = (None, None, None);
        // SAFETY: Reads the description, and writes the objects, all of the same device.
        unsafe {
            self.device
                .CreateTexture2D(&description, None, Some(&mut texture))?;
            let texture = made(texture)?;
            self.device
                .CreateShaderResourceView(&texture, None, Some(&mut picture))?;
            self.device
                .CreateRenderTargetView(&texture, None, Some(&mut target))?;
        }
        let canvas = Canvas {
            picture: made(picture)?,
            target: made(target)?,
            size,
        };
        self.clear(&canvas.target);
        Ok(canvas)
    }

    fn noise(&self, noise: &Noise) -> Result<ID3D11ShaderResourceView> {
        if noise.depth > 1 {
            return self.cube(noise);
        }
        let mut levels = vec![noise.pixels.clone()];
        let mut size = noise.size;
        while size > 1 {
            let next = levels.last().map(|last| noise::half(last, size));
            levels.extend(next);
            size /= 2;
        }
        let data: Vec<_> = levels
            .iter()
            .enumerate()
            .map(|(level, pixels)| D3D11_SUBRESOURCE_DATA {
                pSysMem: pixels.as_ptr().cast(),
                SysMemPitch: (noise.size >> level) as u32 * 4,
                SysMemSlicePitch: 0,
            })
            .collect();
        let description = D3D11_TEXTURE2D_DESC {
            Width: noise.size as u32,
            Height: noise.size as u32,
            MipLevels: data.len() as u32,
            ArraySize: 1,
            Format: FORMAT,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            Usage: D3D11_USAGE_IMMUTABLE,
            BindFlags: D3D11_BIND_SHADER_RESOURCE.0 as u32,
            ..Default::default()
        };
        let mut texture = None;
        // SAFETY: There is data for each level, with as many pixels as the level has.
        unsafe {
            self.device
                .CreateTexture2D(&description, Some(data.as_ptr()), Some(&mut texture))?;
        }
        self.picture(&made(texture)?.cast()?)
    }

    fn cube(&self, noise: &Noise) -> Result<ID3D11ShaderResourceView> {
        let size = noise.size as u32;
        let description = D3D11_TEXTURE3D_DESC {
            Width: size,
            Height: size,
            Depth: noise.depth as u32,
            MipLevels: 1,
            Format: FORMAT,
            Usage: D3D11_USAGE_IMMUTABLE,
            BindFlags: D3D11_BIND_SHADER_RESOURCE.0 as u32,
            ..Default::default()
        };
        let data = D3D11_SUBRESOURCE_DATA {
            pSysMem: noise.pixels.as_ptr().cast(),
            SysMemPitch: size * 4,
            SysMemSlicePitch: size * size * 4,
        };
        let mut texture = None;
        // SAFETY: The data has as many pixels as the cube.
        unsafe {
            self.device
                .CreateTexture3D(&description, Some(&data), Some(&mut texture))?;
        }
        self.picture(&made(texture)?.cast()?)
    }

    fn picture(&self, texture: &ID3D11Resource) -> Result<ID3D11ShaderResourceView> {
        let mut picture = None;
        // SAFETY: The texture is of this device.
        unsafe {
            self.device
                .CreateShaderResourceView(texture, None, Some(&mut picture))?;
        }
        made(picture)
    }

    /// A buffer that does not change.
    fn buffer<T: Plain>(
        &self,
        kind: D3D11_BIND_FLAG,
        content: &[T],
    ) -> Result<ID3D11Buffer> {
        let description = D3D11_BUFFER_DESC {
            ByteWidth: size(size_of_val(content))?,
            Usage: D3D11_USAGE_IMMUTABLE,
            BindFlags: kind.0 as u32,
            ..Default::default()
        };
        let data = D3D11_SUBRESOURCE_DATA {
            pSysMem: content.as_ptr().cast(),
            ..Default::default()
        };
        let mut buffer = None;
        // SAFETY: The content is as large as the buffer, and all of it may be read.
        unsafe {
            self.device
                .CreateBuffer(&description, Some(&data), Some(&mut buffer))?;
        }
        made(buffer)
    }

    /// Puts something new into a stream, which grows for it.
    fn write<T: Plain>(&self, stream: &mut Stream, content: &[T]) -> Result<()> {
        let bytes = size_of_val(content);
        if bytes == 0 {
            return Ok(());
        }
        if bytes > stream.bytes {
            // Constants must fill whole registers, and none of the others mind.
            let room = bytes.next_power_of_two().max(256);
            let description = D3D11_BUFFER_DESC {
                ByteWidth: size(room)?,
                Usage: D3D11_USAGE_DYNAMIC,
                BindFlags: stream.kind.0 as u32,
                CPUAccessFlags: D3D11_CPU_ACCESS_WRITE.0 as u32,
                ..Default::default()
            };
            let mut buffer = None;
            // SAFETY: Reads the description, and writes the object.
            unsafe {
                self.device
                    .CreateBuffer(&description, None, Some(&mut buffer))?;
            }
            stream.buffer = Some(made(buffer)?);
            stream.bytes = room;
        }
        let Some(buffer) = &stream.buffer else {
            return Ok(());
        };
        let mut place = D3D11_MAPPED_SUBRESOURCE::default();
        // SAFETY: The buffer is dynamic and has room for the content, as made sure above, and is
        // written to only until it is given back.
        unsafe {
            self.context
                .Map(buffer, 0, D3D11_MAP_WRITE_DISCARD, 0, Some(&mut place))?;
            std::ptr::copy_nonoverlapping(
                content.as_ptr().cast::<u8>(),
                place.pData.cast::<u8>(),
                bytes,
            );
            self.context.Unmap(buffer, 0);
        }
        Ok(())
    }

    /// Makes a target black.
    fn clear(&self, target: &ID3D11RenderTargetView) {
        // SAFETY: The target is of this device.
        unsafe {
            self.context
                .ClearRenderTargetView(target, &[0.0, 0.0, 0.0, 1.0]);
        }
    }

    /// Draws on this from now on. Nothing is read any more, as it could be this.
    fn aim(&self, target: &ID3D11RenderTargetView, [width, height]: [u32; 2]) {
        const NONE: [Option<ID3D11ShaderResourceView>; SLOTS] = [const { None }; SLOTS];
        let whole = D3D11_VIEWPORT {
            Width: width as f32,
            Height: height as f32,
            MaxDepth: 1.0,
            ..Default::default()
        };
        // SAFETY: The target is of this device, and everything else lives until the calls are over.
        unsafe {
            self.context.PSSetShaderResources(0, Some(&NONE));
            self.context
                .OMSetRenderTargets(Some(&[Some(target.clone())]), None);
            self.context.RSSetViewports(Some(&[whole]));
        }
    }

    fn set_corners(&self, corners: &Corners) {
        // SAFETY: Both are of this device.
        unsafe {
            self.context.VSSetShader(&corners.shader, None);
            self.context.IASetInputLayout(corners.layout.as_ref());
        }
    }

    fn set_pixel_shader(&self, shader: &ID3D11PixelShader) {
        // SAFETY: The shader is of this device.
        unsafe { self.context.PSSetShader(shader, None) };
    }

    fn set_vertex_numbers(&self, numbers: &Option<ID3D11Buffer>) {
        let numbers = std::slice::from_ref(numbers);
        // SAFETY: The buffer is of this device and for this use.
        unsafe { self.context.VSSetConstantBuffers(0, Some(numbers)) };
    }

    fn set_pixel_numbers(&self, numbers: &Stream) {
        let numbers = std::slice::from_ref(&numbers.buffer);
        // SAFETY: The buffer is of this device and for this use.
        unsafe { self.context.PSSetConstantBuffers(0, Some(numbers)) };
    }

    fn set_pictures(&self, pictures: &[Option<ID3D11ShaderResourceView>]) {
        let pictures = &pictures[..pictures.len().min(SLOTS)];
        // SAFETY: They are of this device, and as many as there are slots at most.
        unsafe { self.context.PSSetShaderResources(0, Some(pictures)) };
    }

    fn set_samplers(&self, samplers: &[Option<ID3D11SamplerState>]) {
        let samplers = &samplers[..samplers.len().min(SLOTS)];
        // SAFETY: They are of this device, and as many as there are slots at most.
        unsafe { self.context.PSSetSamplers(0, Some(samplers)) };
    }

    /// `T` is what the buffer has for each vertex.
    fn set_vertices<T: Plain>(&self, slot: u32, buffer: &Option<ID3D11Buffer>) {
        let (stride, offset) = (size_of::<T>() as u32, 0);
        // SAFETY: One of each is given, and they live until the call is over.
        unsafe {
            self.context
                .IASetVertexBuffers(slot, 1, Some(buffer), Some(&stride), Some(&offset));
        }
    }

    fn set_triangles(&self, buffer: &ID3D11Buffer) {
        // SAFETY: The buffer is of this device and has such numbers.
        unsafe {
            self.context
                .IASetIndexBuffer(buffer, DXGI_FORMAT_R16_UINT, 0);
        }
    }

    /// Reading beyond the end of a buffer gives zeros, so that no numbers can be wrong.
    fn draw(&self, join: D3D_PRIMITIVE_TOPOLOGY, first: u32, count: u32) {
        // SAFETY: As above.
        unsafe {
            self.context.IASetPrimitiveTopology(join);
            self.context.Draw(count, first);
        }
    }

    fn draw_triangles(&self, join: D3D_PRIMITIVE_TOPOLOGY, count: u32) {
        // SAFETY: As above.
        unsafe {
            self.context.IASetPrimitiveTopology(join);
            self.context.DrawIndexed(count, 0, 0);
        }
    }

    /// Compiles one of our own shaders.
    fn own_binary(&self, entry: PCSTR, kind: Kind) -> Result<Binary> {
        compile(include_str!("../shaders/fixed.hlsl"), entry, kind)
            .map_err(|problem| Error::new(E_FAIL, problem))
    }
}

#[allow(private_interfaces)]
impl crate::card::Card for Card {
    type Problem = Error;
    type Shader = Shader;
    type Picture = ID3D11ShaderResourceView;
    type Sampler = ID3D11SamplerState;
    type Target = ID3D11RenderTargetView;
    type Numbers = Stream;
    type Grid = Grid;
    type Marks = Stream;

    fn reset(&self) {
        Self::reset(self);
        if let Some(fixed) = self.fixed.get() {
            // SAFETY: The state is of this device.
            unsafe { self.context.RSSetState(&fixed.rasterizer) };
        }
    }

    fn own_shader(&self, own: Own) -> Result<Shader> {
        let fixed = self.fixed()?;
        let (corners, pixels) = match own {
            Own::PlainWarp => (&fixed.warp, s!("plain_warp")),
            Own::PlainComposite => (&fixed.composite, s!("plain_composite")),
            Own::MarkColour => (&fixed.mark, s!("mark_colour")),
            Own::MarkPicture => (&fixed.mark, s!("mark_picture")),
            Own::Copy => (&fixed.full, s!("mark_picture")),
            Own::BlurAcross => (&fixed.full, s!("blur_across")),
            Own::BlurDown => (&fixed.full, s!("blur_down")),
        };
        Ok(Shader {
            corners: corners.clone(),
            pixels: self.pixel_shader(&self.own_binary(pixels, Kind::Pixel)?)?,
        })
    }

    fn preset_shaders<const N: usize>(
        &self,
        texts: [(Stage, Option<&str>); N],
    ) -> [Made<Shader>; N] {
        let stages = texts.map(|(stage, _)| stage);
        let mut stages = stages.into_iter();
        compile_presets(texts).map(|(binary, problem)| {
            let stage = stages.next();
            let mut problems: Vec<_> = problem.into_iter().collect();
            let make = |binary: &Binary| {
                let fixed = self.fixed()?;
                let corners = match stage {
                    Some(Stage::Warp) => &fixed.warp,
                    _ => &fixed.composite,
                };
                let shader = Shader {
                    corners: corners.clone(),
                    pixels: self.pixel_shader(binary)?,
                };
                Ok::<_, Error>((shader, read_wants(binary)?))
            };
            let made = binary.and_then(|binary| {
                let made = make(&binary);
                made.map_err(|problem| problems.push(problem.to_string()))
                    .ok()
            });
            (made, problems)
        })
    }

    fn sampler(&self, wraps: bool, is_smooth: bool) -> Result<ID3D11SamplerState> {
        Self::sampler(self, wraps, is_smooth)
    }

    fn noise(&self, noise: &Noise) -> Result<ID3D11ShaderResourceView> {
        Self::noise(self, noise)
    }

    fn canvas(&self, size: [u32; 2]) -> Result<Canvas<Self>> {
        Self::canvas(self, size)
    }

    fn numbers(&self) -> Result<Stream> {
        Ok(Stream::new(D3D11_BIND_CONSTANT_BUFFER))
    }

    fn write_numbers(&self, numbers: &mut Stream, content: &[[f32; 4]]) -> Result<()> {
        self.write(numbers, content)
    }

    fn grid(&self, points: &[Point], triangles: &[u16], has_sources: bool) -> Result<Grid> {
        Ok(Grid {
            points: Some(self.buffer(D3D11_BIND_VERTEX_BUFFER, points)?),
            sources: has_sources.then(|| Stream::new(D3D11_BIND_VERTEX_BUFFER)),
            triangles: self.buffer(D3D11_BIND_INDEX_BUFFER, triangles)?,
            count: triangles.len() as u32,
        })
    }

    fn write_sources(&self, grid: &mut Grid, sources: &[[f32; 2]]) -> Result<()> {
        match &mut grid.sources {
            Some(stream) => self.write(stream, sources),
            None => Ok(()),
        }
    }

    fn marks(&self) -> Result<Stream> {
        Ok(Stream::new(D3D11_BIND_VERTEX_BUFFER))
    }

    fn write_marks(&self, marks: &mut Stream, vertices: &[Vertex]) -> Result<()> {
        self.write(marks, vertices)
    }

    fn clear(&self, target: &ID3D11RenderTargetView) {
        Self::clear(self, target);
    }

    fn aim(&self, target: &ID3D11RenderTargetView, size: [u32; 2]) {
        Self::aim(self, target, size);
    }

    fn set_blend(&self, blend: Blend) {
        let fixed = self.fixed.get();
        let state = match blend {
            Blend::None => None,
            Blend::Opacity => fixed.map(|fixed| &fixed.opacity),
            Blend::Add => fixed.map(|fixed| &fixed.add),
        };
        // SAFETY: The state is of this device.
        unsafe { self.context.OMSetBlendState(state, None, u32::MAX) };
    }

    fn look(&self, sight: &Sight<'_, Self>) {
        self.set_corners(&sight.shader.corners);
        self.set_pixel_shader(&sight.shader.pixels);
        if let Some(corners) = sight.corners {
            self.set_vertex_numbers(&corners.buffer);
        }
        if let Some(numbers) = sight.numbers {
            self.set_pixel_numbers(numbers);
        }
        self.set_pictures(sight.pictures);
        self.set_samplers(sight.samplers);
    }

    fn draw_grid(&self, grid: &Grid) {
        self.set_vertices::<Point>(0, &grid.points);
        if let Some(sources) = &grid.sources {
            self.set_vertices::<[f32; 2]>(1, &sources.buffer);
        }
        self.set_triangles(&grid.triangles);
        self.draw_triangles(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST, grid.count);
    }

    fn draw_marks(&self, marks: &Stream, join: Join, first: u32, count: u32) {
        self.set_vertices::<Vertex>(0, &marks.buffer);
        let join = match join {
            Join::Points => D3D_PRIMITIVE_TOPOLOGY_POINTLIST,
            Join::Lines => D3D_PRIMITIVE_TOPOLOGY_LINELIST,
            Join::Path => D3D_PRIMITIVE_TOPOLOGY_LINESTRIP,
            Join::Triangles => D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST,
        };
        self.draw(join, first, count);
    }

    fn fill(&self) {
        self.draw(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST, 0, 3);
    }
}

fn size(bytes: usize) -> Result<u32> {
    u32::try_from(bytes).map_err(|_| Error::from(E_INVALIDARG))
}

#[cfg(test)]
impl Card {
    /// What a canvas shows, row by row.
    pub(crate) fn colours(&self, canvas: &Canvas<Self>) -> Result<Vec<[u8; 4]>> {
        let [width, height] = canvas.size;
        let description = D3D11_TEXTURE2D_DESC {
            Width: width,
            Height: height,
            MipLevels: 1,
            ArraySize: 1,
            Format: FORMAT,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            Usage: D3D11_USAGE_STAGING,
            CPUAccessFlags: D3D11_CPU_ACCESS_READ.0 as u32,
            ..Default::default()
        };
        let mut copy = None;
        let mut place = D3D11_MAPPED_SUBRESOURCE::default();
        let mut colours = Vec::new();
        // SAFETY: The copy is like the canvas, and each row is read only as long as it is mapped.
        unsafe {
            self.device
                .CreateTexture2D(&description, None, Some(&mut copy))?;
            let copy = made(copy)?;
            self.context
                .CopyResource(&copy, &canvas.target.GetResource()?);
            self.context
                .Map(&copy, 0, D3D11_MAP_READ, 0, Some(&mut place))?;
            for row in 0..height {
                let start = place
                    .pData
                    .cast::<u8>()
                    .add((row * place.RowPitch) as usize);
                let row = std::slice::from_raw_parts(start.cast::<[u8; 4]>(), width as usize);
                colours.extend_from_slice(row);
            }
            self.context.Unmap(&copy, 0);
        }
        Ok(colours)
    }
}
