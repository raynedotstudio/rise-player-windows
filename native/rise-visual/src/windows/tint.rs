//! The listener's colours for the graphics card.

use windows::core::Result;
use windows::Win32::Graphics::Direct3D11::{
    ID3D11Device, ID3D11ShaderResourceView, D3D11_BIND_SHADER_RESOURCE, D3D11_SUBRESOURCE_DATA,
    D3D11_TEXTURE3D_DESC, D3D11_USAGE_IMMUTABLE,
};
use windows::Win32::Graphics::Dxgi::Common::DXGI_FORMAT_R8G8B8A8_UNORM;

use crate::tint::{Tint, STEPS};

pub(super) fn view(tint: &Tint, device: &ID3D11Device) -> Result<ID3D11ShaderResourceView> {
    let description = D3D11_TEXTURE3D_DESC {
        Width: STEPS as u32,
        Height: STEPS as u32,
        Depth: STEPS as u32,
        MipLevels: 1,
        // Red and blue have each other's place, which the shader puts right.
        Format: DXGI_FORMAT_R8G8B8A8_UNORM,
        Usage: D3D11_USAGE_IMMUTABLE,
        BindFlags: D3D11_BIND_SHADER_RESOURCE.0 as u32,
        ..D3D11_TEXTURE3D_DESC::default()
    };
    let first = D3D11_SUBRESOURCE_DATA {
        pSysMem: tint.table().as_ptr().cast(),
        SysMemPitch: (STEPS * 4) as u32,
        SysMemSlicePitch: (STEPS * STEPS * 4) as u32,
    };
    let (mut texture, mut view) = (None, None);
    // SAFETY: the table is as large as the texture, and lives through the call that copies it.
    unsafe {
        device.CreateTexture3D(&description, Some(&first), Some(&mut texture))?;
        let texture = texture.ok_or_else(windows::core::Error::empty)?;
        device.CreateShaderResourceView(&texture, None, Some(&mut view))?;
    }
    view.ok_or_else(windows::core::Error::empty)
}
