//! Direct3D 11: mpv draws straight into the back buffer of a swap chain, which the page shows
//! through a `SwapChainPanel`.

use std::ffi::{c_int, c_void};
use std::sync::Arc;

use windows::core::{Interface, Result};
use windows::Win32::Foundation::{BOOL, HMODULE};
use windows::Win32::Graphics::Direct3D::{
    D3D_DRIVER_TYPE, D3D_DRIVER_TYPE_HARDWARE, D3D_DRIVER_TYPE_WARP,
};
use windows::Win32::Graphics::Direct3D11::{
    D3D11CreateDevice, ID3D11Device, ID3D11DeviceContext, ID3D11Multithread, ID3D11Texture2D,
    D3D11_CREATE_DEVICE_BGRA_SUPPORT, D3D11_SDK_VERSION,
};
use windows::Win32::Graphics::Dxgi::Common::{
    DXGI_ALPHA_MODE_IGNORE, DXGI_FORMAT_B8G8R8A8_UNORM, DXGI_SAMPLE_DESC,
};
use windows::Win32::Graphics::Dxgi::{
    IDXGIDevice1, IDXGIDevice3, IDXGIFactory2, IDXGISwapChain1, DXGI_PRESENT, DXGI_SCALING_STRETCH,
    DXGI_SWAP_CHAIN_DESC1, DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL, DXGI_USAGE_RENDER_TARGET_OUTPUT,
};

use crate::render::{is, Param, Renderer, Signal};
use crate::{Mpv, MpvError};

// These are of the libmpv that comes with the app; the usual one has no Direct3D 11.
const D3D11_INIT_PARAMS: c_int = 21;
const D3D11_FBO: c_int = 22;

/// The device that mpv draws with and the page is shown from.
pub(super) struct Card {
    device: ID3D11Device,
    context: ID3D11DeviceContext,
}

pub(super) struct Page {
    chain: IDXGISwapChain1,
    size: (u32, u32),
}

// SAFETY: the device is protected for use from several threads, and so is all that is made with it.
unsafe impl Send for Card {}
// SAFETY: as above.
unsafe impl Send for Page {}

impl Card {
    /// The hardware's, and else the one of Windows that uses the processor, so that both are drawn on
    /// in the same way.
    pub fn open() -> std::result::Result<Self, String> {
        Self::create(D3D_DRIVER_TYPE_HARDWARE)
            .or_else(|_| Self::create(D3D_DRIVER_TYPE_WARP))
            .map_err(|error| error.message())
    }

    fn create(driver: D3D_DRIVER_TYPE) -> Result<Self> {
        let (mut device, mut context) = (None, None);
        // SAFETY: all that is pointed at lives through each call.
        unsafe {
            D3D11CreateDevice(
                None,
                driver,
                HMODULE::default(),
                D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                None,
                D3D11_SDK_VERSION,
                Some(&mut device),
                None,
                Some(&mut context),
            )?;
            let device: ID3D11Device = device.ok_or_else(windows::core::Error::empty)?;
            let context = context.ok_or_else(windows::core::Error::empty)?;
            let threads: ID3D11Multithread = device.cast()?;
            let _ = threads.SetMultithreadProtected(BOOL::from(true));
            Ok(Self { device, context })
        }
    }

    pub fn renderer(
        &self,
        mpv: &Mpv,
        signal: Arc<Signal>,
    ) -> std::result::Result<Renderer, MpvError> {
        let device = self.device.as_raw();
        let mut params = [
            Param::new(is::API_TYPE, c"d3d11".as_ptr()),
            Param::new(D3D11_INIT_PARAMS, &device),
            Param::END,
        ];
        Renderer::new(mpv, &mut params, signal)
    }

    pub fn page(&self, size: (u32, u32)) -> std::result::Result<Page, String> {
        let chain = self.chain(size).map_err(|error| error.message())?;
        Ok(Page { chain, size })
    }

    fn chain(&self, (width, height): (u32, u32)) -> Result<IDXGISwapChain1> {
        let description = DXGI_SWAP_CHAIN_DESC1 {
            Width: width,
            Height: height,
            Format: DXGI_FORMAT_B8G8R8A8_UNORM,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            BufferUsage: DXGI_USAGE_RENDER_TARGET_OUTPUT,
            BufferCount: 2,
            Scaling: DXGI_SCALING_STRETCH,
            SwapEffect: DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL,
            AlphaMode: DXGI_ALPHA_MODE_IGNORE,
            ..DXGI_SWAP_CHAIN_DESC1::default()
        };
        // SAFETY: the description lives through the call.
        unsafe {
            let dxgi: IDXGIDevice1 = self.device.cast()?;
            let factory: IDXGIFactory2 = dxgi.GetAdapter()?.GetParent()?;
            let chain = factory.CreateSwapChainForComposition(&self.device, &description, None)?;
            dxgi.SetMaximumFrameLatency(1)?;
            Ok(chain)
        }
    }
}

impl Drop for Card {
    fn drop(&mut self) {
        // What was let go of is only freed once the device has been told to finish with it.
        // SAFETY: nothing draws with it any more.
        unsafe {
            self.context.ClearState();
            self.context.Flush();
            if let Ok(dxgi) = self.device.cast::<IDXGIDevice3>() {
                dxgi.Trim();
            }
        }
    }
}

impl Page {
    pub fn size(&self) -> (u32, u32) {
        self.size
    }

    /// The swap chain, which stays until it is released there too.
    pub fn address(&self) -> *mut c_void {
        self.chain.clone().into_raw()
    }

    /// Draws the picture and shows it.
    pub fn draw(&self, renderer: &Renderer) -> std::result::Result<(), String> {
        // SAFETY: a plain call.
        let back: ID3D11Texture2D =
            unsafe { self.chain.GetBuffer(0) }.map_err(|error| error.message())?;
        let texture = back.as_raw();
        let do_not_wait: c_int = 0;
        let mut params = [
            Param::new(D3D11_FBO, &texture),
            Param::new(is::BLOCK_FOR_TARGET_TIME, &do_not_wait),
            Param::END,
        ];
        renderer
            .render(&mut params)
            .map_err(|error| error.to_string())?;
        // A card that was lost fails the next picture, which is told.
        // SAFETY: only the thread that draws uses the swap chain.
        let _ = unsafe { self.chain.Present(0, DXGI_PRESENT(0)) };
        Ok(())
    }
}

#[cfg(test)]
pub(super) fn release(address: *mut c_void) {
    // SAFETY: it is one that `Page::address` gave, and is given back once.
    drop(unsafe { IDXGISwapChain1::from_raw(address) });
}
