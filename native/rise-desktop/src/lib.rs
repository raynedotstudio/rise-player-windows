//! How the player takes part in the desktop it runs on: the media keys, other devices to play on,
//! where the computer is, the file manager, and whether anybody is using the computer. Windows,
//! Linux and macOS each have their own way to all of it; what is asked and answered is the same.

pub mod calendar;
pub mod casting;
pub mod clipboard;
pub mod equaliser;
pub mod file_menu;
pub mod idle;
pub mod keys;
pub mod memory;
pub mod place;
pub mod shell;
pub mod taskbar;

#[cfg(windows)]
fn said(error: &windows::core::Error) -> String {
    format!("{} (0x{:08X})", error.message().trim(), error.code().0)
}
