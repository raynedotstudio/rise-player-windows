//! The stills Windows makes of videos, which it keeps for the file manager.

use std::path::Path;

use rise_core::pictures::jpeg;
use rise_core::streaming::client::NoStill;
use windows::core::{HRESULT, HSTRING};
use windows::Win32::Foundation::SIZE;
use windows::Win32::Graphics::Gdi::{
    DeleteObject, GetDC, GetDIBits, GetObjectW, ReleaseDC, BITMAP, BITMAPINFO, BITMAPINFOHEADER,
    BI_RGB, DIB_RGB_COLORS, HBITMAP,
};
use windows::Win32::System::Com::{CoInitializeEx, CoUninitialize, COINIT_APARTMENTTHREADED};
use windows::Win32::UI::HiDpi::GetDpiForSystem;
use windows::Win32::UI::Shell::{
    IShellItemImageFactory, SHCreateItemFromParsingName, SIIGBF_THUMBNAILONLY,
};

/// The longer side, on a screen of the usual density.
const LENGTH: u32 = 256;
const USUAL_DPI: u32 = 96;

const E_PENDING: HRESULT = HRESULT(0x8000_000A_u32 as i32);
/// `WTS_E_EXTRACTIONTIMEDOUT`, `WTS_E_SURROGATEUNAVAILABLE` and `WTS_E_EXTRACTIONPENDING`
const NOT_YET: [u32; 3] = [0x8004_B201, 0x8004_B202, 0x8004_B205];

/// A still of a video, as the content of a JPEG file. Blocks while it is made.
pub fn of(video: &Path) -> Result<Vec<u8>, NoStill> {
    let _com = Com::start();
    let bitmap = bitmap_of(video).map_err(|error| reason(error.code()))?;
    let (pixels, width, height) = bitmap.pixels().ok_or(NoStill::Never)?;
    jpeg(&pixels, width, height).ok_or(NoStill::Never)
}

fn reason(code: HRESULT) -> NoStill {
    if code == E_PENDING || NOT_YET.contains(&(code.0 as u32)) {
        NoStill::NotYet
    } else {
        NoStill::Never
    }
}

fn bitmap_of(video: &Path) -> windows::core::Result<Bitmap> {
    let name = HSTRING::from(video.as_os_str());
    // SAFETY: the name outlives the call, and the size is passed by value. The bitmap is ours.
    unsafe {
        let item: IShellItemImageFactory = SHCreateItemFromParsingName(&name, None)?;
        let length = (LENGTH * GetDpiForSystem() / USUAL_DPI) as i32;
        let size = SIZE {
            cx: length,
            cy: length,
        };
        item.GetImage(size, SIIGBF_THUMBNAILONLY).map(Bitmap)
    }
}

struct Bitmap(HBITMAP);

impl Bitmap {
    /// Rows from the top down of `0xAARRGGBB`, and the width and height.
    fn pixels(&self) -> Option<(Vec<u32>, u32, u32)> {
        let mut about = BITMAP::default();
        let length = std::mem::size_of::<BITMAP>() as i32;
        // SAFETY: the bitmap is there, and there is room for what is told about it.
        let told = unsafe { GetObjectW(self.0, length, Some((&raw mut about).cast())) };
        let (width, height) = (about.bmWidth, about.bmHeight.abs());
        if told == 0 || width <= 0 || height == 0 {
            return None;
        }
        let mut info = BITMAPINFO {
            bmiHeader: BITMAPINFOHEADER {
                biSize: std::mem::size_of::<BITMAPINFOHEADER>() as u32,
                biWidth: width,
                // From the top down.
                biHeight: -height,
                biPlanes: 1,
                biBitCount: 32,
                biCompression: BI_RGB.0,
                ..Default::default()
            },
            ..Default::default()
        };
        let mut pixels = vec![0_u32; width as usize * height as usize];
        // SAFETY: there is room for as many rows of 32 bits a pixel as are asked for.
        let rows = unsafe {
            let screen = GetDC(None);
            let place = Some(pixels.as_mut_ptr().cast());
            let rows = GetDIBits(
                screen,
                self.0,
                0,
                height as u32,
                place,
                &mut info,
                DIB_RGB_COLORS,
            );
            ReleaseDC(None, screen);
            rows
        };
        (rows == height).then_some((pixels, width as u32, height as u32))
    }
}

impl Drop for Bitmap {
    fn drop(&mut self) {
        // SAFETY: it is ours, and deleted once.
        let _ = unsafe { DeleteObject(self.0) };
    }
}

/// COM on this thread, for as long as this is there.
struct Com(bool);

impl Com {
    fn start() -> Self {
        // SAFETY: it is ended on this same thread, if it was started.
        Self(unsafe { CoInitializeEx(None, COINIT_APARTMENTTHREADED) }.is_ok())
    }
}

impl Drop for Com {
    fn drop(&mut self) {
        if self.0 {
            // SAFETY: it was started on this thread.
            unsafe { CoUninitialize() };
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn what_is_no_video_has_none() {
        let file = std::env::temp_dir().join(format!("rise-still-{}.xyz", std::process::id()));
        assert_eq!(of(&file), Err(NoStill::Never));
        std::fs::write(&file, b"text").expect("write");
        assert_eq!(of(&file), Err(NoStill::Never));
        let _ = std::fs::remove_file(&file);
        assert_eq!(reason(E_PENDING), NoStill::NotYet);
        assert_eq!(reason(HRESULT(0x8004_B205_u32 as i32)), NoStill::NotYet);
    }
}
