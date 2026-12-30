//! Writing an item to a file in another format.

use std::ffi::{c_char, c_void};
use std::path::Path;

use rise_mpv::{stop_converting, ConversionJob, ConvertError, ConvertRequest, Rip};

use crate::abi::{
    bytes_arg, guard, handle_arg, json_arg, str_arg, write_out, FfiError, RiseStatus,
};

/// Told how many hundredths are done, several times a second. Answer `false` to stop.
pub type RiseConvertProgress = extern "C" fn(context: *mut c_void, percent: f64) -> bool;

impl From<ConvertError> for FfiError {
    fn from(error: ConvertError) -> Self {
        let status = match error {
            ConvertError::Cancelled => RiseStatus::Cancelled,
            ConvertError::Failed(_) => RiseStatus::Engine,
        };
        Self::new(status, error.to_string())
    }
}

/// A conversion that was asked for.
#[derive(Debug)]
pub struct RiseConversion(ConversionJob);

/// Notes a conversion that an extension asked for: `request_json` has the members of
/// `rise_mpv::ConvertRequest`. From now on `rise_conversion_stop` stops it.
///
/// # Safety
/// `request_json` must be a valid string argument, and `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_conversion_new(
    request_json: *const c_char,
    out: *mut *mut RiseConversion,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let request = unsafe { json_arg::<ConvertRequest>(request_json, "request_json")? };
        let job = Box::new(RiseConversion(ConversionJob::new(request.into())));
        // SAFETY: caller contract.
        unsafe { write_out(out, Box::into_raw(job), "out") }
    })
}

/// Converts with the libmpv at `library_path`. Returns when the file is there: call it off the UI
/// thread. One that fails or is stopped (`Cancelled`) leaves nothing behind.
///
/// # Safety
/// `conversion` must be from `rise_conversion_new`, `library_path` a valid string argument, and
/// `progress` callable with `context` on this thread until this returns.
#[no_mangle]
pub unsafe extern "C" fn rise_conversion_run(
    conversion: *const RiseConversion,
    library_path: *const c_char,
    progress: RiseConvertProgress,
    context: *mut c_void,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (job, library) = unsafe {
            (
                handle_arg(conversion, "conversion")?,
                str_arg(library_path, "library_path")?,
            )
        };
        let tell = |percent| progress(context, percent);
        job.0.run(Path::new(library), tell)?;
        Ok(())
    })
}

/// # Safety
/// `conversion` must be null or from `rise_conversion_new`, and not be used any more.
#[no_mangle]
pub unsafe extern "C" fn rise_conversion_free(conversion: *mut RiseConversion) {
    if !conversion.is_null() {
        // SAFETY: caller contract.
        drop(unsafe { Box::from_raw(conversion) });
    }
}

/// Stops the conversions of the item `source`, if there are any.
///
/// # Safety
/// `source` must be a valid string argument.
#[no_mangle]
pub unsafe extern "C" fn rise_conversion_stop(source: *const c_char) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        stop_converting(unsafe { str_arg(source, "source")? });
        Ok(())
    })
}

/// Told the position of the track being copied and how many hundredths of the disc are done, several
/// times a second. Answer `false` to stop.
pub type RiseRipProgress = extern "C" fn(context: *mut c_void, track: usize, percent: f64) -> bool;

/// Copies an audio CD to files, as `request_json` says (the members of `rise_mpv::Rip`), with the
/// libmpv at `library_path` and the front cover in `cover`, which can be empty. Returns when the last
/// file is there: call it off the UI thread. The tracks that were done stay when it fails or is
/// stopped (`Cancelled`).
///
/// # Safety
/// Both strings must be valid string arguments, `cover` readable for `cover_len` bytes, and
/// `progress` callable with `context` on this thread until this returns.
#[no_mangle]
pub unsafe extern "C" fn rise_rip(
    library_path: *const c_char,
    request_json: *const c_char,
    cover: *const u8,
    cover_len: usize,
    progress: RiseRipProgress,
    context: *mut c_void,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (library, request, cover) = unsafe {
            (
                str_arg(library_path, "library_path")?,
                json_arg::<Rip>(request_json, "request_json")?,
                bytes_arg(cover, cover_len, "cover")?,
            )
        };
        let library = Path::new(library);
        request.run(library, cover, |track, percent| {
            progress(context, track, percent)
        })?;
        Ok(())
    })
}
