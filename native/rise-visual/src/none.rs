//! There is no way to draw yet on this system.

use std::ffi::c_void;

use crate::Desk;

#[derive(Debug)]
pub(crate) struct Surface;

pub(crate) struct Stage;

impl Surface {
    pub fn open() -> Result<Self, String> {
        Err("The visualiser cannot draw on this system yet.".into())
    }

    pub fn stage(&self) -> Stage {
        Stage
    }

    pub fn address(&self) -> *mut c_void {
        std::ptr::null_mut()
    }
}

pub(crate) fn perform(_: Stage, _: &Desk) {}
