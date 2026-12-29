//! Draws with Direct3D 11 on a swap chain, which the page shows through a `SwapChainPanel`.

#[path = "windows/finish.rs"]
mod finish;

use std::ffi::c_void;
use std::mem::take;
use std::sync::atomic::Ordering;
use std::sync::PoisonError;
use std::time::{Duration, Instant};

use rise_avs::Avs;
use rise_core::visualiser::{see_through, Visualiser, BANDS, CUSTOM, HEIGHT, WIDTH};
use windows::core::{Interface, Result};
use windows::Win32::Foundation::HMODULE;
use windows::Win32::Graphics::Direct3D::{
    D3D_DRIVER_TYPE, D3D_DRIVER_TYPE_HARDWARE, D3D_DRIVER_TYPE_WARP,
};
use windows::Win32::Graphics::Direct3D11::{
    D3D11CreateDevice, ID3D11Device, ID3D11DeviceContext, ID3D11RenderTargetView, ID3D11Texture2D,
    D3D11_CREATE_DEVICE_BGRA_SUPPORT, D3D11_CREATE_DEVICE_PREVENT_INTERNAL_THREADING_OPTIMIZATIONS,
    D3D11_SDK_VERSION,
};
use windows::Win32::Graphics::Dxgi::Common::{
    DXGI_ALPHA_MODE_PREMULTIPLIED, DXGI_FORMAT_B8G8R8A8_UNORM, DXGI_SAMPLE_DESC,
};
use windows::Win32::Graphics::Dxgi::{
    IDXGIDevice1, IDXGIFactory2, IDXGISwapChain2, DXGI_MATRIX_3X2_F, DXGI_PRESENT,
    DXGI_SCALING_STRETCH, DXGI_SWAP_CHAIN_DESC1, DXGI_SWAP_CHAIN_FLAG,
    DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL, DXGI_USAGE_RENDER_TARGET_OUTPUT,
};

use crate::listen::Listener;
use crate::{Changes, Desk, Size};
use finish::Finish;

/// How long the picture goes on after the music has stopped, to come to rest.
const SETTLES: Duration = Duration::from_millis(1200);
/// A window that is being resized has another size each frame. The canvas waits for the last.
const SIZE_SETTLES: Duration = Duration::from_millis(200);
/// Presets of AVS move by the pixel, and were made for about this many.
const AVS_WIDTH: f32 = 640.0;
/// The most pixels that `MilkDrop` draws. More could hardly be told apart in what always moves.
const MILK_PIXELS: f32 = 1280.0 * 720.0;
/// Faster screens show each picture twice.
const FAST_SCREEN: Duration = Duration::from_micros(11_000);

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
}

/// The imported preset, ready to be drawn.
enum Preset {
    Avs(Box<Avs>),
    Milk(Box<rise_milk::Renderer>),
}

/// A picture between a preset and the page, on the graphics card.
struct Canvas {
    target: ID3D11RenderTargetView,
    finish: Finish,
}

struct Performer {
    stage: Stage,
    listener: Listener,
    effects: Visualiser,
    pixels: Vec<u32>,
    effect: String,
    is_transparent: bool,
    is_playing: bool,
    is_shown: bool,
    /// The last time something changed that has to be seen, even when nothing plays.
    stirred: Instant,
    size: Size,
    sized: Instant,
    /// How large the picture is.
    canvas: (u32, u32),
    canvas_size: Size,
    preset_file: String,
    preset: Option<Preset>,
    preset_began: Instant,
    milk_canvas: Option<Canvas>,
    drawn: Instant,
    pace: Pace,
}

/// Follows how often the screen shows a picture.
struct Pace {
    frames: u32,
    began: Instant,
    interval: u32,
}

impl Pace {
    fn new() -> Self {
        Self {
            frames: 0,
            began: Instant::now(),
            interval: 1,
        }
    }

    fn shown(&mut self) {
        const MEASURED: u32 = 60;
        self.frames += 1;
        if self.frames == MEASURED {
            let each = self.began.elapsed() / MEASURED / self.interval;
            self.interval = if each < FAST_SCREEN { 2 } else { 1 };
            *self = Self {
                interval: self.interval,
                ..Self::new()
            };
        }
    }
}

pub(crate) fn perform(stage: Stage, desk: &Desk) {
    let mut performer = Performer::new(stage);
    let mut is_broken = false;
    loop {
        let (changes, size) = {
            let mut orders = desk.orders();
            while !orders.is_over
                && orders.changes.is_empty()
                && orders.size.is_none()
                && (is_broken || performer.rests())
            {
                // The sound is let go of while nobody looks.
                performer.listener.listen(false);
                orders = desk
                    .has_orders
                    .wait(orders)
                    .unwrap_or_else(PoisonError::into_inner);
            }
            if orders.is_over {
                return;
            }
            (take(&mut orders.changes), orders.size.take())
        };
        for change in changes {
            performer.change(change);
        }
        if let Some(size) = size.filter(|size| *size != performer.size) {
            performer.size = size;
            performer.sized = Instant::now();
            performer.stirred = performer.sized;
            performer.place();
        }
        if is_broken || performer.rests() {
            continue;
        }
        // The graphics card can be taken away. What was drawn last then stays.
        is_broken = performer.show_next().is_err();
        desk.frames.fetch_add(1, Ordering::Relaxed);
    }
}

impl Performer {
    fn new(stage: Stage) -> Self {
        let now = Instant::now();
        Self {
            stage,
            listener: Listener::new(),
            effects: Visualiser::default(),
            pixels: Vec::new(),
            effect: String::new(),
            is_transparent: false,
            is_playing: false,
            is_shown: false,
            stirred: now,
            size: Size::default(),
            sized: now,
            canvas: (WIDTH as u32, HEIGHT as u32),
            canvas_size: Size::default(),
            preset_file: String::new(),
            preset: None,
            preset_began: now,
            milk_canvas: None,
            drawn: now,
            pace: Pace::new(),
        }
    }

    fn rests(&self) -> bool {
        !self.is_shown
            || !rise_core::visualiser::is_drawn(&self.effect)
            || self.size.width < 1.0
            || self.size.height < 1.0
            || !self.is_playing && self.stirred.elapsed() > SETTLES
    }

    fn change(&mut self, changes: Changes) {
        self.stirred = Instant::now();
        if let Some(is_transparent) = changes.transparent_background {
            self.is_transparent = is_transparent;
            self.effects.set_transparent(is_transparent);
        }
        if let Some(use_palette) = changes.use_palette {
            self.effects.use_palette(use_palette);
        }
        if let Some(palette) = changes.palette {
            self.effects.set_palette(palette);
        }
        if let Some(preset) = changes.preset {
            if !preset.eq_ignore_ascii_case(&self.preset_file) {
                self.preset_file = preset;
                self.forget_preset();
            }
        }
        if changes.reload {
            self.forget_preset();
        }
        if let Some(effect) = changes.effect {
            if effect != CUSTOM {
                self.forget_preset();
            }
            self.effect = effect;
        }
        if let Some(is_playing) = changes.is_playing {
            self.is_playing = is_playing;
        }
        if let Some(is_shown) = changes.is_shown {
            self.is_shown = is_shown;
            self.pace = Pace::new();
        }
    }

    fn forget_preset(&mut self) {
        self.preset = None;
        self.milk_canvas = None;
    }

    fn show_next(&mut self) -> Result<()> {
        self.listener.listen(true);
        self.listener.follow();
        let since_last = self.drawn.elapsed().as_secs_f32().min(0.1);
        self.drawn = Instant::now();
        if self.effect == CUSTOM {
            self.draw_preset(since_last)?;
        } else {
            self.fit(WIDTH as u32, HEIGHT as u32)?;
            self.pixels.resize(WIDTH * HEIGHT, 0);
            let bands: &[f32; BANDS] = &self.listener.heard.bands;
            self.effects.draw(&self.effect, bands, &mut self.pixels);
            self.copy_pixels()?;
        }
        // SAFETY: nothing else uses the swap chain meanwhile.
        unsafe {
            self.stage
                .chain
                .Present(self.pace.interval, DXGI_PRESENT(0))
                .ok()?;
        }
        self.pace.shown();
        Ok(())
    }

    fn draw_preset(&mut self, since_last: f32) -> Result<()> {
        if self.preset.is_none() {
            self.preset = Some(self.read_preset()?);
            self.preset_began = Instant::now();
        }
        let is_avs = matches!(self.preset, Some(Preset::Avs(_)));
        if self.sized.elapsed() >= SIZE_SETTLES || self.canvas_size == Size::default() {
            self.canvas_size = self.size;
        }
        let (width, height) = preset_size(self.canvas_size, is_avs);
        self.fit(width, height)?;
        let sound = &self.listener.heard.sound;
        match &mut self.preset {
            Some(Preset::Avs(avs)) => {
                let seconds = self.preset_began.elapsed().as_secs_f64();
                let drawn = avs.draw(sound, seconds, width as usize, height as usize);
                self.pixels.clear();
                if self.is_transparent {
                    self.pixels.extend(drawn.iter().map(|p| see_through(*p)));
                } else {
                    self.pixels.extend(drawn.iter().map(|p| p | 0xFF00_0000));
                }
                self.copy_pixels()
            }
            Some(Preset::Milk(milk)) => {
                let canvas = match &mut self.milk_canvas {
                    Some(canvas) => canvas,
                    none => none.insert(Canvas::new(&self.stage, width, height)?),
                };
                milk.draw(sound, since_last, &canvas.target, width, height)?;
                let page = back_buffer(&self.stage)?;
                let page = target_of(&self.stage.device, &page)?;
                canvas.finish.draw(
                    &self.stage.context,
                    &page,
                    (width, height),
                    self.is_transparent,
                );
                Ok(())
            }
            None => Ok(()),
        }
    }

    /// Without a file that can be read, it is the plain look of `MilkDrop`.
    fn read_preset(&self) -> Result<Preset> {
        let file = std::fs::read(&self.preset_file).unwrap_or_default();
        if let Some(avs) = Avs::read(&file) {
            return Ok(Preset::Avs(Box::new(avs)));
        }
        let preset = rise_milk::Preset::read(&String::from_utf8_lossy(&file));
        let mut milk = rise_milk::Renderer::new(&self.stage.device)?;
        milk.load(preset);
        Ok(Preset::Milk(Box::new(milk)))
    }

    /// Has a picture of this size on the page.
    fn fit(&mut self, width: u32, height: u32) -> Result<()> {
        if self.canvas == (width, height) {
            return Ok(());
        }
        self.milk_canvas = None;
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
        self.canvas = (width, height);
        self.place();
        Ok(())
    }

    /// Fills the page with the picture. What is of another shape is cut off at the sides.
    fn place(&self) {
        let (width, height) = (self.canvas.0 as f32, self.canvas.1 as f32);
        let (across, down) = (self.size.width / width, self.size.height / height);
        let is_stretched = self.effect == CUSTOM;
        let scale = if is_stretched {
            (across, down)
        } else {
            (across.max(down), across.max(down))
        };
        let place = DXGI_MATRIX_3X2_F {
            _11: scale.0,
            _22: scale.1,
            _31: (self.size.width - width * scale.0) / 2.0,
            _32: (self.size.height - height * scale.1) / 2.0,
            ..DXGI_MATRIX_3X2_F::default()
        };
        // SAFETY: the matrix lives through the call.
        let _ = unsafe { self.stage.chain.SetMatrixTransform(&place) };
    }

    fn copy_pixels(&self) -> Result<()> {
        let page = back_buffer(&self.stage)?;
        // SAFETY: there are as many pixels as the picture has, in rows without gaps.
        unsafe {
            self.stage.context.UpdateSubresource(
                &page,
                0,
                None,
                self.pixels.as_ptr().cast(),
                self.canvas.0 * 4,
                0,
            );
        }
        Ok(())
    }
}

/// How large a preset is drawn, for a page of this size.
fn preset_size(size: Size, is_avs: bool) -> (u32, u32) {
    let shape = (size.height / size.width).clamp(0.25, 2.0);
    let (width, height) = if is_avs {
        (AVS_WIDTH, AVS_WIDTH * shape)
    } else {
        let scale = size.scale.max(0.5);
        let (width, height) = (size.width * scale, size.height * scale);
        let less = (MILK_PIXELS / (width * height)).sqrt().min(1.0);
        (width * less, height * less)
    };
    // Whole blocks of pixels, which the graphics card copies faster.
    let whole = |length: f32| ((length / 8.0).round() as u32 * 8).max(64);
    (whole(width), whole(height))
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

impl Canvas {
    fn new(stage: &Stage, width: u32, height: u32) -> Result<Self> {
        let texture = finish::picture(&stage.device, width, height)?;
        Ok(Self {
            target: target_of(&stage.device, &texture)?,
            finish: Finish::new(&stage.device, &texture)?,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use windows::Win32::Graphics::Direct3D11::{
        D3D11_CPU_ACCESS_READ, D3D11_MAPPED_SUBRESOURCE, D3D11_MAP_READ, D3D11_TEXTURE2D_DESC,
        D3D11_USAGE_STAGING,
    };

    /// The pixels that the page has been given.
    fn on_page(stage: &Stage) -> Vec<u32> {
        let page = back_buffer(stage).expect("a page");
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
                .CreateTexture2D(&description, None, Some(&mut copy))
                .expect("a copy");
            let copy = copy.expect("a copy");
            stage.context.CopyResource(&copy, &page);
            stage
                .context
                .Map(&copy, 0, D3D11_MAP_READ, 0, Some(&mut mapped))
                .expect("its pixels");
            let row = mapped.RowPitch as usize / 4;
            let all: &[u32] =
                std::slice::from_raw_parts(mapped.pData.cast(), row * description.Height as usize);
            let pixels = all
                .chunks(row)
                .flat_map(|line| line[..description.Width as usize].to_vec())
                .collect();
            stage.context.Unmap(&copy, 0);
            pixels
        }
    }

    #[test]
    fn a_preset_reaches_the_page() {
        let surface = Surface::create(D3D_DRIVER_TYPE_WARP).expect("a surface");
        let file = std::env::temp_dir().join(format!("rise-visual-{}.milk", std::process::id()));
        std::fs::write(&file, "ob_size=0.1\nob_r=1\nob_a=1").expect("written");
        for is_transparent in [false, true] {
            let mut performer = Performer::new(surface.stage());
            performer.size = Size {
                width: 640.0,
                height: 400.0,
                scale: 1.0,
            };
            performer.change(Changes {
                effect: Some(CUSTOM.to_owned()),
                preset: Some(file.to_string_lossy().into_owned()),
                transparent_background: Some(is_transparent),
                ..Changes::default()
            });
            for _ in 0..30 {
                performer.draw_preset(1.0 / 60.0).expect("drawn");
            }
            let pixels = on_page(&performer.stage);
            let lit = pixels.iter().filter(|p| **p & 0xFF_FFFF != 0).count();
            let solid = pixels.iter().filter(|p| **p >> 24 == 0xFF).count();
            assert!(lit > 5000, "{lit} pixels are lit");
            assert_eq!(solid == pixels.len(), !is_transparent);
        }
        let _ = std::fs::remove_file(file);
    }

    #[test]
    fn presets_have_the_shape_of_the_page() {
        let size = |width, height, scale| Size {
            width,
            height,
            scale,
        };
        assert_eq!(preset_size(size(1600.0, 900.0, 1.0), true), (640, 360));
        assert_eq!(preset_size(size(800.0, 600.0, 1.0), false), (800, 600));
        assert_eq!(preset_size(size(1920.0, 1080.0, 2.0), false), (1280, 720));
        assert_eq!(preset_size(size(10.0, 10.0, 1.0), false), (64, 64));
    }
}
