//! What the player needs of the computer itself: CD drives, connected devices, a place for secrets
//! and the proxy settings. The rules for what is read are in `rise-core`; only the talking to
//! Windows, Linux and macOS is here.

pub mod cd;
pub mod devices;
pub mod folders;
pub mod proxy;
pub mod secrets;

#[cfg(unix)]
mod unix;
#[cfg(windows)]
mod win;

use rise_core::CoreError;

/// An error in words for the listener.
fn refused(message: impl Into<String>) -> CoreError {
    CoreError::Refused(message.into())
}
