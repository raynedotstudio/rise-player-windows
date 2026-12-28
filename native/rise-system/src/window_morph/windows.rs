//! The pictures as Windows shows them: in a window of their own, drawn by the graphics card.

use std::ffi::c_void;
use std::sync::mpsc::{channel, Receiver, RecvTimeoutError, Sender, TryRecvError};
use std::sync::Mutex;
use std::thread::{self, JoinHandle};
use std::time::{Duration, Instant};

use windows::core::{w, Interface, Result};
use windows::Foundation::Numerics::Matrix3x2;
use windows::Win32::Foundation::{
    BOOL, HANDLE, HMODULE, HWND, LPARAM, LRESULT, POINT, RECT, WPARAM,
};
use windows::Win32::Graphics::Direct3D::{D3D_DRIVER_TYPE_HARDWARE, D3D_DRIVER_TYPE_WARP};
use windows::Win32::Graphics::Direct3D11::{
    D3D11CreateDevice, ID3D11Device, ID3D11DeviceContext, ID3D11Texture2D, D3D11_BOX,
    D3D11_CREATE_DEVICE_BGRA_SUPPORT, D3D11_SDK_VERSION,
};
use windows::Win32::Graphics::DirectComposition::{
    DCompositionCreateDevice2, IDCompositionDesktopDevice, IDCompositionRectangleClip,
    IDCompositionTarget, IDCompositionVisual2, IDCompositionVisual3,
    DCOMPOSITION_BITMAP_INTERPOLATION_MODE_LINEAR, DCOMPOSITION_BORDER_MODE_SOFT,
};
use windows::Win32::Graphics::Dwm::{
    DwmFlush, DwmGetWindowAttribute, DwmSetWindowAttribute, DWMWA_CLOAK,
    DWMWA_EXTENDED_FRAME_BOUNDS, DWMWA_TRANSITIONS_FORCEDISABLED, DWMWINDOWATTRIBUTE,
};
use windows::Win32::Graphics::Dxgi::Common::{DXGI_ALPHA_MODE_IGNORE, DXGI_FORMAT_B8G8R8A8_UNORM};
use windows::Win32::Graphics::Dxgi::IDXGIDevice;
use windows::Win32::Graphics::Gdi::{
    ClientToScreen, CreateCompatibleDC, CreateDIBSection, DeleteDC, DeleteObject, SelectObject,
    BITMAPINFO, BITMAPINFOHEADER, DIB_RGB_COLORS, HBITMAP, HDC,
};
use windows::Win32::Storage::Xps::{PrintWindow, PRINT_WINDOW_FLAGS};
use windows::Win32::System::LibraryLoader::GetModuleHandleW;
use windows::Win32::UI::HiDpi::{
    GetDpiForWindow, SetThreadDpiAwarenessContext, DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2,
};
use windows::Win32::UI::WindowsAndMessaging::{
    CreateWindowExW, DefWindowProcW, DestroyWindow, DispatchMessageW, GetSystemMetrics,
    GetWindowRect, IsIconic, IsWindowVisible, IsZoomed, PeekMessageW, RegisterClassW, SetPropW,
    ShowWindow, MSG, PM_REMOVE, PW_RENDERFULLCONTENT, SM_CXVIRTUALSCREEN, SM_CYVIRTUALSCREEN,
    SM_XVIRTUALSCREEN, SM_YVIRTUALSCREEN, SW_SHOWNOACTIVATE, WNDCLASSW, WS_EX_NOACTIVATE,
    WS_EX_NOREDIRECTIONBITMAP, WS_EX_TOOLWINDOW, WS_EX_TOPMOST, WS_EX_TRANSPARENT, WS_POPUP,
};

use super::path::{eased, place, small_opacity, End, MOVE_MS};
use super::Area;

/// Windows 11 rounds the corners of a window by this much, at the usual scale.
const CORNER: f64 = 8.0;
/// How thick the line around a window can be, in pixels.
const BORDER: usize = 2;
/// Whatever goes wrong, the window is back by then.
const LONGEST_WAIT: Duration = Duration::from_millis(1500);

static RUNNING: Mutex<Option<Running>> = Mutex::new(None);

#[derive(Debug)]
struct Running {
    window: isize,
    orders: Sender<Order>,
    thread: JoinHandle<()>,
}

#[derive(Debug)]
enum Order {
    Before(Picture, End),
    Go(End),
    Arrive(Picture, End),
}

/// The window as it looks, without the invisible borders around it.
#[derive(Debug)]
struct Picture {
    pixels: Vec<u8>,
    width: u32,
    height: u32,
}

pub fn begin(window: isize, hero: Area) -> bool {
    finish();
    let hwnd = HWND(window as *mut c_void);
    // SAFETY: only asks about the window.
    if unsafe { !IsWindowVisible(hwnd).as_bool() || IsIconic(hwnd).as_bool() } {
        return false;
    }
    let (orders, received) = channel();
    let (ready, is_ready) = channel();
    let Ok(thread) = thread::Builder::new()
        .name("window morph".into())
        .spawn(move || {
            let shown = Stage::set(window, &received, &ready);
            if let Ok(mut stage) = shown {
                let _ = stage.play(&received);
            }
        })
    else {
        return false;
    };
    // The graphics card is made ready while this takes the picture.
    let sent = match (picture_of(hwnd), end_of(hwnd, hero)) {
        (Ok(picture), Ok(end)) => orders.send(Order::Before(picture, end)).is_ok(),
        _ => false,
    };
    if !sent || is_ready.recv_timeout(LONGEST_WAIT).is_err() {
        drop(orders);
        let _ = thread.join();
        return false;
    }
    if let Ok(mut running) = RUNNING.lock() {
        *running = Some(Running {
            window,
            orders,
            thread,
        });
    }
    true
}

pub fn go(hero: Area) {
    send(|window| end_of(window, hero).map(Order::Go));
}

pub fn arrive(hero: Area) {
    send(|window| Ok(Order::Arrive(picture_of(window)?, end_of(window, hero)?)));
}

pub fn finish() {
    let running = RUNNING.lock().ok().and_then(|mut running| running.take());
    if let Some(running) = running {
        // The thread stops once there is nobody to give it orders.
        drop(running.orders);
        let _ = running.thread.join();
    }
}

fn send(order: impl FnOnce(HWND) -> Result<Order>) {
    let Ok(running) = RUNNING.lock() else { return };
    let Some(running) = running.as_ref() else {
        return;
    };
    if let Ok(order) = order(HWND(running.window as *mut c_void)) {
        // It may be done already.
        let _ = running.orders.send(order);
    }
}

fn frame_of(window: HWND) -> Result<RECT> {
    let mut frame = RECT::default();
    // SAFETY: the area is as large as is said.
    unsafe {
        DwmGetWindowAttribute(
            window,
            DWMWA_EXTENDED_FRAME_BOUNDS,
            std::ptr::from_mut(&mut frame).cast(),
            size_of::<RECT>() as u32,
        )?;
    }
    Ok(frame)
}

fn end_of(window: HWND, hero: Area) -> Result<End> {
    let frame = frame_of(window)?;
    let mut content = POINT::default();
    // SAFETY: only asks about the window.
    let (is_maximised, dpi) = unsafe {
        let _ = ClientToScreen(window, &mut content);
        (IsZoomed(window).as_bool(), GetDpiForWindow(window))
    };
    Ok(End {
        window: Area {
            x: f64::from(frame.left),
            y: f64::from(frame.top),
            width: f64::from(frame.right - frame.left),
            height: f64::from(frame.bottom - frame.top),
        },
        hero: hero.moved(f64::from(content.x), f64::from(content.y)),
        corner: if is_maximised {
            0.0
        } else {
            CORNER * f64::from(dpi) / 96.0
        },
    })
}

/// A bitmap in memory to draw on.
struct Canvas {
    context: HDC,
    bitmap: HBITMAP,
    pixels: *const u8,
}

impl Canvas {
    fn new(width: i32, height: i32) -> Result<Self> {
        let info = BITMAPINFO {
            bmiHeader: BITMAPINFOHEADER {
                biSize: size_of::<BITMAPINFOHEADER>() as u32,
                biWidth: width,
                // The first row is the top one.
                biHeight: -height,
                biPlanes: 1,
                biBitCount: 32,
                ..Default::default()
            },
            ..Default::default()
        };
        let mut pixels = std::ptr::null_mut();
        // SAFETY: the bitmap is freed with the canvas, and its pixels are not used after that.
        unsafe {
            let context = CreateCompatibleDC(None);
            let bitmap = CreateDIBSection(
                context,
                &info,
                DIB_RGB_COLORS,
                &mut pixels,
                HANDLE::default(),
                0,
            );
            let bitmap = match bitmap {
                Ok(bitmap) => bitmap,
                Err(error) => {
                    let _ = DeleteDC(context);
                    return Err(error);
                }
            };
            SelectObject(context, bitmap);
            Ok(Self {
                context,
                bitmap,
                pixels: pixels.cast_const().cast(),
            })
        }
    }
}

impl Drop for Canvas {
    fn drop(&mut self) {
        // SAFETY: both are this canvas's own.
        unsafe {
            let _ = DeleteDC(self.context);
            let _ = DeleteObject(self.bitmap);
        }
    }
}

/// Has to run on the window's own thread, which Windows may ask to draw.
fn picture_of(window: HWND) -> Result<Picture> {
    let frame = frame_of(window)?;
    let mut all = RECT::default();
    // SAFETY: only asks about the window.
    unsafe { GetWindowRect(window, &mut all)? };
    let (all_width, all_height) = (all.right - all.left, all.bottom - all.top);
    let canvas = Canvas::new(all_width, all_height)?;
    // SAFETY: the canvas is as large as the window.
    unsafe {
        PrintWindow(
            window,
            canvas.context,
            PRINT_WINDOW_FLAGS(PW_RENDERFULLCONTENT),
        )
    }
    .ok()?;

    let left = (frame.left - all.left).clamp(0, all_width) as usize;
    let top = (frame.top - all.top).clamp(0, all_height) as usize;
    let width = (frame.right - frame.left).clamp(1, all_width - left as i32) as usize;
    let height = (frame.bottom - frame.top).clamp(1, all_height - top as i32) as usize;
    let mut pixels = Vec::with_capacity(width * height * 4);
    for row in top..top + height {
        // SAFETY: the row lies within the bitmap.
        pixels.extend_from_slice(unsafe {
            std::slice::from_raw_parts(
                canvas.pixels.add((row * all_width as usize + left) * 4),
                width * 4,
            )
        });
    }
    // SAFETY: only asks about the window.
    if !unsafe { IsZoomed(window).as_bool() } {
        without_border(&mut pixels, width, height);
    }
    Ok(Picture {
        pixels,
        width: width as u32,
        height: height as u32,
    })
}

/// The line that Windows draws around a window would lie across the picture of a larger one. The
/// pixels next to it take its place.
fn without_border(pixels: &mut [u8], width: usize, height: usize) {
    if width <= 2 * BORDER || height <= 2 * BORDER {
        return;
    }
    let row = width * 4;
    for line in pixels.chunks_exact_mut(row) {
        let (left, right) = (BORDER * 4, row - BORDER * 4);
        for at in (0..BORDER * 4).step_by(4) {
            line.copy_within(left..left + 4, at);
            line.copy_within(right - 4..right, right + at);
        }
    }
    for at in 0..BORDER {
        pixels.copy_within(BORDER * row..(BORDER + 1) * row, at * row);
        let last = height - BORDER;
        pixels.copy_within((last - 1) * row..last * row, (last + at) * row);
    }
}

fn set_flag(window: isize, flag: DWMWINDOWATTRIBUTE, on: bool) {
    let value = BOOL::from(on);
    // SAFETY: the value is as large as is said. A window that is gone is an error, which is fine.
    unsafe {
        let _ = DwmSetWindowAttribute(
            HWND(window as *mut c_void),
            flag,
            std::ptr::from_ref(&value).cast(),
            size_of::<BOOL>() as u32,
        );
    }
}

unsafe extern "system" fn on_message(window: HWND, message: u32, w: WPARAM, l: LPARAM) -> LRESULT {
    // SAFETY: passes on what Windows gave.
    unsafe { DefWindowProcW(window, message, w, l) }
}

/// The window with the pictures, over the whole desktop. Only the pictures in it can be seen.
struct Stage {
    /// The app's window.
    window: isize,
    screen: HWND,
    origin: (f64, f64),
    device: IDCompositionDesktopDevice,
    context: ID3D11DeviceContext,
    clip: IDCompositionRectangleClip,
    root: IDCompositionVisual2,
    before: IDCompositionVisual3,
    after: IDCompositionVisual3,
    start: End,
    // Kept for as long as the pictures are shown.
    _target: IDCompositionTarget,
}

impl Stage {
    fn set(window: isize, orders: &Receiver<Order>, ready: &Sender<()>) -> Result<Self> {
        // SAFETY: everything made here belongs to this thread, and lives in the stage.
        unsafe {
            SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
            let (graphics, context) = graphics()?;
            let device: IDCompositionDesktopDevice =
                DCompositionCreateDevice2(&graphics.cast::<IDXGIDevice>()?)?;
            let (screen, origin) = screen()?;
            let made = Self::build(window, screen, origin, device, context, orders);
            match made {
                Ok(stage) => {
                    let _ = ready.send(());
                    Ok(stage)
                }
                Err(error) => {
                    let _ = DestroyWindow(screen);
                    Err(error)
                }
            }
        }
    }

    unsafe fn build(
        window: isize,
        screen: HWND,
        origin: (f64, f64),
        device: IDCompositionDesktopDevice,
        context: ID3D11DeviceContext,
        orders: &Receiver<Order>,
    ) -> Result<Self> {
        // SAFETY: as for `set`.
        unsafe {
            let target = device.CreateTargetForHwnd(screen, true)?;
            let root = device.CreateVisual()?;
            root.SetBorderMode(DCOMPOSITION_BORDER_MODE_SOFT)?;
            root.SetBitmapInterpolationMode(DCOMPOSITION_BITMAP_INTERPOLATION_MODE_LINEAR)?;
            let clip = device.CreateRectangleClip()?;
            root.SetClip(&clip)?;
            let before: IDCompositionVisual3 = device.CreateVisual()?.cast()?;
            let after: IDCompositionVisual3 = device.CreateVisual()?.cast()?;
            root.AddVisual(&before, true, None)?;
            target.SetRoot(&root)?;

            let Ok(Order::Before(picture, start)) = orders.recv_timeout(LONGEST_WAIT) else {
                return Err(windows::Win32::Foundation::E_ABORT.into());
            };
            let stage = Self {
                window,
                screen,
                origin,
                device,
                context,
                clip,
                root,
                before,
                after,
                start,
                _target: target,
            };
            // Until the way is known it lies where the window is.
            stage.show(&stage.before, &picture)?;
            stage.lay(&stage.before, &start, start.hero)?;
            stage.cut(start.window, start.corner)?;
            let _ = ShowWindow(screen, SW_SHOWNOACTIVATE);
            stage.device.Commit()?;
            stage.device.WaitForCommitCompletion()?;
            let _ = DwmFlush();
            set_flag(window, DWMWA_TRANSITIONS_FORCEDISABLED, true);
            set_flag(window, DWMWA_CLOAK, true);
            Ok(stage)
        }
    }

    fn play(&mut self, orders: &Receiver<Order>) -> Result<()> {
        let Ok(Order::Go(mut end)) = orders.recv_timeout(LONGEST_WAIT) else {
            return Ok(());
        };
        let shrinks = end.window.size() < self.start.window.size();
        let deadline = Instant::now() + LONGEST_WAIT;
        // The full window can only be shown once there is a picture of it.
        let mut began = shrinks.then(Instant::now);
        let mut arrived: Option<Instant> = None;
        loop {
            match if began.is_some() {
                orders.try_recv()
            } else {
                orders
                    .recv_timeout(LONGEST_WAIT)
                    .map_err(|error| match error {
                        RecvTimeoutError::Timeout | RecvTimeoutError::Disconnected => {
                            TryRecvError::Disconnected
                        }
                    })
            } {
                Ok(Order::Arrive(picture, place)) => {
                    end = place;
                    self.show(&self.after, &picture)?;
                    // The small window's picture lies on the full one's.
                    // SAFETY: both visuals belong to the root.
                    unsafe { self.root.AddVisual(&self.after, shrinks, &self.before)? };
                    let now = Instant::now();
                    arrived = Some(now);
                    began.get_or_insert(now);
                }
                Ok(_) | Err(TryRecvError::Empty) => {}
                Err(TryRecvError::Disconnected) => return Ok(()),
            }
            let Some(began) = began else { continue };
            let since = |then: Instant| then.elapsed().as_secs_f64() * 1000.0;
            let ms = since(began);
            let part = eased(ms);
            let hero = self.start.hero.towards(end.hero, part);
            self.lay(&self.before, &self.start, hero)?;
            self.lay(&self.after, &end, hero)?;
            self.cut(
                self.start.window.towards(end.window, part),
                self.start.corner + (end.corner - self.start.corner) * part,
            )?;
            let opacity = small_opacity(arrived.map_or(0.0, since), shrinks) as f32;
            let small = if shrinks { &self.after } else { &self.before };
            // SAFETY: the visual is this thread's own. Then waits for the screen's next picture.
            unsafe {
                small.SetOpacity2(opacity)?;
                self.device.Commit()?;
                DwmFlush()?;
            }
            pump();
            let is_there = arrived.is_some_and(|then| since(then) >= MOVE_MS);
            if ms >= MOVE_MS && (is_there || shrinks && opacity >= 1.0) || Instant::now() > deadline
            {
                return Ok(());
            }
        }
    }

    /// Gives a visual its picture.
    fn show(&self, visual: &IDCompositionVisual3, picture: &Picture) -> Result<()> {
        // SAFETY: the pixels are as many as the size says, and the surface is as large.
        unsafe {
            let surface = self.device.CreateSurface(
                picture.width,
                picture.height,
                DXGI_FORMAT_B8G8R8A8_UNORM,
                DXGI_ALPHA_MODE_IGNORE,
            )?;
            let mut at = POINT::default();
            let texture: ID3D11Texture2D = surface.BeginDraw(None, &mut at)?;
            let (left, top) = (at.x as u32, at.y as u32);
            let area = D3D11_BOX {
                left,
                top,
                front: 0,
                right: left + picture.width,
                bottom: top + picture.height,
                back: 1,
            };
            self.context.UpdateSubresource(
                &texture,
                0,
                Some(&area),
                picture.pixels.as_ptr().cast(),
                picture.width * 4,
                0,
            );
            surface.EndDraw()?;
            visual.SetContent(&surface)
        }
    }

    /// Lays a picture so that its hero is where the hero is now.
    fn lay(&self, visual: &IDCompositionVisual3, end: &End, hero: Area) -> Result<()> {
        let placed = place(end, hero);
        let matrix = Matrix3x2 {
            M11: placed.scale_x as f32,
            M12: 0.0,
            M21: 0.0,
            M22: placed.scale_y as f32,
            M31: (placed.x - self.origin.0) as f32,
            M32: (placed.y - self.origin.1) as f32,
        };
        // SAFETY: the matrix is only read during the call.
        unsafe { visual.SetTransform2(&matrix) }
    }

    /// Cuts off whatever lies outside the window as it is now.
    fn cut(&self, window: Area, corner: f64) -> Result<()> {
        let (left, top) = (window.x - self.origin.0, window.y - self.origin.1);
        let corner = corner as f32;
        // SAFETY: the clip is this thread's own.
        unsafe {
            self.clip.SetLeft2(left as f32)?;
            self.clip.SetTop2(top as f32)?;
            self.clip.SetRight2((left + window.width) as f32)?;
            self.clip.SetBottom2((top + window.height) as f32)?;
            self.clip.SetTopLeftRadiusX2(corner)?;
            self.clip.SetTopLeftRadiusY2(corner)?;
            self.clip.SetTopRightRadiusX2(corner)?;
            self.clip.SetTopRightRadiusY2(corner)?;
            self.clip.SetBottomLeftRadiusX2(corner)?;
            self.clip.SetBottomLeftRadiusY2(corner)?;
            self.clip.SetBottomRightRadiusX2(corner)?;
            self.clip.SetBottomRightRadiusY2(corner)
        }
    }
}

impl Drop for Stage {
    fn drop(&mut self) {
        // The window comes back under the pictures, which go once it is on the screen.
        set_flag(self.window, DWMWA_CLOAK, false);
        // SAFETY: the window with the pictures is this thread's own.
        unsafe {
            let _ = DwmFlush();
            let _ = DwmFlush();
            let _ = DestroyWindow(self.screen);
        }
        set_flag(self.window, DWMWA_TRANSITIONS_FORCEDISABLED, false);
    }
}

fn graphics() -> Result<(ID3D11Device, ID3D11DeviceContext)> {
    let mut result = Err(windows::Win32::Foundation::E_FAIL.into());
    for kind in [D3D_DRIVER_TYPE_HARDWARE, D3D_DRIVER_TYPE_WARP] {
        let (mut device, mut context) = (None, None);
        // SAFETY: both are filled in if the call succeeds.
        let made = unsafe {
            D3D11CreateDevice(
                None,
                kind,
                HMODULE::default(),
                D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                None,
                D3D11_SDK_VERSION,
                Some(&mut device),
                None,
                Some(&mut context),
            )
        };
        match (made, device, context) {
            (Ok(()), Some(device), Some(context)) => return Ok((device, context)),
            (Err(error), ..) => result = Err(error),
            _ => {}
        }
    }
    result
}

/// Makes the window for the pictures, and gives where its top left corner is.
fn screen() -> Result<(HWND, (f64, f64))> {
    // SAFETY: the class and its procedure live as long as the program.
    unsafe {
        let module = GetModuleHandleW(None)?;
        let class = WNDCLASSW {
            lpfnWndProc: Some(on_message),
            hInstance: module.into(),
            lpszClassName: w!("RiseWindowMorph"),
            ..Default::default()
        };
        // Fails from the second time on, as it is there already.
        RegisterClassW(&class);
        let (x, y) = (
            GetSystemMetrics(SM_XVIRTUALSCREEN),
            GetSystemMetrics(SM_YVIRTUALSCREEN),
        );
        let window = CreateWindowExW(
            WS_EX_NOREDIRECTIONBITMAP
                | WS_EX_TOPMOST
                | WS_EX_TOOLWINDOW
                | WS_EX_NOACTIVATE
                | WS_EX_TRANSPARENT,
            w!("RiseWindowMorph"),
            w!(""),
            WS_POPUP,
            x,
            y,
            GetSystemMetrics(SM_CXVIRTUALSCREEN),
            GetSystemMetrics(SM_CYVIRTUALSCREEN),
            None,
            None,
            module,
            None,
        )?;
        // Otherwise the taskbar makes way for it, as for anything that fills the screen.
        let _ = SetPropW(window, w!("NonRudeHWND"), HANDLE(1 as *mut c_void));
        Ok((window, (f64::from(x), f64::from(y))))
    }
}

fn pump() {
    let mut message = MSG::default();
    // SAFETY: handles the messages of this thread's own window.
    unsafe {
        while PeekMessageW(&mut message, None, 0, 0, PM_REMOVE).as_bool() {
            DispatchMessageW(&message);
        }
    }
}
