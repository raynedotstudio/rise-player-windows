//! Puts a picture on the page, with how solid each part of it is.

use windows::core::{s, Result, PCSTR};
use windows::Win32::Graphics::Direct3D::Fxc::D3DCompile;
use windows::Win32::Graphics::Direct3D::{ID3DBlob, D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST};
use windows::Win32::Graphics::Direct3D11::{
    ID3D11BlendState, ID3D11Device, ID3D11DeviceContext, ID3D11PixelShader, ID3D11RenderTargetView,
    ID3D11ShaderResourceView, ID3D11Texture2D, ID3D11VertexShader, D3D11_BIND_RENDER_TARGET,
    D3D11_BIND_SHADER_RESOURCE, D3D11_BLEND_BLEND_FACTOR, D3D11_BLEND_DESC, D3D11_BLEND_OP_ADD,
    D3D11_BLEND_ZERO, D3D11_COLOR_WRITE_ENABLE_ALL, D3D11_RENDER_TARGET_BLEND_DESC,
    D3D11_TEXTURE2D_DESC, D3D11_USAGE_DEFAULT, D3D11_VIEWPORT,
};
use windows::Win32::Graphics::Dxgi::Common::{DXGI_FORMAT_B8G8R8A8_UNORM, DXGI_SAMPLE_DESC};

/// The clear one follows `see_through` of `rise-core`.
const SHADERS: &str = "
Texture2D picture : register(t0);
float4 corner(uint n : SV_VertexID) : SV_Position {
    // Clockwise, since what turns the other way is seen from behind and left out.
    return float4(n == 2 ? 3 : -1, n == 1 ? 3 : -1, 0, 1);
}
float4 solid(float4 at : SV_Position) : SV_Target {
    return float4(picture.Load(int3(at.xy, 0)).rgb, 1);
}
float4 clear(float4 at : SV_Position) : SV_Target {
    float3 colour = picture.Load(int3(at.xy, 0)).rgb;
    float brightest = max(colour.r, max(colour.g, colour.b));
    return brightest < 0.01 ? 0 : float4(colour, saturate(brightest * 2));
}";

pub(super) struct Finish {
    picture: ID3D11ShaderResourceView,
    corners: ID3D11VertexShader,
    solid: ID3D11PixelShader,
    clear: ID3D11PixelShader,
    /// Leaves as much of the picture as it is told.
    dimmer: ID3D11BlendState,
}

/// A picture that can be drawn on and read from.
pub(super) fn picture(device: &ID3D11Device, width: u32, height: u32) -> Result<ID3D11Texture2D> {
    let description = D3D11_TEXTURE2D_DESC {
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
        ..D3D11_TEXTURE2D_DESC::default()
    };
    let mut texture = None;
    // SAFETY: the description lives through the call.
    unsafe { device.CreateTexture2D(&description, None, Some(&mut texture))? };
    texture.ok_or_else(windows::core::Error::empty)
}

fn compile(entry: PCSTR, kind: PCSTR) -> Result<ID3DBlob> {
    let mut code = None;
    // SAFETY: the text and the names live through the call.
    unsafe {
        D3DCompile(
            SHADERS.as_ptr().cast(),
            SHADERS.len(),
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

fn bytes(code: &ID3DBlob) -> &[u8] {
    // SAFETY: the bytes are the blob's, and stay for as long as it does.
    unsafe { std::slice::from_raw_parts(code.GetBufferPointer().cast(), code.GetBufferSize()) }
}

impl Finish {
    pub fn new(device: &ID3D11Device, texture: &ID3D11Texture2D) -> Result<Self> {
        let (mut picture, mut corners, mut solid, mut clear) = (None, None, None, None);
        let mut dimmer = None;
        let mut blend = D3D11_BLEND_DESC::default();
        blend.RenderTarget[0] = D3D11_RENDER_TARGET_BLEND_DESC {
            BlendEnable: true.into(),
            SrcBlend: D3D11_BLEND_BLEND_FACTOR,
            DestBlend: D3D11_BLEND_ZERO,
            BlendOp: D3D11_BLEND_OP_ADD,
            SrcBlendAlpha: D3D11_BLEND_BLEND_FACTOR,
            DestBlendAlpha: D3D11_BLEND_ZERO,
            BlendOpAlpha: D3D11_BLEND_OP_ADD,
            RenderTargetWriteMask: D3D11_COLOR_WRITE_ENABLE_ALL.0 as u8,
        };
        // SAFETY: the texture is this device's, and the code was compiled for what it is given to.
        unsafe {
            device.CreateShaderResourceView(texture, None, Some(&mut picture))?;
            device.CreateBlendState(&blend, Some(&mut dimmer))?;
            let code = compile(s!("corner"), s!("vs_4_0"))?;
            device.CreateVertexShader(bytes(&code), None, Some(&mut corners))?;
            let code = compile(s!("solid"), s!("ps_4_0"))?;
            device.CreatePixelShader(bytes(&code), None, Some(&mut solid))?;
            let code = compile(s!("clear"), s!("ps_4_0"))?;
            device.CreatePixelShader(bytes(&code), None, Some(&mut clear))?;
        }
        let none = windows::core::Error::empty;
        Ok(Self {
            picture: picture.ok_or_else(none)?,
            corners: corners.ok_or_else(none)?,
            solid: solid.ok_or_else(none)?,
            clear: clear.ok_or_else(none)?,
            dimmer: dimmer.ok_or_else(none)?,
        })
    }

    pub fn draw(
        &self,
        context: &ID3D11DeviceContext,
        page: &ID3D11RenderTargetView,
        (width, height): (u32, u32),
        is_clear: bool,
        brightness: f32,
    ) {
        let solidity = if is_clear { brightness } else { 1.0 };
        let left = [brightness, brightness, brightness, solidity];
        let whole = D3D11_VIEWPORT {
            Width: width as f32,
            Height: height as f32,
            MaxDepth: 1.0,
            ..D3D11_VIEWPORT::default()
        };
        let shader = if is_clear { &self.clear } else { &self.solid };
        // SAFETY: all of it is of the same device, and is only used by this thread.
        unsafe {
            context.OMSetRenderTargets(Some(&[Some(page.clone())]), None);
            context.OMSetBlendState(&self.dimmer, Some(&left), u32::MAX);
            context.OMSetDepthStencilState(None, 0);
            context.RSSetState(None);
            context.RSSetViewports(Some(&[whole]));
            context.IASetInputLayout(None);
            context.IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            context.VSSetShader(&self.corners, None);
            context.GSSetShader(None, None);
            context.PSSetShader(shader, None);
            context.PSSetShaderResources(0, Some(&[Some(self.picture.clone())]));
            context.Draw(3, 0);
            // Neither may still be in use when the next picture is drawn.
            context.PSSetShaderResources(0, Some(&[None]));
            context.OMSetRenderTargets(None, None);
        }
    }
}
