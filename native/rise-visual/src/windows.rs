//! Draws with Direct3D 11 on a swap chain, which the page shows through a `SwapChainPanel`.

#[path = "windows/finish.rs"]
mod finish;
#[path = "windows/frost.rs"]
mod frost;
#[path = "windows/shared.rs"]
mod shared;
#[path = "windows/tint.rs"]
mod tint;

use std::ffi::c_void;

use rise_core::visualiser::{HEIGHT, WIDTH};
use rise_eel::Sound;
use windows::core::Interface;
use windows::Win32::Foundation::HMODULE;
use windows::Win32::Graphics::Direct3D::{
    D3D_DRIVER_TYPE, D3D_DRIVER_TYPE_HARDWARE, D3D_DRIVER_TYPE_WARP,
};
use windows::Win32::Graphics::Direct3D11::{
    D3D11CreateDevice, ID3D11Device, ID3D11DeviceContext, ID3D11RenderTargetView,
    ID3D11ShaderResourceView, ID3D11Texture2D, D3D11_CPU_ACCESS_READ,
    D3D11_CREATE_DEVICE_BGRA_SUPPORT, D3D11_CREATE_DEVICE_PREVENT_INTERNAL_THREADING_OPTIMIZATIONS,
    D3D11_MAPPED_SUBRESOURCE, D3D11_MAP_READ, D3D11_SDK_VERSION, D3D11_TEXTURE2D_DESC,
    D3D11_USAGE_STAGING,
};
use windows::Win32::Graphics::Dxgi::Common::{
    DXGI_ALPHA_MODE_PREMULTIPLIED, DXGI_FORMAT_B8G8R8A8_UNORM, DXGI_SAMPLE_DESC,
};
use windows::Win32::Graphics::Dxgi::{
    IDXGIDevice1, IDXGIFactory2, IDXGISwapChain2, DXGI_MATRIX_3X2_F, DXGI_PRESENT,
    DXGI_SCALING_STRETCH, DXGI_SWAP_CHAIN_DESC1, DXGI_SWAP_CHAIN_FLAG,
    DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL, DXGI_USAGE_RENDER_TARGET_OUTPUT,
};
use windows::Win32::System::Threading::{
    GetCurrentThread, SetThreadPriority, THREAD_PRIORITY_BELOW_NORMAL,
};

use crate::easel::Look;
use crate::tint::Tint;
use crate::{Panel, Picture, Size};
use finish::{Finish, Sheet};
use frost::{Frost, Scene};

pub(crate) use shared::{leave_out_window, Shared};
pub(crate) use windows::core::Result;

/// What the page is given.
#[derive(Debug)]
pub(crate) struct Surface {
    device: ID3D11Device,
    context: ID3D11DeviceContext,
    chain: IDXGISwapChain2,
}

/// The same for the thread that draws.
pub(crate) struct Stage {
    device: ID3D11Device,
    context: ID3D11DeviceContext,
    chain: IDXGISwapChain2,
}

// SAFETY: the device and the swap chain may be used from any thread, and the context is only used by
// the one that has the stage.
unsafe impl Send for Stage {}
// SAFETY: as above. The surface itself does no more than give the address of its swap chain.
unsafe impl Send for Surface {}
// SAFETY: as above.
unsafe impl Sync for Surface {}

impl Surface {
    pub fn open() -> std::result::Result<Self, String> {
        Self::create(D3D_DRIVER_TYPE_HARDWARE)
            .or_else(|_| Self::create(D3D_DRIVER_TYPE_WARP))
            .map_err(|error| error.message())
    }

    /// One that draws the same on every computer.
    #[cfg(test)]
    pub fn for_tests() -> Self {
        Self::create(D3D_DRIVER_TYPE_WARP).expect("a surface")
    }

    fn create(driver: D3D_DRIVER_TYPE) -> Result<Self> {
        let (mut device, mut context) = (None, None);
        let flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT
            | D3D11_CREATE_DEVICE_PREVENT_INTERNAL_THREADING_OPTIMIZATIONS;
        // SAFETY: all that is pointed at lives through each call.
        unsafe {
            D3D11CreateDevice(
                None,
                driver,
                HMODULE::default(),
                flags,
                None,
                D3D11_SDK_VERSION,
                Some(&mut device),
                None,
                Some(&mut context),
            )?;
            let device: ID3D11Device = device.ok_or_else(windows::core::Error::empty)?;
            let context = context.ok_or_else(windows::core::Error::empty)?;
            let dxgi: IDXGIDevice1 = device.cast()?;
            dxgi.SetMaximumFrameLatency(1)?;
            let factory: IDXGIFactory2 = dxgi.GetAdapter()?.GetParent()?;
            let description = DXGI_SWAP_CHAIN_DESC1 {
                Width: WIDTH as u32,
                Height: HEIGHT as u32,
                Format: DXGI_FORMAT_B8G8R8A8_UNORM,
                SampleDesc: DXGI_SAMPLE_DESC {
                    Count: 1,
                    Quality: 0,
                },
                BufferUsage: DXGI_USAGE_RENDER_TARGET_OUTPUT,
                BufferCount: 2,
                Scaling: DXGI_SCALING_STRETCH,
                SwapEffect: DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL,
                AlphaMode: DXGI_ALPHA_MODE_PREMULTIPLIED,
                ..DXGI_SWAP_CHAIN_DESC1::default()
            };
            let chain = factory
                .CreateSwapChainForComposition(&device, &description, None)?
                .cast()?;
            Ok(Self {
                device,
                context,
                chain,
            })
        }
    }

    pub fn stage(&self) -> Stage {
        Stage {
            device: self.device.clone(),
            context: self.context.clone(),
            chain: self.chain.clone(),
        }
    }

    pub fn address(&self) -> *mut c_void {
        self.chain.as_raw()
    }

    /// The page shows the swap chain, so nobody else needs to.
    #[allow(clippy::unused_self)]
    pub fn read<T>(&self, _: impl FnOnce(&Picture) -> T) -> Option<T> {
        None
    }
}

/// A preset of `MilkDrop`, ready to be drawn.
pub(crate) type Milk = rise_milk::Renderer<rise_milk::d3d11::Card>;

pub(crate) struct Easel {
    stage: Stage,
    /// The last two pictures, the newest second.
    sheets: [Option<Sheet>; 2],
    /// Puts them on the page. None before there is one.
    finish: Option<Finish>,
    tint: Option<ID3D11ShaderResourceView>,
    /// How large what the page is given is. The same as the picture, unless there are panels.
    page: (u32, u32),
    /// What lies over it on the page.
    panels: Vec<Panel>,
    /// Blurs what is behind those. None before there are any, and if it could not be started.
    frost: Option<Frost>,
    has_tried_frost: bool,
    /// Where the picture is drawn while there are panels.
    scene: Option<Scene>,
}

impl Easel {
    pub fn new(stage: Stage) -> Self {
        Self {
            stage,
            sheets: [None, None],
            finish: None,
            tint: None,
            page: (WIDTH as u32, HEIGHT as u32),
            panels: Vec::new(),
            frost: None,
            has_tried_frost: false,
            scene: None,
        }
    }

    /// Lets everything else on the computer go first.
    pub fn give_way(&self) {
        // SAFETY: this only concerns this thread, which is made for the picture, and its own device.
        unsafe {
            let _ = SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_BELOW_NORMAL);
            if let Ok(dxgi) = self.stage.device.cast::<IDXGIDevice1>() {
                let _ = dxgi.SetGPUThreadPriority(-7);
            }
        }
    }

    pub fn set_tint(&mut self, tint: Option<Tint>) {
        self.tint = tint.and_then(|tint| tint::view(&tint, &self.stage.device).ok());
    }

    pub fn set_panels(&mut self, panels: Vec<Panel>) {
        self.panels = panels;
        if !self.panels.is_empty() && !self.has_tried_frost {
            self.has_tried_frost = true;
            self.frost = Frost::new(&self.stage.device).ok();
        }
    }

    /// Has a page for pictures of this size. While there are panels, `page` is how large it is.
    pub fn fit(&mut self, picture: (u32, u32), page: (u32, u32)) -> Result<()> {
        let has_scene = self.frost.is_some() && !self.panels.is_empty();
        if !has_scene {
            self.scene = None;
        } else if self
            .scene
            .as_ref()
            .map_or(true, |scene| scene.size != picture)
        {
            self.scene = Some(Scene::new(&self.stage.device, picture)?);
        }
        let page = if has_scene { page } else { picture };
        if self.page != page {
            self.fit_page(page)?;
        }
        Ok(())
    }

    fn fit_page(&mut self, (width, height): (u32, u32)) -> Result<()> {
        // SAFETY: nobody has the old pictures any more once the context lets go of them.
        unsafe {
            self.stage.context.ClearState();
            self.stage.context.Flush();
            self.stage.chain.ResizeBuffers(
                2,
                width,
                height,
                DXGI_FORMAT_B8G8R8A8_UNORM,
                DXGI_SWAP_CHAIN_FLAG(0),
            )?;
        }
        self.page = (width, height);
        Ok(())
    }

    /// Fills a page of this size with the picture. Unless all of it is to be seen, what is of another
    /// shape is cut off at the sides.
    pub fn place(&self, size: Size, is_whole: bool) {
        let (width, height) = (self.page.0 as f32, self.page.1 as f32);
        let (across, down) = (size.width / width, size.height / height);
        // With panels, the page has its shape already.
        let scale = if is_whole || self.scene.is_some() {
            (across, down)
        } else {
            (across.max(down), across.max(down))
        };
        let place = DXGI_MATRIX_3X2_F {
            _11: scale.0,
            _22: scale.1,
            _31: (size.width - width * scale.0) / 2.0,
            _32: (size.height - height * scale.1) / 2.0,
            ..DXGI_MATRIX_3X2_F::default()
        };
        // SAFETY: the matrix lives through the call.
        let _ = unsafe { self.stage.chain.SetMatrixTransform(&place) };
    }

    /// Whether the newest picture is of this size, and came from the processor.
    pub fn has(&self, size: (u32, u32)) -> bool {
        self.sheets[1]
            .as_ref()
            .is_some_and(|sheet| sheet.size == size && sheet.target.is_none())
    }

    /// Lets go of the pictures.
    pub fn forget(&mut self) {
        self.sheets = [None, None];
    }

    /// Has these pixels be the newest picture. The one before is kept if it `turns_into` this one.
    pub fn put(&mut self, size: (u32, u32), pixels: &[u32], turns_into: bool) -> Result<()> {
        if turns_into {
            self.sheets.swap(0, 1);
        }
        if !self.has(size) {
            self.sheets[1] = Some(Sheet::filled(&self.stage.device, size)?);
        }
        if let Some(sheet) = &self.sheets[1] {
            sheet.fill(&self.stage.context, pixels);
        }
        Ok(())
    }

    pub fn milk(&self, preset: rise_milk::Preset) -> Result<Milk> {
        let mut milk = Milk::new(&self.stage.device)?;
        milk.load(preset);
        Ok(milk)
    }

    /// Draws so many pictures of a preset, each `seconds` after the one before.
    #[allow(clippy::too_many_arguments)]
    pub fn draw_milk(
        &mut self,
        milk: &mut Milk,
        size: (u32, u32),
        adjust: rise_milk::Adjust,
        is_new: bool,
        steps: u32,
        sound: &Sound,
        seconds: f32,
    ) -> Result<()> {
        let (width, height) = size;
        let is_ready = |sheet: &Option<Sheet>| {
            let fits = |sheet: &Sheet| sheet.size == size && sheet.target.is_some();
            sheet.as_ref().is_some_and(fits)
        };
        let is_empty = !self.sheets.iter().all(is_ready);
        if is_empty {
            let sheet = || Sheet::drawn(&self.stage.device, size);
            self.sheets = [Some(sheet()?), Some(sheet()?)];
        }
        let target = |sheets: &[Option<Sheet>; 2]| {
            let target = sheets[1].as_ref().and_then(|sheet| sheet.target.clone());
            target.ok_or_else(windows::core::Error::empty)
        };
        if is_new {
            milk.warm_up(&target(&self.sheets)?, width, height)?;
        }
        milk.adjust(adjust);
        // Both have something on them before they are shown.
        for _ in 0..steps.max(if is_empty { 2 } else { 0 }) {
            self.sheets.swap(0, 1);
            milk.draw(sound, seconds, &target(&self.sheets)?, width, height)?;
        }
        Ok(())
    }

    /// Puts what the last two pictures are to look like where the page, or the panels, have it from.
    pub fn draw(&mut self, look: &Look) -> Result<()> {
        let [before, Some(now)] = &self.sheets else {
            return Ok(());
        };
        let before = before.as_ref().filter(|before| before.size == now.size);
        let finish = match &mut self.finish {
            Some(finish) => finish,
            none => none.insert(Finish::new(&self.stage.device)?),
        };
        let tint = self.tint.as_ref().filter(|_| look.is_tinted);
        let page = drawn_on(&self.stage, self.scene.as_ref())?;
        finish.draw(
            &self.stage.context,
            &page,
            [before.unwrap_or(now), now],
            look,
            tint,
        );
        Ok(())
    }

    /// Leaves nothing in the picture.
    pub fn clear(&mut self, is_transparent: bool) -> Result<()> {
        let solid = if is_transparent { 0.0 } else { 1.0 };
        let page = drawn_on(&self.stage, self.scene.as_ref())?;
        // SAFETY: the target is this device's.
        unsafe {
            self.stage
                .context
                .ClearRenderTargetView(&page, &[0.0, 0.0, 0.0, solid]);
        };
        Ok(())
    }

    /// Puts the picture on the page with what is behind the panels blurred, if it is not there yet.
    pub fn draw_panels(&mut self, size: Size, is_whole: bool) -> Result<()> {
        let (Some(scene), Some(frost)) = (&self.scene, &mut self.frost) else {
            return Ok(());
        };
        let page = target_of(&self.stage.device, &back_buffer(&self.stage)?)?;
        let part = if is_whole {
            [1.0, 1.0]
        } else {
            // What is of another shape is cut off at the sides.
            let across = size.width / scene.size.0 as f32;
            let down = size.height / scene.size.1 as f32;
            let scale = across.max(down);
            [across / scale, down / scale]
        };
        frost.draw(
            &self.stage.device,
            &self.stage.context,
            scene,
            &page,
            self.page,
            size,
            part,
            &self.panels,
        )
    }

    /// Shows the page, for at least so many pictures of the screen. This waits for the screen.
    pub fn show(&mut self, interval: u32) -> Result<()> {
        // SAFETY: nothing else uses the swap chain meanwhile.
        unsafe { self.stage.chain.Present(interval, DXGI_PRESENT(0)).ok() }
    }

    /// What the page has been given.
    pub fn page(&self) -> Result<Picture> {
        let stage = &self.stage;
        let page = back_buffer(stage)?;
        let (mut description, mut copy) = (D3D11_TEXTURE2D_DESC::default(), None);
        let mut mapped = D3D11_MAPPED_SUBRESOURCE::default();
        // SAFETY: the copy is as large as the page, and is only read while it is mapped.
        unsafe {
            page.GetDesc(&mut description);
            description.Usage = D3D11_USAGE_STAGING;
            description.BindFlags = 0;
            description.CPUAccessFlags = D3D11_CPU_ACCESS_READ.0 as u32;
            description.MiscFlags = 0;
            stage
                .device
                .CreateTexture2D(&description, None, Some(&mut copy))?;
            let copy = copy.ok_or_else(windows::core::Error::empty)?;
            stage.context.CopyResource(&copy, &page);
            stage
                .context
                .Map(&copy, 0, D3D11_MAP_READ, 0, Some(&mut mapped))?;
            let (width, height) = (description.Width, description.Height);
            let row = mapped.RowPitch as usize / 4;
            let mut pixels = Vec::with_capacity((width * height) as usize);
            for line in 0..height as usize {
                let start = mapped.pData.cast::<u32>().add(line * row);
                pixels.extend_from_slice(std::slice::from_raw_parts(start, width as usize));
            }
            stage.context.Unmap(&copy, 0);
            Ok(Picture {
                width,
                height,
                pixels,
            })
        }
    }
}

/// What the picture is drawn on: the page itself, unless something is to be done to it first.
fn drawn_on(stage: &Stage, scene: Option<&Scene>) -> Result<ID3D11RenderTargetView> {
    match scene {
        Some(scene) => target_of(&stage.device, &scene.texture),
        None => target_of(&stage.device, &back_buffer(stage)?),
    }
}

fn back_buffer(stage: &Stage) -> Result<ID3D11Texture2D> {
    // SAFETY: the swap chain is only used by this thread.
    unsafe { stage.chain.GetBuffer(0) }
}

fn target_of(device: &ID3D11Device, texture: &ID3D11Texture2D) -> Result<ID3D11RenderTargetView> {
    let mut target = None;
    // SAFETY: the texture is this device's, and was made to be drawn on.
    unsafe { device.CreateRenderTargetView(texture, None, Some(&mut target))? };
    target.ok_or_else(windows::core::Error::empty)
}

fn view_of(device: &ID3D11Device, texture: &ID3D11Texture2D) -> Result<ID3D11ShaderResourceView> {
    let mut view = None;
    // SAFETY: the texture is this device's, and was made to be read from.
    unsafe { device.CreateShaderResourceView(texture, None, Some(&mut view))? };
    view.ok_or_else(windows::core::Error::empty)
}
