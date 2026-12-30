use std::io;

use super::give;

pub fn copy_text(text: &str) -> io::Result<()> {
    copy("text/plain;charset=utf-8", "UTF8_STRING", text.as_bytes())
}

pub fn copy_picture(png: &[u8]) -> io::Result<()> {
    copy("image/png", "image/png", png)
}

/// Wayland and X11 each have their own, and call text something else. Both programs stay to hand it
/// out, on their own.
fn copy(wayland: &str, x11: &str, content: &[u8]) -> io::Result<()> {
    let on_wayland = || give("wl-copy", &["--type", wayland], content);
    let on_x11 = || give("xclip", &["-selection", "clipboard", "-t", x11], content);
    if std::env::var_os("WAYLAND_DISPLAY").is_some() {
        on_wayland().or_else(|_| on_x11())
    } else {
        on_x11()
    }
}
