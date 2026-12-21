//! Portable media devices.

use std::ffi::c_char;

use rise_core::devices::{self, DeviceDescriptor};

use crate::abi::{guard, json_arg, json_buffer, write_out, RiseBuffer, RiseStatus};

/// Classifies a connected device from a JSON `DeviceDescriptor` (`id`, `name`, `manufacturer`,
/// `model`, `hardwareIds`, `compatibleIds`, `wpdDeviceType`, `isMassStorage`, `hasIpodControl`;
/// all optional). Writes a JSON string (`"mediaPlayer"`, `"appleDevice"`, `"zune"`, `"phone"`,
/// `"camera"`, `"audioRecorder"`) or `null` for anything that is not a media device.
///
/// # Safety
/// `descriptor_json` must be a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_device_classify(
    descriptor_json: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let device = unsafe { json_arg::<DeviceDescriptor>(descriptor_json, "descriptor_json") }?;
        // SAFETY: caller contract.
        unsafe {
            write_out(
                out,
                json_buffer(&devices::classify_media_device(&device))?,
                "out",
            )
        }
    })
}
