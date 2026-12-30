//! Puts pictures on the page: one that turns into the next, in the listener's colours, as bright and
//! as solid as it is to be. The graphics card does it, as it is far too much for the processor.

use windows::core::{s, Result, PCSTR};
use windows::Win32::Graphics::Direct3D::Fxc::D3DCompile;
use windows::Win32::Graphics::Direct3D::{ID3DBlob, D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST};
use windows::Win32::Graphics::Direct3D11::{
    ID3D11Buffer, ID3D11Device, ID3D11DeviceContext, ID3D11PixelShader, ID3D11RenderTargetView,
    ID3D11ShaderResourceView, ID3D11Texture2D, ID3D11VertexShader, D3D11_BIND_CONSTANT_BUFFER,
    D3D11_BIND_RENDER_TARGET, D3D11_BIND_SHADER_RESOURCE, D3D11_BUFFER_DESC,
    D3D11_RESOURCE_MISC_SHARED, D3D11_TEXTURE2D_DESC, D3D11_USAGE_DEFAULT, D3D11_VIEWPORT,
};
use windows::Win32::Graphics::Dxgi::Common::{DXGI_FORMAT_B8G8R8A8_UNORM, DXGI_SAMPLE_DESC};

use super::{target_of, view_of};
use crate::easel::{Backdrop, Look};

/// `clear` follows `see_through` of `rise-core`.
const SHADERS: &str = "
Texture2D now : register(t0);
Texture2D before : register(t1);
// What `Tint` has, or nothing at all, which leaves the picture as it is.
Texture3D tint : register(t2);
SamplerState between : register(s0);
cbuffer Look : register(b0) {
    // How far one picture has turned into the next.
    float part;
    float brightness;
    // Of pictures that start with their bottom row, how many rows they have. 0 for others.
    float rows;
    float unused;
};
float4 seen(float4 at) {
    int3 place = int3(at.xy, 0);
    if (rows > 0) place.y = (int)rows - 1 - place.y;
    return lerp(before.Load(place), now.Load(place), part);
}
float3 look_up(float4 at) {
    float3 colour = seen(at).rgb;
    float4 other = tint.SampleLevel(between, (saturate(colour.bgr) * 31 + 0.5) / 32, 0);
    float brightest = max(colour.r, max(colour.g, colour.b));
    return lerp(colour, other.bgr * brightest, other.a);
}
float4 corner(uint n : SV_VertexID) : SV_Position {
    // Clockwise, since what turns the other way is seen from behind and left out.
    return float4(n == 2 ? 3 : -1, n == 1 ? 3 : -1, 0, 1);
}
float4 solid(float4 at : SV_Position) : SV_Target {
    return float4(look_up(at) * brightness, 1);
}
float4 clear(float4 at : SV_Position) : SV_Target {
    float3 colour = look_up(at);
    float brightest = max(colour.r, max(colour.g, colour.b));
    return brightest < 0.01 ? 0 : float4(colour, saturate(brightest * 2)) * brightness;
}
float4 as_it_is(float4 at : SV_Position) : SV_Target {
    return seen(at) * brightness;
}";

/// `Look` of the shaders.
#[repr(C)]
struct Numbers {
    part: f32,
    brightness: f32,
    rows: f32,
    unused: f32,
}

pub(super) struct Finish {
    corners: ID3D11VertexShader,
    solid: ID3D11PixelShader,
    clear: ID3D11PixelShader,
    as_it_is: ID3D11PixelShader,
    numbers: ID3D11Buffer,
}

/// A picture that is put on the page.
pub(super) struct Sheet {
    pub size: (u32, u32),
    texture: ID3D11Texture2D,
    view: ID3D11ShaderResourceView,
    /// What the graphics card draws it on. None for one that comes from the processor.
    pub target: Option<ID3D11RenderTargetView>,
}

fn description((width, height): (u32, u32)) -> D3D11_TEXTURE2D_DESC {
    D3D11_TEXTURE2D_DESC {
        Width: width,
        Height: height,
        MipLevels: 1,
        ArraySize: 1,
        Format: DXGI_FORMAT_B8G8R8A8_UNORM,
        SampleDesc: DXGI_SAMPLE_DESC {
            Count: 1,
            Quality: 0,
        },
        Usage: D3D11_USAGE_DEFAULT,
        BindFlags: (D3D11_BIND_RENDER_TARGET.0 | D3D11_BIND_SHADER_RESOURCE.0) as u32,
        // Nobody else uses them, but drivers keep a copy of other pictures in the app's own memory.
        MiscFlags: D3D11_RESOURCE_MISC_SHARED.0 as u32,
        ..D3D11_TEXTURE2D_DESC::default()
    }
}

fn made(device: &ID3D11Device, description: &D3D11_TEXTURE2D_DESC) -> Result<ID3D11Texture2D> {
    let mut texture = None;
    // SAFETY: the description lives through the call.
    unsafe { device.CreateTexture2D(description, None, Some(&mut texture))? };
    texture.ok_or_else(windows::core::Error::empty)
}

/// A picture that can be drawn on and read from.
pub(super) fn picture(device: &ID3D11Device, size: (u32, u32)) -> Result<ID3D11Texture2D> {
    made(device, &description(size))
}

impl Sheet {
    /// One that the graphics card draws on.
    pub fn drawn(device: &ID3D11Device, size: (u32, u32)) -> Result<Self> {
        let texture = picture(device, size)?;
        Ok(Self {
            size,
            view: view_of(device, &texture)?,
            target: Some(target_of(device, &texture)?),
            texture,
        })
    }

    /// One that the processor fills.
    pub fn filled(device: &ID3D11Device, size: (u32, u32)) -> Result<Self> {
        // One that could be written to directly takes less time to fill, but drivers keep several
        // copies of those in the app's own memory.
        let description = D3D11_TEXTURE2D_DESC {
            BindFlags: D3D11_BIND_SHADER_RESOURCE.0 as u32,
            ..description(size)
        };
        let texture = made(device, &description)?;
        Ok(Self {
            size,
            view: view_of(device, &texture)?,
            target: None,
            texture,
        })
    }

    /// Gives it these pixels, in rows without gaps.
    pub fn fill(&self, context: &ID3D11DeviceContext, pixels: &[u32]) {
        let (width, height) = self.size;
        assert!(pixels.len() >= width as usize * height as usize);
        let from = pixels.as_ptr().cast();
        // SAFETY: only this thread uses the context, and there are as many pixels as it takes.
        unsafe {
            context.UpdateSubresource(&self.texture, 0, None, from, width * 4, 0);
            // Without a wait, the graphics card is done with them before the next are given to it, and
            // the driver does not need memory for both.
            context.Flush();
        }
    }
}

pub(super) fn compile(shaders: &str, entry: PCSTR, kind: PCSTR) -> Result<ID3DBlob> {
    let mut code = None;
    // SAFETY: the text and the names live through the call.
    unsafe {
        D3DCompile(
            shaders.as_ptr().cast(),
            shaders.len(),
            None,
            None,
            None,
            entry,
            kind,
            0,
            0,
            &mut code,
            None,
        )?;
    }
    code.ok_or_else(windows::core::Error::empty)
}

pub(super) fn bytes(code: &ID3DBlob) -> &[u8] {
    // SAFETY: the bytes are the blob's, and stay for as long as it does.
    unsafe { std::slice::from_raw_parts(code.GetBufferPointer().cast(), code.GetBufferSize()) }
}

/// Memory for the numbers that a shader is given.
pub(super) fn numbers(device: &ID3D11Device, size: usize) -> Result<ID3D11Buffer> {
    let description = D3D11_BUFFER_DESC {
        ByteWidth: size as u32,
        Usage: D3D11_USAGE_DEFAULT,
        BindFlags: D3D11_BIND_CONSTANT_BUFFER.0 as u32,
        ..D3D11_BUFFER_DESC::default()
    };
    let mut buffer = None;
    // SAFETY: the description lives through the call.
    unsafe { device.CreateBuffer(&description, None, Some(&mut buffer))? };
    buffer.ok_or_else(windows::core::Error::empty)
}

pub(super) fn pixel_shader(
    device: &ID3D11Device,
    shaders: &str,
    entry: PCSTR,
) -> Result<ID3D11PixelShader> {
    let code = compile(shaders, entry, s!("ps_4_0"))?;
    let mut shader = None;
    // SAFETY: the code was compiled for this.
    unsafe { device.CreatePixelShader(bytes(&code), None, Some(&mut shader))? };
    shader.ok_or_else(windows::core::Error::empty)
}

pub(super) fn vertex_shader(
    device: &ID3D11Device,
    shaders: &str,
    entry: PCSTR,
) -> Result<ID3D11VertexShader> {
    let code = compile(shaders, entry, s!("vs_4_0"))?;
    let mut shader = None;
    // SAFETY: the code was compiled for this.
    unsafe { device.CreateVertexShader(bytes(&code), None, Some(&mut shader))? };
    shader.ok_or_else(windows::core::Error::empty)
}

impl Finish {
    pub fn new(device: &ID3D11Device) -> Result<Self> {
        Ok(Self {
            corners: vertex_shader(device, SHADERS, s!("corner"))?,
            solid: pixel_shader(device, SHADERS, s!("solid"))?,
            clear: pixel_shader(device, SHADERS, s!("clear"))?,
            as_it_is: pixel_shader(device, SHADERS, s!("as_it_is"))?,
            numbers: numbers(device, size_of::<Numbers>())?,
        })
    }

    /// Puts what is between two pictures on the page, in place of what is there.
    pub fn draw(
        &self,
        context: &ID3D11DeviceContext,
        page: &ID3D11RenderTargetView,
        [before, now]: [&Sheet; 2],
        look: &Look,
        tint: Option<&ID3D11ShaderResourceView>,
    ) {
        let (width, height) = now.size;
        let numbers = Numbers {
            part: look.part,
            brightness: look.brightness,
            rows: if look.is_upside_down {
                height as f32
            } else {
                0.0
            },
            unused: 0.0,
        };
        let whole = D3D11_VIEWPORT {
            Width: width as f32,
            Height: height as f32,
            MaxDepth: 1.0,
            ..D3D11_VIEWPORT::default()
        };
        let shader = match look.backdrop {
            Backdrop::Black => &self.solid,
            Backdrop::ByBrightness => &self.clear,
            Backdrop::Own => &self.as_it_is,
        };
        let views = [
            Some(now.view.clone()),
            Some(before.view.clone()),
            tint.cloned(),
        ];
        // SAFETY: all of it is of the same device, and is only used by this thread. The buffer is as
        // large as what is copied to it.
        unsafe {
            let from = std::ptr::from_ref(&numbers).cast();
            context.UpdateSubresource(&self.numbers, 0, None, from, 0, 0);
            context.OMSetRenderTargets(Some(&[Some(page.clone())]), None);
            context.OMSetBlendState(None, None, u32::MAX);
            context.OMSetDepthStencilState(None, 0);
            context.RSSetState(None);
            context.RSSetViewports(Some(&[whole]));
            context.IASetInputLayout(None);
            context.IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            context.VSSetShader(&self.corners, None);
            context.GSSetShader(None, None);
            context.PSSetShader(shader, None);
            context.PSSetConstantBuffers(0, Some(&[Some(self.numbers.clone())]));
            context.PSSetShaderResources(0, Some(&views));
            // The usual one is smooth, and stays within the edges.
            context.PSSetSamplers(0, Some(&[None]));
            context.Draw(3, 0);
            // None may still be in use when the next picture is drawn.
            context.PSSetShaderResources(0, Some(&[None, None, None]));
            context.OMSetRenderTargets(None, None);
        }
    }
}
