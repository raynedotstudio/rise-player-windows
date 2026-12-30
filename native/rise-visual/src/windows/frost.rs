//! Blurs what lies behind the panels of the page. The page cannot do so itself: to its acrylic, a
//! swap chain is black.

use windows::core::{s, Result};
use windows::Win32::Graphics::Direct3D::D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST;
use windows::Win32::Graphics::Direct3D11::{
    ID3D11Buffer, ID3D11Device, ID3D11DeviceContext, ID3D11PixelShader, ID3D11RenderTargetView,
    ID3D11ShaderResourceView, ID3D11Texture2D, ID3D11VertexShader, D3D11_VIEWPORT,
};

use super::{finish, target_of, view_of};
use crate::{Panel, Size};

/// The most panels that are blurred at a time.
const MOST: usize = 4;
/// The blur is made of a picture this many times smaller than the page. It is as wide as that of
/// acrylic, which is 30 of the page's pixels.
const SMALLER: f32 = 8.0;

const SHADERS: &str = include_str!("frost.hlsl");

/// The picture before it is put on the page.
pub(super) struct Scene {
    pub texture: ID3D11Texture2D,
    pub size: (u32, u32),
    view: ID3D11ShaderResourceView,
}

/// A small picture, and the one it is made from or into.
struct Small {
    size: (u32, u32),
    targets: [ID3D11RenderTargetView; 2],
    views: [ID3D11ShaderResourceView; 2],
}

/// `Page` of the shaders.
#[repr(C)]
#[derive(Default)]
struct Page {
    part: [f32; 2],
    dips: [f32; 2],
    along: [f32; 2],
    pixel: f32,
    count: f32,
    places: [[f32; 4]; MOST],
    shapes: [[f32; 4]; MOST],
}

pub(super) struct Frost {
    corners: ID3D11VertexShader,
    shrink: ID3D11PixelShader,
    soften: ID3D11PixelShader,
    whole: ID3D11PixelShader,
    page: ID3D11Buffer,
    small: Option<Small>,
}

impl Scene {
    pub fn new(device: &ID3D11Device, size: (u32, u32)) -> Result<Self> {
        let texture = finish::picture(device, size)?;
        Ok(Self {
            view: view_of(device, &texture)?,
            texture,
            size,
        })
    }
}

impl Small {
    fn new(device: &ID3D11Device, size: (u32, u32)) -> Result<Self> {
        let first = finish::picture(device, size)?;
        let second = finish::picture(device, size)?;
        Ok(Self {
            size,
            targets: [target_of(device, &first)?, target_of(device, &second)?],
            views: [view_of(device, &first)?, view_of(device, &second)?],
        })
    }
}

impl Frost {
    pub fn new(device: &ID3D11Device) -> Result<Self> {
        Ok(Self {
            corners: finish::vertex_shader(device, SHADERS, s!("corner"))?,
            shrink: finish::pixel_shader(device, SHADERS, s!("shrink"))?,
            soften: finish::pixel_shader(device, SHADERS, s!("soften"))?,
            whole: finish::pixel_shader(device, SHADERS, s!("whole"))?,
            page: finish::numbers(device, size_of::<Page>())?,
            small: None,
        })
    }

    /// Fills the page with the scene, blurred where the panels are.
    /// `part` is how much of the scene the page has room for, across and down.
    #[allow(clippy::too_many_arguments)]
    pub fn draw(
        &mut self,
        device: &ID3D11Device,
        context: &ID3D11DeviceContext,
        scene: &Scene,
        target: &ID3D11RenderTargetView,
        pixels: (u32, u32),
        size: Size,
        part: [f32; 2],
        panels: &[Panel],
    ) -> Result<()> {
        let less = |length: f32| ((length / SMALLER).round() as u32).max(8);
        let wanted = (less(size.width), less(size.height));
        if self
            .small
            .as_ref()
            .map_or(true, |small| small.size != wanted)
        {
            self.small = Some(Small::new(device, wanted)?);
        }
        let Some(small) = &self.small else {
            return Ok(());
        };
        let mut page = Page {
            part,
            dips: [size.width, size.height],
            pixel: size.width / pixels.0 as f32,
            count: panels.len().min(MOST) as f32,
            ..Page::default()
        };
        for (n, panel) in panels.iter().take(MOST).enumerate() {
            page.places[n] = [panel.x, panel.y, panel.width, panel.height];
            page.shapes[n] = [panel.radius, panel.strength, 0.0, 0.0];
        }
        let (across, down) = (1.0 / wanted.0 as f32, 1.0 / wanted.1 as f32);
        // SAFETY: all of it is of the same device, and is only used by this thread.
        unsafe {
            context.OMSetBlendState(None, None, u32::MAX);
            context.OMSetDepthStencilState(None, 0);
            context.RSSetState(None);
            context.IASetInputLayout(None);
            context.IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            context.VSSetShader(&self.corners, None);
            context.GSSetShader(None, None);
            context.PSSetConstantBuffers(0, Some(&[Some(self.page.clone())]));
            // The usual one is smooth, and stays within the edges.
            context.PSSetSamplers(0, Some(&[None]));
        }
        let views = [&scene.view, &small.views[0]];
        page.along = [across, down];
        self.fill(
            context,
            &page,
            &self.shrink,
            [views[0], views[0]],
            &small.targets[0],
            wanted,
        );
        page.along = [across, 0.0];
        self.fill(
            context,
            &page,
            &self.soften,
            [views[1], views[1]],
            &small.targets[1],
            wanted,
        );
        page.along = [0.0, down];
        let half_done = &small.views[1];
        self.fill(
            context,
            &page,
            &self.soften,
            [half_done, half_done],
            &small.targets[0],
            wanted,
        );
        self.fill(context, &page, &self.whole, views, target, pixels);
        Ok(())
    }

    fn fill(
        &self,
        context: &ID3D11DeviceContext,
        page: &Page,
        shader: &ID3D11PixelShader,
        from: [&ID3D11ShaderResourceView; 2],
        to: &ID3D11RenderTargetView,
        (width, height): (u32, u32),
    ) {
        let area = D3D11_VIEWPORT {
            Width: width as f32,
            Height: height as f32,
            MaxDepth: 1.0,
            ..D3D11_VIEWPORT::default()
        };
        // SAFETY: as in `draw`. The buffer is as large as what is copied to it.
        unsafe {
            context.UpdateSubresource(&self.page, 0, None, std::ptr::from_ref(page).cast(), 0, 0);
            context.OMSetRenderTargets(Some(&[Some(to.clone())]), None);
            context.RSSetViewports(Some(&[area]));
            context.PSSetShader(shader, None);
            context.PSSetShaderResources(0, Some(&from.map(|view| Some(view.clone()))));
            context.Draw(3, 0);
            // None may still be in use when it is drawn on next.
            context.PSSetShaderResources(0, Some(&[None, None]));
            context.OMSetRenderTargets(None, None);
        }
    }
}
