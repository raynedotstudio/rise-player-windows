//! The proxy script (PAC) that the settings of the system name. The other settings are known to the
//! HTTP client.

#[cfg(windows)]
pub use sys::proxies_for;
/// The address of the script, when the choice of a proxy is left to one.
pub use sys::script;

#[cfg(windows)]
#[path = "proxy/windows.rs"]
mod sys;

#[cfg(target_os = "linux")]
#[path = "proxy/linux.rs"]
mod sys;

#[cfg(target_os = "macos")]
#[path = "proxy/macos.rs"]
mod sys;

#[cfg(not(any(windows, target_os = "linux", target_os = "macos")))]
mod sys {
    pub fn script() -> Option<String> {
        None
    }
}
