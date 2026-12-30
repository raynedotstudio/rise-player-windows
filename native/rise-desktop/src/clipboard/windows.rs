use std::io;
use std::time::Duration;

use png::{ColorType, Transformations};
use windows::core::w;
use windows::Win32::Foundation::{GlobalFree, HANDLE, HWND};
use windows::Win32::System::DataExchange::{
    CloseClipboard, EmptyClipboard, OpenClipboard, RegisterClipboardFormatW, SetClipboardData,
};
use windows::Win32::System::Memory::{GlobalAlloc, GlobalLock, GlobalUnlock, GMEM_MOVEABLE};
use windows::Win32::System::Ole::{CF_DIB, CF_UNICODETEXT};
use windows::Win32::UI::WindowsAndMessaging::{
    CreateWindowExW, DestroyWindow, HWND_MESSAGE, WINDOW_EX_STYLE, WINDOW_STYLE,
};

/// Another program may have it open for a moment.
const TRIES: u32 = 10;
const BETWEEN_TRIES: Duration = Duration::from_millis(20);

pub fn copy_text(text: &str) -> io::Result<()> {
    let units: Vec<u8> = text
        .encode_utf16()
        .chain([0])
        .flat_map(u16::to_le_bytes)
        .collect();
    put(&[(u32::from(CF_UNICODETEXT.0), &units)])
}

/// As a PNG, and as the kind of picture that every program knows.
pub fn copy_picture(png: &[u8]) -> io::Result<()> {
    let bitmap = bitmap(png).ok_or_else(|| io::Error::from(io::ErrorKind::InvalidData))?;
    // SAFETY: the name is a constant.
    let format = unsafe { RegisterClipboardFormatW(w!("PNG")) };
    put(&[(u32::from(CF_DIB.0), &bitmap), (format, png)])
}

/// The window that what is copied belongs to while it is put there. Windows wants there to be one.
struct Owner(HWND);

impl Owner {
    fn new() -> io::Result<Self> {
        // SAFETY: the class is one of Windows' own, and nothing else is passed.
        let window = unsafe {
            CreateWindowExW(
                WINDOW_EX_STYLE(0),
                w!("STATIC"),
                None,
                WINDOW_STYLE(0),
                0,
                0,
                0,
                0,
                HWND_MESSAGE,
                None,
                None,
                None,
            )
        };
        Ok(Self(window?))
    }
}

impl Drop for Owner {
    fn drop(&mut self) {
        // SAFETY: the window was made on this thread, and is destroyed once.
        let _ = unsafe { DestroyWindow(self.0) };
    }
}

/// The clipboard, which nobody else can use until this is dropped.
struct Opened;

impl Opened {
    fn by(owner: &Owner) -> io::Result<Self> {
        let mut tries = 0;
        loop {
            // SAFETY: the window is there for longer than the clipboard is open.
            match unsafe { OpenClipboard(owner.0) } {
                Ok(()) => return Ok(Self),
                Err(error) if tries == TRIES => return Err(error.into()),
                Err(_) => {
                    tries += 1;
                    std::thread::sleep(BETWEEN_TRIES);
                }
            }
        }
    }
}

impl Drop for Opened {
    fn drop(&mut self) {
        // SAFETY: it was opened on this thread.
        let _ = unsafe { CloseClipboard() };
    }
}

fn put(kinds: &[(u32, &[u8])]) -> io::Result<()> {
    let owner = Owner::new()?;
    let _opened = Opened::by(&owner)?;
    // SAFETY: the clipboard is open.
    unsafe { EmptyClipboard() }?;
    for (format, content) in kinds {
        // SAFETY: the memory is given a size, written to within it while it is locked, and freed unless
        // the clipboard has taken it.
        unsafe {
            let memory = GlobalAlloc(GMEM_MOVEABLE, content.len())?;
            let place = GlobalLock(memory);
            if place.is_null() {
                let error = io::Error::last_os_error();
                let _ = GlobalFree(memory);
                return Err(error);
            }
            std::ptr::copy_nonoverlapping(content.as_ptr(), place.cast(), content.len());
            let _ = GlobalUnlock(memory);
            if let Err(error) = SetClipboardData(*format, HANDLE(memory.0)) {
                let _ = GlobalFree(memory);
                return Err(error.into());
            }
        }
    }
    Ok(())
}

/// A picture as `CF_DIB` has it: a header, and then the rows from the bottom up as blue, green and red,
/// each filled up to four bytes.
fn bitmap(picture: &[u8]) -> Option<Vec<u8>> {
    const HEADER: u32 = 40;
    let mut decoder = png::Decoder::new(io::Cursor::new(picture));
    decoder.set_transformations(Transformations::EXPAND | Transformations::STRIP_16);
    let mut reader = decoder.read_info().ok()?;
    let mut pixels = vec![0; reader.output_buffer_size()?];
    let frame = reader.next_frame(&mut pixels).ok()?;
    let samples = match frame.color_type {
        ColorType::Rgb => 3,
        ColorType::Rgba => 4,
        ColorType::Grayscale => 1,
        ColorType::GrayscaleAlpha => 2,
        ColorType::Indexed => return None,
    };
    let row = (frame.width as usize * 3).next_multiple_of(4);
    let size = row * frame.height as usize;

    let mut made = Vec::with_capacity(HEADER as usize + size);
    for number in [HEADER, frame.width, frame.height] {
        made.extend(number.to_le_bytes());
    }
    made.extend(1_u16.to_le_bytes());
    made.extend(24_u16.to_le_bytes());
    made.extend(0_u32.to_le_bytes());
    made.extend(u32::try_from(size).ok()?.to_le_bytes());
    made.extend([0; 16]);
    for line in pixels[..frame.buffer_size()]
        .chunks_exact(frame.line_size)
        .rev()
    {
        let end = made.len() + row;
        for pixel in line.chunks_exact(samples) {
            made.extend(match pixel {
                [r, g, b, ..] => [*b, *g, *r],
                [grey, ..] => [*grey; 3],
                [] => [0; 3],
            });
        }
        made.resize(end, 0);
    }
    Some(made)
}

#[cfg(test)]
mod tests {
    use super::*;

    // What is on the clipboard of who runs the tests is left alone.
    #[test]
    fn a_picture_is_turned_into_rows_from_the_bottom_up() {
        let mut file = Vec::new();
        let mut encoder = png::Encoder::new(&mut file, 1, 2);
        encoder.set_color(ColorType::Rgb);
        let mut writer = encoder.write_header().expect("header");
        writer
            .write_image_data(&[1, 2, 3, 4, 5, 6])
            .expect("pixels");
        writer.finish().expect("end");

        let made = bitmap(&file).expect("a bitmap");
        assert_eq!(made.len(), 48);
        assert_eq!((made[0], made[4], made[8], made[14]), (40, 1, 2, 24));
        assert_eq!(made[40..], [6, 5, 4, 0, 3, 2, 1, 0]);
        assert_eq!(bitmap(b"no picture"), None);
    }
}
