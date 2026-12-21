use std::ffi::{CStr, CString};
use std::os::raw::{c_char, c_int, c_void};
use std::ptr;

#[repr(C)]
pub struct MpvHandle {
    _private: [u8; 0],
}

#[repr(C)]
pub struct MpvEvent {
    pub event_id: c_int,
    pub error: c_int,
    pub reply_userdata: u64,
    pub data: *mut c_void,
}

type FnCreate = unsafe extern "C" fn() -> *mut MpvHandle;
type FnInitialize = unsafe extern "C" fn(*mut MpvHandle) -> c_int;
type FnTerminateDestroy = unsafe extern "C" fn(*mut MpvHandle);
type FnCommand = unsafe extern "C" fn(*mut MpvHandle, *const *const c_char) -> c_int;
type FnSetPropertyString = unsafe extern "C" fn(*mut MpvHandle, *const c_char, *const c_char) -> c_int;
type FnGetPropertyString = unsafe extern "C" fn(*mut MpvHandle, *const c_char) -> *mut c_char;
type FnFree = unsafe extern "C" fn(*mut c_void);
type FnWaitEvent = unsafe extern "C" fn(*mut MpvHandle, f64) -> *mut MpvEvent;

#[cfg(windows)]
mod loader {
    use std::ffi::CStr;
    use std::os::raw::{c_char, c_void};

    #[link(name = "kernel32")]
    extern "system" {
        fn LoadLibraryA(lpLibFileName: *const c_char) -> *mut c_void;
        fn GetProcAddress(hModule: *mut c_void, lpProcName: *const c_char) -> *mut c_void;
        fn FreeLibrary(hLibModule: *mut c_void) -> i32;
    }

    pub unsafe fn open(name: &CStr) -> *mut c_void {
        LoadLibraryA(name.as_ptr())
    }

    pub unsafe fn sym(lib: *mut c_void, name: &CStr) -> *mut c_void {
        GetProcAddress(lib, name.as_ptr())
    }

    pub unsafe fn close(lib: *mut c_void) {
        if !lib.is_null() {
            FreeLibrary(lib);
        }
    }
}

#[cfg(unix)]
mod loader {
    use std::ffi::CStr;
    use std::os::raw::{c_char, c_int, c_void};

    const RTLD_LAZY: c_int = 1;

    extern "C" {
        fn dlopen(filename: *const c_char, flags: c_int) -> *mut c_void;
        fn dlsym(handle: *mut c_void, symbol: *const c_char) -> *mut c_void;
        fn dlclose(handle: *mut c_void) -> c_int;
    }

    pub unsafe fn open(name: &CStr) -> *mut c_void {
        dlopen(name.as_ptr(), RTLD_LAZY)
    }

    pub unsafe fn sym(lib: *mut c_void, name: &CStr) -> *mut c_void {
        dlsym(lib, name.as_ptr())
    }

    pub unsafe fn close(lib: *mut c_void) {
        if !lib.is_null() {
            dlclose(lib);
        }
    }
}

struct MpvApi {
    lib: *mut c_void,
    create: FnCreate,
    initialize: FnInitialize,
    terminate_destroy: FnTerminateDestroy,
    command: FnCommand,
    set_property_string: FnSetPropertyString,
    get_property_string: FnGetPropertyString,
    free: FnFree,
    wait_event: FnWaitEvent,
}

impl Drop for MpvApi {
    fn drop(&mut self) {
        unsafe { loader::close(self.lib) };
    }
}

unsafe fn load_sym<T>(lib: *mut c_void, name: &'static [u8]) -> Option<T> {
    let cname = CStr::from_bytes_with_nul(name).ok()?;
    let ptr = loader::sym(lib, cname);
    if ptr.is_null() {
        return None;
    }
    Some(std::mem::transmute_copy(&ptr))
}

impl MpvApi {
    unsafe fn load(library_path: &str) -> Option<Self> {
        let cpath = CString::new(library_path).ok()?;
        let lib = loader::open(&cpath);
        if lib.is_null() {
            return None;
        }
        let api = Self {
            lib,
            create: load_sym(lib, b"mpv_create\0")?,
            initialize: load_sym(lib, b"mpv_initialize\0")?,
            terminate_destroy: load_sym(lib, b"mpv_terminate_destroy\0")?,
            command: load_sym(lib, b"mpv_command\0")?,
            set_property_string: load_sym(lib, b"mpv_set_property_string\0")?,
            get_property_string: load_sym(lib, b"mpv_get_property_string\0")?,
            free: load_sym(lib, b"mpv_free\0")?,
            wait_event: load_sym(lib, b"mpv_wait_event\0")?,
        };
        Some(api)
    }
}

/// Cross-platform libmpv handle owned by Rust.
pub struct MpvEngine {
    api: MpvApi,
    handle: *mut MpvHandle,
}

unsafe impl Send for MpvEngine {}

impl MpvEngine {
    pub fn open(library_path: &str) -> Option<Self> {
        unsafe {
            let api = MpvApi::load(library_path)?;
            let handle = (api.create)();
            if handle.is_null() {
                return None;
            }
            if (api.initialize)(handle) < 0 {
                (api.terminate_destroy)(handle);
                return None;
            }
            Some(Self { api, handle })
        }
    }

    pub fn command(&mut self, args: &[&str]) -> i32 {
        let c_args: Vec<CString> = args
            .iter()
            .filter_map(|s| CString::new(*s).ok())
            .collect();
        if c_args.len() != args.len() {
            return -1;
        }
        let mut ptrs: Vec<*const c_char> = c_args.iter().map(|s| s.as_ptr()).collect();
        ptrs.push(ptr::null());
        unsafe { (self.api.command)(self.handle, ptrs.as_ptr()) }
    }

    pub fn set_property_string(&mut self, name: &str, value: &str) -> i32 {
        let Ok(cname) = CString::new(name) else { return -1 };
        let Ok(cval) = CString::new(value) else { return -1 };
        unsafe { (self.api.set_property_string)(self.handle, cname.as_ptr(), cval.as_ptr()) }
    }

    pub fn get_property_string(&self, name: &str) -> Option<String> {
        let cname = CString::new(name).ok()?;
        unsafe {
            let raw = (self.api.get_property_string)(self.handle, cname.as_ptr());
            if raw.is_null() {
                return None;
            }
            let val = CStr::from_ptr(raw).to_string_lossy().into_owned();
            (self.api.free)(raw as *mut c_void);
            Some(val)
        }
    }

    pub fn wait_event(&mut self, timeout_seconds: f64) -> Option<(i32, i32)> {
        unsafe {
            let ev = (self.api.wait_event)(self.handle, timeout_seconds);
            if ev.is_null() {
                None
            } else {
                Some(((*ev).event_id, (*ev).error))
            }
        }
    }
}

impl Drop for MpvEngine {
    fn drop(&mut self) {
        if !self.handle.is_null() {
            unsafe { (self.api.terminate_destroy)(self.handle) };
            self.handle = ptr::null_mut();
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn missing_libmpv_returns_none_cleanly() {
        assert!(MpvEngine::open("nonexistent_libmpv_library.dll").is_none());
    }
}
