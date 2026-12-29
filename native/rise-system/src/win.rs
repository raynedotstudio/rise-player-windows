//! What more than one part needs of Windows.

use std::ffi::c_void;
use std::fs::{File, OpenOptions};
use std::io;
use std::os::windows::fs::OpenOptionsExt;
use std::os::windows::io::AsRawHandle;

use windows::core::{GUID, HRESULT, PCWSTR};
use windows::Win32::Devices::DeviceAndDriverInstallation::{
    CM_Get_Device_Interface_ListW, CM_Get_Device_Interface_List_SizeW,
    CM_GET_DEVICE_INTERFACE_LIST_PRESENT, CR_SUCCESS,
};
use windows::Win32::Foundation::HANDLE;
use windows::Win32::System::IO::DeviceIoControl;

const SHARE_READ_WRITE: u32 = 3;

/// Opens a drive or device by its path. Without any `access` it can only be asked about itself,
/// which needs no rights.
pub fn open_device(path: &str, access: u32) -> io::Result<File> {
    OpenOptions::new()
        .access_mode(access)
        .share_mode(SHARE_READ_WRITE)
        .open(path)
}

/// The interfaces of a class that are there now.
pub fn interfaces(class: &GUID) -> Option<Vec<String>> {
    const TRIES: usize = 5;
    let which = CM_GET_DEVICE_INTERFACE_LIST_PRESENT;
    // There can be more of them than a moment before.
    for _ in 0..TRIES {
        let mut length = 0;
        // SAFETY: `length` is writable, and the class outlives the call.
        let asked = unsafe {
            CM_Get_Device_Interface_List_SizeW(&mut length, class, PCWSTR::null(), which)
        };
        if asked != CR_SUCCESS {
            return None;
        }
        let mut list = vec![0; length as usize];
        // SAFETY: the buffer is as long as is said.
        let read =
            unsafe { CM_Get_Device_Interface_ListW(class, PCWSTR::null(), &mut list, which) };
        if read == CR_SUCCESS {
            return Some(texts_of(&list));
        }
    }
    None
}

/// Texts that each end with a zero.
pub fn texts_of(list: &[u16]) -> Vec<String> {
    let texts = list
        .split(|unit| *unit == 0)
        .filter(|text| !text.is_empty());
    texts.map(String::from_utf16_lossy).collect()
}

/// Sends a control code, and gives how many bytes of `output` it filled.
pub fn control(device: &File, code: u32, input: &[u8], output: &mut [u8]) -> io::Result<usize> {
    let mut returned = 0;
    // SAFETY: the handle is open, and both buffers are as long as is said.
    unsafe {
        DeviceIoControl(
            HANDLE(device.as_raw_handle()),
            code,
            (!input.is_empty()).then(|| input.as_ptr().cast::<c_void>()),
            input.len() as u32,
            (!output.is_empty()).then(|| output.as_mut_ptr().cast::<c_void>()),
            output.len() as u32,
            Some(&mut returned),
            None,
        )
    }
    .map_err(|_| io::Error::last_os_error())?;
    Ok((returned as usize).min(output.len()))
}

/// What went wrong as Windows words it, without the number.
pub fn explain(error: &io::Error) -> String {
    match error.raw_os_error() {
        Some(code) => HRESULT::from_win32(code as u32).message(),
        None => error.to_string(),
    }
}

/// Text that Windows ends with a zero.
pub fn text_of(text: &[u16]) -> String {
    let end = text.iter().position(|unit| *unit == 0);
    String::from_utf16_lossy(&text[..end.unwrap_or(text.len())])
}
