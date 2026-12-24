//! Writing an item to a file in another format.

use std::ffi::{c_char, c_void};
use std::path::Path;

use rise_mpv::{Conversion, ConvertError};

use crate::abi::{guard, json_arg, str_arg, FfiError, RiseStatus};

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

/// Converts, as `request_json` says (the members of `rise_mpv::Conversion`), with the libmpv at
/// `library_path`. Returns when the file is there: call it off the UI thread. One that fails or is
/// stopped (`Cancelled`) leaves nothing behind.
///
/// # Safety
/// Both strings must be valid string arguments, and `progress` callable with `context` on this
/// thread until this returns.
#[no_mangle]
pub unsafe extern "C" fn rise_convert(
    library_path: *const c_char,
    request_json: *const c_char,
    progress: RiseConvertProgress,
    context: *mut c_void,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (library, request) = unsafe {
            (
                str_arg(library_path, "library_path")?,
                json_arg::<Conversion>(request_json, "request_json")?,
            )
        };
        request.run(Path::new(library), |percent| progress(context, percent))?;
        Ok(())
    })
}
