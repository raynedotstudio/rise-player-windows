use std::cell::RefCell;
use std::collections::HashMap;
use std::rc::Rc;

use windows::core::{w, Result};
use windows::Win32::Foundation::{COLORREF, HWND, LPARAM, LRESULT, RECT, WPARAM};
use windows::Win32::Graphics::Gdi::{
    CreateBitmap, CreateCompatibleDC, CreateDIBSection, CreateFontW, DeleteDC, DeleteObject,
    DrawTextW, SelectObject, SetBkMode, SetTextColor, BITMAPINFO, BITMAPINFOHEADER, BI_RGB,
    DIB_RGB_COLORS, DT_CENTER, DT_SINGLELINE, DT_VCENTER, HBITMAP, HGDIOBJ, TRANSPARENT,
};
use windows::Win32::System::Com::{CoCreateInstance, CLSCTX_INPROC_SERVER};
use windows::Win32::System::Registry::{RegGetValueW, HKEY_CURRENT_USER, RRF_RT_REG_DWORD};
use windows::Win32::UI::Shell::{
    DefSubclassProc, ITaskbarList3, RemoveWindowSubclass, SetWindowSubclass, TaskbarList,
    THBF_ENABLED, THBF_HIDDEN, THB_FLAGS, THB_ICON, THB_TOOLTIP, THUMBBUTTON,
};
use windows::Win32::UI::WindowsAndMessaging::{
    CreateIconIndirect, DestroyIcon, HICON, ICONINFO, WM_COMMAND,
};

use super::{buttons, command_of, Labels, Playing};
use crate::keys::Command;

const CLICKED: usize = 0x1800;
const SUBCLASS: usize = 0x5249_5345;
const ICON: i32 = 32;
const BLACK: u32 = 0;
const WHITE: u32 = 0x00FF_FFFF;

/// The buttons of a window.
struct Toolbar {
    window: HWND,
    taskbar: ITaskbarList3,
    labels: Labels,
    pressed: Rc<dyn Fn(Command)>,
    /// None before the buttons are there.
    shown: Option<Playing>,
    icons: HashMap<(char, u32), HICON>,
}

thread_local! {
    /// By window. Each is only used on the thread of its own.
    static TOOLBARS: RefCell<HashMap<isize, Toolbar>> = RefCell::default();
}

fn handle(window: isize) -> HWND {
    HWND(window as *mut _)
}

pub(super) fn open(window: isize, labels: Labels, pressed: Box<dyn Fn(Command)>) -> Result<()> {
    close(window);
    // SAFETY: plain calls. The function is there as long as the program, and is taken off the window
    // before its toolbar goes.
    let taskbar = unsafe {
        let taskbar: ITaskbarList3 = CoCreateInstance(&TaskbarList, None, CLSCTX_INPROC_SERVER)?;
        taskbar.HrInit()?;
        SetWindowSubclass(handle(window), Some(on_message), SUBCLASS, 0).ok()?;
        taskbar
    };
    let toolbar = Toolbar {
        window: handle(window),
        taskbar,
        labels,
        pressed: pressed.into(),
        shown: None,
        icons: HashMap::new(),
    };
    TOOLBARS.with_borrow_mut(|all| all.insert(window, toolbar));
    Ok(())
}

pub(super) fn show(window: isize, playing: Playing) {
    TOOLBARS.with_borrow_mut(|all| {
        if let Some(toolbar) = all.get_mut(&window) {
            toolbar.show(playing);
        }
    });
}

pub(super) fn close(window: isize) {
    // Dropped after the borrow, as letting go of a window's things can bring it messages.
    drop(TOOLBARS.with_borrow_mut(|all| all.remove(&window)));
}

impl Toolbar {
    fn show(&mut self, playing: Playing) {
        if self.shown == Some(playing) || self.shown.is_none() && !playing.has_media {
            return;
        }
        let colour = if is_taskbar_light() { BLACK } else { WHITE };
        let labels = self.labels.clone();
        let all = buttons(&labels, playing.is_playing).map(|button| {
            let icons = &mut self.icons;
            let icon = icons
                .entry((button.symbol, colour))
                .or_insert_with(|| draw(button.symbol, colour).unwrap_or_default());
            let mut native = THUMBBUTTON {
                dwMask: THB_ICON | THB_TOOLTIP | THB_FLAGS,
                iId: button.id,
                hIcon: *icon,
                dwFlags: if playing.has_media {
                    THBF_ENABLED
                } else {
                    THBF_HIDDEN
                },
                ..THUMBBUTTON::default()
            };
            // The last one stays 0, which ends the text.
            let room = native.szTip.len() - 1;
            let label = button.label.encode_utf16().take(room);
            native
                .szTip
                .iter_mut()
                .zip(label)
                .for_each(|(to, from)| *to = from);
            native
        });
        // Without them the app is no worse off, so a failure is not told.
        // SAFETY: the buttons live through the calls.
        let _ = unsafe {
            if self.shown.is_none() {
                self.taskbar.ThumbBarAddButtons(self.window, &all)
            } else {
                self.taskbar.ThumbBarUpdateButtons(self.window, &all)
            }
        };
        self.shown = Some(playing);
    }
}

impl Drop for Toolbar {
    fn drop(&mut self) {
        // SAFETY: it was put on this window by `open`, and the icons are this toolbar's own.
        unsafe {
            let _ = RemoveWindowSubclass(self.window, Some(on_message), SUBCLASS);
            for icon in self.icons.values() {
                let _ = DestroyIcon(*icon);
            }
        }
    }
}

unsafe extern "system" fn on_message(
    window: HWND,
    message: u32,
    w: WPARAM,
    l: LPARAM,
    _: usize,
    _: usize,
) -> LRESULT {
    if message == WM_COMMAND && (w.0 >> 16) & 0xFFFF == CLICKED {
        press(window.0 as isize, (w.0 & 0xFFFF) as u32);
        return LRESULT(0);
    }
    // SAFETY: what came is passed on.
    unsafe { DefSubclassProc(window, message, w, l) }
}

fn press(window: isize, id: u32) {
    // Told after the borrow, as the app may show something else right away.
    let asked = TOOLBARS.with_borrow(|all| {
        let toolbar = all.get(&window)?;
        let is_playing = toolbar.shown.is_some_and(|shown| shown.is_playing);
        Some((command_of(id, is_playing)?, Rc::clone(&toolbar.pressed)))
    });
    if let Some((command, pressed)) = asked {
        pressed(command);
    }
}

fn is_taskbar_light() -> bool {
    let (mut value, mut size) = (0u32, 4u32);
    // SAFETY: there is room for the value, whose kind is asked for.
    let read = unsafe {
        RegGetValueW(
            HKEY_CURRENT_USER,
            w!(r"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"),
            w!("SystemUsesLightTheme"),
            RRF_RT_REG_DWORD,
            None,
            Some((&raw mut value).cast()),
            Some(&mut size),
        )
    };
    read.is_ok() && value != 0
}

/// A symbol in one colour, with nothing behind it.
fn draw(symbol: char, colour: u32) -> Result<HICON> {
    let info = BITMAPINFO {
        bmiHeader: BITMAPINFOHEADER {
            biSize: std::mem::size_of::<BITMAPINFOHEADER>() as u32,
            biWidth: ICON,
            // From the top down.
            biHeight: -ICON,
            biPlanes: 1,
            biBitCount: 32,
            biCompression: BI_RGB.0,
            ..BITMAPINFOHEADER::default()
        },
        ..BITMAPINFO::default()
    };
    let mut bits = std::ptr::null_mut();
    // SAFETY: what is made is let go of again, in the other order. The picture has room for as many
    // pixels as are read and written, and Windows is done drawing once its text was measured by
    // `DrawTextW`, which goes straight to memory for a picture like this.
    unsafe {
        let canvas = CreateCompatibleDC(None);
        let picture = match CreateDIBSection(canvas, &info, DIB_RGB_COLORS, &mut bits, None, 0) {
            Ok(picture) => picture,
            Err(error) => {
                let _ = DeleteDC(canvas);
                return Err(error);
            }
        };
        let before = SelectObject(canvas, picture);
        write_symbol(canvas, symbol);
        let pixels = std::slice::from_raw_parts_mut(bits.cast::<u32>(), (ICON * ICON) as usize);
        // It was written in white on black, so how light a pixel is says how much of it is covered.
        for pixel in pixels {
            let [blue, green, red, _] = pixel.to_le_bytes();
            *pixel = u32::from(blue.max(green).max(red)) << 24 | colour;
        }
        let icon = icon_of(picture);
        SelectObject(canvas, before);
        let _ = DeleteObject(picture);
        let _ = DeleteDC(canvas);
        icon
    }
}

/// # Safety
/// A picture is on the canvas.
unsafe fn write_symbol(canvas: windows::Win32::Graphics::Gdi::HDC, symbol: char) {
    const NORMAL: i32 = 400;
    const DEFAULT_CHARSET: u32 = 1;
    const CLEARTYPE_QUALITY: u32 = 5;
    let mut area = RECT {
        right: ICON,
        bottom: ICON,
        ..RECT::default()
    };
    let mut text = [0; 2];
    let text = symbol.encode_utf16(&mut text);
    // SAFETY: the caller has a canvas, and the font is let go of after it was taken off that.
    unsafe {
        let font = CreateFontW(
            -26,
            0,
            0,
            0,
            NORMAL,
            0,
            0,
            0,
            DEFAULT_CHARSET,
            0,
            0,
            CLEARTYPE_QUALITY,
            0,
            w!("Segoe Fluent Icons"),
        );
        let before = SelectObject(canvas, font);
        SetBkMode(canvas, TRANSPARENT);
        SetTextColor(canvas, COLORREF(WHITE));
        DrawTextW(
            canvas,
            text,
            &mut area,
            DT_CENTER | DT_VCENTER | DT_SINGLELINE,
        );
        SelectObject(canvas, before);
        let _ = DeleteObject(font);
    }
}

fn icon_of(picture: HBITMAP) -> Result<HICON> {
    // SAFETY: the icon has copies of its own of both pictures.
    unsafe {
        let mask = CreateBitmap(ICON, ICON, 1, 1, None);
        let icon = CreateIconIndirect(&ICONINFO {
            fIcon: true.into(),
            hbmMask: mask,
            hbmColor: picture,
            ..ICONINFO::default()
        });
        let _ = DeleteObject(HGDIOBJ::from(mask));
        icon
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::cell::Cell;
    use windows::Win32::UI::WindowsAndMessaging::{
        CreateWindowExW, DestroyWindow, SendMessageW, WINDOW_EX_STYLE, WS_OVERLAPPEDWINDOW,
    };

    #[test]
    fn a_symbol_becomes_an_icon() {
        let icon = draw('\u{E768}', WHITE).expect("an icon");
        assert!(!icon.is_invalid());
        // SAFETY: it was made here.
        unsafe { DestroyIcon(icon) }.expect("it is gone");
    }

    #[test]
    fn a_press_is_told() {
        // SAFETY: a window of a kind that Windows has, which is never shown.
        let window = unsafe {
            windows::Win32::System::Com::CoInitializeEx(
                None,
                windows::Win32::System::Com::COINIT_APARTMENTTHREADED,
            )
            .ok()
            .expect("COM");
            CreateWindowExW(
                WINDOW_EX_STYLE::default(),
                w!("STATIC"),
                windows::core::PCWSTR::null(),
                WS_OVERLAPPEDWINDOW,
                0,
                0,
                10,
                10,
                None,
                None,
                None,
                None,
            )
        }
        .expect("a window");
        let number = window.0 as isize;
        let told = Rc::new(Cell::new(None));
        let telling = Rc::clone(&told);
        let pressed = Box::new(move |command| telling.set(Some(command)));
        open(number, Labels::default(), pressed).expect("buttons");
        let playing = |is_playing| Playing {
            is_playing,
            has_media: true,
        };
        let press = |id: usize| {
            // SAFETY: the message carries no more than numbers.
            unsafe { SendMessageW(window, WM_COMMAND, WPARAM(CLICKED << 16 | id), LPARAM(0)) };
            told.take()
        };
        show(number, playing(true));
        assert_eq!(press(2), Some(Command::Pause));
        show(number, playing(false));
        assert_eq!(press(2), Some(Command::Play));
        assert_eq!(press(3), Some(Command::Next));
        close(number);
        assert_eq!(press(1), None);
        // SAFETY: it was made here.
        unsafe { DestroyWindow(window) }.expect("it is gone");
    }
}
