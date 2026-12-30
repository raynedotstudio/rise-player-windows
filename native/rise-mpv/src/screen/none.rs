//! No page on this system has shown a surface of the graphics card yet, so the pictures are given
//! as pixels.

use std::convert::Infallible;
use std::ffi::c_void;
use std::sync::Arc;

use crate::render::{Renderer, Signal};
use crate::{Mpv, MpvError};

pub(super) struct Card(Infallible);

pub(super) struct Page(Infallible);

impl Card {
    pub fn open() -> Result<Self, String> {
        Err("this system has no surface to draw on".to_owned())
    }

    pub fn renderer(&self, _: &Mpv, _: Arc<Signal>) -> Result<Renderer, MpvError> {
        match self.0 {}
    }

    pub fn page(&self, _: (u32, u32)) -> Result<Page, String> {
        match self.0 {}
    }
}

impl Page {
    pub fn size(&self) -> (u32, u32) {
        match self.0 {}
    }

    pub fn address(&self) -> *mut c_void {
        match self.0 {}
    }

    pub fn draw(&self, _: &Renderer) -> Result<(), String> {
        match self.0 {}
    }
}

#[cfg(test)]
pub(super) fn release(_: *mut c_void) {}
