//! Systems that say nothing about devices, such as those of phones.

use std::path::Path;

use std::time::Duration;

use super::files::Files;
use super::{About, Disk, Portable, Seen, UsbIdentity};

pub const REST: Duration = Duration::from_secs(60);

pub struct Bell;

impl Bell {
    pub fn new(_ring: impl Fn() + Send + Sync + 'static) -> Self {
        Self
    }
}

pub fn signs() -> u64 {
    0
}

pub fn present() -> Option<Vec<Seen>> {
    Some(Vec::new())
}

pub fn about(_seen: &Seen) -> About {
    About::default()
}

pub fn space(_root: &Path) -> Option<(u64, u64)> {
    None
}

pub fn files(_id: &str) -> Option<Box<dyn Files>> {
    None
}

pub fn usb_identity(_id: &str) -> Option<UsbIdentity> {
    None
}

pub fn disk(_root: &Path) -> Option<Disk> {
    None
}

pub fn portable(_id: &str) -> Option<Portable> {
    None
}

pub fn label(_root: &Path) -> Option<String> {
    None
}

pub fn set_label(_root: &Path, _label: &str) -> bool {
    false
}

pub fn eject(_id: &str, _root: Option<&Path>) -> bool {
    false
}

pub fn icon(_number: u16) -> Option<Vec<u8>> {
    None
}
