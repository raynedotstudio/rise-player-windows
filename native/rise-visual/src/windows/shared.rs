//! Memory that another program sees too.

use std::io::{Error, Result};
use std::os::windows::process::CommandExt;
use std::process::Command;

use windows::core::HSTRING;
use windows::Win32::Foundation::{CloseHandle, HANDLE, INVALID_HANDLE_VALUE};
use windows::Win32::System::Memory::{
    CreateFileMappingW, MapViewOfFile, UnmapViewOfFile, FILE_MAP_READ, MEMORY_MAPPED_VIEW_ADDRESS,
    PAGE_READWRITE,
};
use windows::Win32::System::Threading::DETACHED_PROCESS;

/// Pixels that another program leaves for this one.
pub(crate) struct Shared {
    handle: HANDLE,
    view: MEMORY_MAPPED_VIEW_ADDRESS,
    count: usize,
}

impl Shared {
    /// What is never written to takes no memory.
    pub fn new(name: &str, count: usize) -> Result<Self> {
        let size = count * 4;
        // SAFETY: this makes new memory, and the name lives through the call.
        unsafe {
            let handle = CreateFileMappingW(
                INVALID_HANDLE_VALUE,
                None,
                PAGE_READWRITE,
                0,
                size as u32,
                &HSTRING::from(name),
            )?;
            let view = MapViewOfFile(handle, FILE_MAP_READ, 0, 0, size);
            let shared = Self {
                handle,
                view,
                count,
            };
            if shared.view.Value.is_null() {
                return Err(Error::last_os_error());
            }
            Ok(shared)
        }
    }

    /// Only to be looked at while the other program is not writing.
    pub fn pixels(&self) -> &[u32] {
        // SAFETY: there are as many, for as long as this lives, and any bits are a pixel.
        unsafe { std::slice::from_raw_parts(self.view.Value.cast(), self.count) }
    }
}

impl Drop for Shared {
    fn drop(&mut self) {
        // SAFETY: both are this one's, and nothing is read from them any more.
        unsafe {
            if !self.view.Value.is_null() {
                let _ = UnmapViewOfFile(self.view);
            }
            let _ = CloseHandle(self.handle);
        }
    }
}

/// Has a program run without a console. Hiding one instead would have Windows run another program
/// for it.
pub(crate) fn leave_out_window(command: &mut Command) -> &mut Command {
    command.creation_flags(DETACHED_PROCESS.0)
}
