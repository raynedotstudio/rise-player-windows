//! What the player needs of the computer itself: CD drives, connected devices, the recycle bin, a place
//! for secrets, the network and its proxy settings, how loud it plays, and the web views of the app.
//! The rules for what is read are in `rise-core`; only the talking to Windows, Linux and macOS is here.

pub mod bin;
pub mod cd;
pub mod devices;
pub mod direct;
pub mod folders;
pub mod hearing;
pub mod meter;
pub mod network;
pub mod proxy;
pub mod secrets;
pub mod soloist;
pub mod web;
pub mod window_morph;

#[cfg(unix)]
mod unix;
#[cfg(windows)]
mod win;

use rise_core::CoreError;

/// An error in words for the listener.
fn refused(message: impl Into<String>) -> CoreError {
    CoreError::Refused(message.into())
}
