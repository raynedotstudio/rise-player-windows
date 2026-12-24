//! Systems that say nothing about devices, such as those of phones.

use std::path::Path;

use super::{Disk, Portable, UsbIdentity};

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
