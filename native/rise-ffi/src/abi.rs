//! The conventions every export follows. Read this before adding one.
//!
//! * **Status.** Fallible functions return [`RiseStatus`]. On anything but `Ok`, a message for the
//!   failure is available from `rise_last_error_message` on the same thread until the next call.
//!   Out-parameters are written only on `Ok`.
//! * **Panics** never cross the boundary: [`guard`] catches them and reports `RiseStatus::Panic`.
//! * **Strings in** are NUL-terminated UTF-8 (`const char*`). A null pointer is an invalid
//!   argument unless the parameter is documented as optional.
//! * **Bytes and strings out** are a [`RiseBuffer`] owned by Rust. The caller copies what it needs
//!   and returns it with `rise_buffer_free`, exactly once.
//! * **Records and lists** cross as UTF-8 JSON in camelCase, the same shape on every platform, so
//!   bindings stay small (System.Text.Json, Codable, kotlinx.serialization).
//! * **Objects** are opaque pointers created by `rise_<type>_open|create` and released by
//!   `rise_<type>_close|destroy`. Each is internally synchronised and may be used from any thread.

use std::cell::RefCell;
use std::ffi::{c_char, CStr};
use std::mem::ManuallyDrop;
use std::panic::{self, AssertUnwindSafe};
use std::sync::{Mutex, MutexGuard, PoisonError};

use rise_core::CoreError;
use serde::de::DeserializeOwned;
use serde::Serialize;

/// The outcome of a call.
#[repr(i32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RiseStatus {
    Ok = 0,
    /// A pointer was null, a string was not UTF-8, JSON did not match, or a value was out of range.
    InvalidArgument = 1,
    /// A file or folder does not exist (or, for playlists, none of its entries do).
    NotFound = 2,
    /// The file type or operation is not supported.
    Unsupported = 3,
    /// Input data was malformed.
    Parse = 4,
    /// An operating-system I/O error.
    Io = 5,
    /// The library database failed.
    Database = 6,
    /// Reading or writing embedded metadata failed.
    Metadata = 7,
    /// The playback engine (libmpv) failed.
    Engine = 8,
    /// Something newer took the call's place.
    Cancelled = 9,
    /// Nothing answered in time.
    TimedOut = 10,
    /// A bug: Rust panicked. The message says where.
    Panic = 99,
}

/// Bytes allocated by Rust and handed to the caller, who must release them with
/// `rise_buffer_free`. Text is UTF-8 without a terminator; `data` is null when `len` is 0.
#[repr(C)]
#[derive(Debug)]
pub struct RiseBuffer {
    pub data: *mut u8,
    pub len: usize,
    pub capacity: usize,
}

impl RiseBuffer {
    pub(crate) fn empty() -> Self {
        Self {
            data: std::ptr::null_mut(),
            len: 0,
            capacity: 0,
        }
    }

    pub(crate) fn from_vec(bytes: Vec<u8>) -> Self {
        if bytes.is_empty() {
            return Self::empty();
        }
        let mut bytes = ManuallyDrop::new(bytes);
        Self {
            data: bytes.as_mut_ptr(),
            len: bytes.len(),
            capacity: bytes.capacity(),
        }
    }

    pub(crate) fn from_string(text: String) -> Self {
        Self::from_vec(text.into_bytes())
    }
}

/// Releases a buffer returned by any `rise_*` function. Passing an empty buffer is a no-op.
///
/// # Safety
/// `buffer` must have come from this library and not have been freed already.
#[no_mangle]
pub unsafe extern "C" fn rise_buffer_free(buffer: RiseBuffer) {
    if !buffer.data.is_null() {
        // SAFETY: the caller returns a buffer we built from a Vec with exactly these parts.
        drop(unsafe { Vec::from_raw_parts(buffer.data, buffer.len, buffer.capacity) });
    }
}

thread_local! {
    static LAST_ERROR: RefCell<Option<String>> = const { RefCell::new(None) };
}

/// Copies the message of the last failed call on this thread into `out` (empty if none).
///
/// # Safety
/// `out` must be valid for writes.
#[no_mangle]
pub unsafe extern "C" fn rise_last_error_message(out: *mut RiseBuffer) -> RiseStatus {
    let message = LAST_ERROR
        .with(|cell| cell.borrow().clone())
        .unwrap_or_default();
    // Not guarded: must not clobber the error it is reporting.
    if out.is_null() {
        return RiseStatus::InvalidArgument;
    }
    // SAFETY: checked non-null; the caller guarantees it is writable.
    unsafe { out.write(RiseBuffer::from_string(message)) };
    RiseStatus::Ok
}

/// A failure to report across the boundary.
#[derive(Debug)]
pub(crate) struct FfiError {
    status: RiseStatus,
    message: String,
}

impl FfiError {
    pub(crate) fn new(status: RiseStatus, message: impl Into<String>) -> Self {
        Self {
            status,
            message: message.into(),
        }
    }

    pub(crate) fn message(&self) -> &str {
        &self.message
    }

    pub(crate) fn invalid(message: impl Into<String>) -> Self {
        Self::new(RiseStatus::InvalidArgument, message)
    }
}

impl From<CoreError> for FfiError {
    fn from(error: CoreError) -> Self {
        let status = match &error {
            CoreError::InvalidArgument(_) => RiseStatus::InvalidArgument,
            CoreError::NotFound(_) => RiseStatus::NotFound,
            CoreError::Unsupported(_) => RiseStatus::Unsupported,
            CoreError::Parse { .. } | CoreError::Refused(_) => RiseStatus::Parse,
            CoreError::Io { .. } => RiseStatus::Io,
            CoreError::Database(_) => RiseStatus::Database,
            CoreError::Metadata(_) => RiseStatus::Metadata,
        };
        Self::new(status, error.to_string())
    }
}

pub(crate) type FfiResult<T> = Result<T, FfiError>;

/// Runs an export body: clears the last error, catches panics, and maps the result to a status.
pub(crate) fn guard(body: impl FnOnce() -> FfiResult<()>) -> RiseStatus {
    LAST_ERROR.with(|cell| cell.borrow_mut().take());
    let (status, message) = match panic::catch_unwind(AssertUnwindSafe(body)) {
        Ok(Ok(())) => return RiseStatus::Ok,
        Ok(Err(error)) => (error.status, error.message),
        Err(payload) => {
            let detail = payload
                .downcast_ref::<&str>()
                .map(ToString::to_string)
                .or_else(|| payload.downcast_ref::<String>().cloned())
                .unwrap_or_else(|| "unknown panic".to_owned());
            (RiseStatus::Panic, format!("internal error: {detail}"))
        }
    };
    LAST_ERROR.with(|cell| *cell.borrow_mut() = Some(message));
    status
}

/// Writes an out-parameter.
///
/// # Safety
/// `out` must be null or valid for writes of `T`.
pub(crate) unsafe fn write_out<T>(out: *mut T, value: T, name: &str) -> FfiResult<()> {
    if out.is_null() {
        return Err(FfiError::invalid(format!("`{name}` must not be null")));
    }
    // SAFETY: checked non-null; validity is the caller's contract.
    unsafe { out.write(value) };
    Ok(())
}

/// Borrows a required UTF-8 string argument.
///
/// # Safety
/// `ptr` must be null or point to a NUL-terminated string that outlives the call.
pub(crate) unsafe fn str_arg<'a>(ptr: *const c_char, name: &str) -> FfiResult<&'a str> {
    // SAFETY: forwarded caller contract.
    unsafe { opt_str_arg(ptr, name) }?
        .ok_or_else(|| FfiError::invalid(format!("`{name}` must not be null")))
}

/// Borrows an optional UTF-8 string argument (null means absent).
///
/// # Safety
/// `ptr` must be null or point to a NUL-terminated string that outlives the call.
pub(crate) unsafe fn opt_str_arg<'a>(ptr: *const c_char, name: &str) -> FfiResult<Option<&'a str>> {
    if ptr.is_null() {
        return Ok(None);
    }
    // SAFETY: non-null, NUL-terminated per the caller's contract.
    let text = unsafe { CStr::from_ptr(ptr) };
    text.to_str()
        .map(Some)
        .map_err(|_| FfiError::invalid(format!("`{name}` is not valid UTF-8")))
}

/// Borrows a byte-slice argument. A null pointer is accepted only with `len == 0`.
///
/// # Safety
/// `ptr` must be valid for reads of `len` bytes for the duration of the call.
pub(crate) unsafe fn bytes_arg<'a>(ptr: *const u8, len: usize, name: &str) -> FfiResult<&'a [u8]> {
    match (ptr.is_null(), len) {
        (_, 0) => Ok(&[]),
        (true, _) => Err(FfiError::invalid(format!(
            "`{name}` is null but its length is {len}"
        ))),
        // SAFETY: non-null and valid for `len` bytes per the caller's contract.
        (false, _) => Ok(unsafe { std::slice::from_raw_parts(ptr, len) }),
    }
}

/// Borrows a mutable byte-slice argument.
///
/// # Safety
/// `ptr` must be valid for reads and writes of `len` bytes and not aliased during the call.
pub(crate) unsafe fn bytes_mut_arg<'a>(
    ptr: *mut u8,
    len: usize,
    name: &str,
) -> FfiResult<&'a mut [u8]> {
    match (ptr.is_null(), len) {
        (_, 0) => Ok(&mut []),
        (true, _) => Err(FfiError::invalid(format!(
            "`{name}` is null but its length is {len}"
        ))),
        // SAFETY: non-null, valid and unaliased for `len` bytes per the caller's contract.
        (false, _) => Ok(unsafe { std::slice::from_raw_parts_mut(ptr, len) }),
    }
}

/// Parses a required JSON argument.
///
/// # Safety
/// As for [`str_arg`].
pub(crate) unsafe fn json_arg<T: DeserializeOwned>(ptr: *const c_char, name: &str) -> FfiResult<T> {
    // SAFETY: forwarded caller contract.
    let text = unsafe { str_arg(ptr, name) }?;
    serde_json::from_str(text)
        .map_err(|e| FfiError::invalid(format!("`{name}` is not valid JSON for this call: {e}")))
}

/// Serialises `value` as JSON into a new buffer.
pub(crate) fn json_buffer<T: Serialize + ?Sized>(value: &T) -> FfiResult<RiseBuffer> {
    serde_json::to_vec(value)
        .map(RiseBuffer::from_vec)
        .map_err(|e| {
            FfiError::new(
                RiseStatus::Panic,
                format!("internal error: could not serialise result: {e}"),
            )
        })
}

/// Borrows the object behind an opaque handle.
///
/// # Safety
/// `handle` must be null or a live pointer returned by this library's matching constructor.
pub(crate) unsafe fn handle_arg<'a, T>(handle: *const T, name: &str) -> FfiResult<&'a T> {
    // SAFETY: forwarded caller contract.
    unsafe { handle.as_ref() }
        .ok_or_else(|| FfiError::invalid(format!("`{name}` must not be null")))
}

/// Locks a mutex, recovering the data if a previous call panicked while holding it (the panic was
/// already reported; the protected state is still memory-safe).
pub(crate) fn lock<T>(mutex: &Mutex<T>) -> MutexGuard<'_, T> {
    mutex.lock().unwrap_or_else(PoisonError::into_inner)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn last_error() -> String {
        let mut buffer = RiseBuffer::empty();
        // SAFETY: valid out pointer; the buffer is freed below.
        let status = unsafe { rise_last_error_message(&mut buffer) };
        assert_eq!(status, RiseStatus::Ok);
        let text = if buffer.data.is_null() {
            String::new()
        } else {
            // SAFETY: buffer from this library, `len` bytes of UTF-8.
            String::from_utf8_lossy(unsafe { std::slice::from_raw_parts(buffer.data, buffer.len) })
                .into_owned()
        };
        // SAFETY: freed exactly once.
        unsafe { rise_buffer_free(buffer) };
        text
    }

    #[test]
    fn guard_reports_errors_and_panics_and_clears_on_success() {
        assert_eq!(
            guard(|| Err(FfiError::invalid("bad"))),
            RiseStatus::InvalidArgument
        );
        assert_eq!(last_error(), "bad");
        assert_eq!(guard(|| panic!("boom")), RiseStatus::Panic);
        assert!(last_error().contains("boom"));
        assert_eq!(guard(|| Ok(())), RiseStatus::Ok);
        assert_eq!(last_error(), "");
    }

    #[test]
    fn null_arguments_are_rejected_not_dereferenced() {
        // SAFETY: null is explicitly allowed by these helpers.
        unsafe {
            assert!(str_arg(std::ptr::null(), "x").is_err());
            assert_eq!(opt_str_arg(std::ptr::null(), "x").expect("optional"), None);
            assert!(bytes_arg(std::ptr::null(), 3, "x").is_err());
            assert!(bytes_arg(std::ptr::null(), 0, "x")
                .expect("empty")
                .is_empty());
            assert!(write_out(std::ptr::null_mut::<i32>(), 1, "x").is_err());
        }
    }
}
