//! Systems on which no CD drives are known, such as those of phones.

use std::path::PathBuf;

use rise_core::{CoreError, CoreResult};

#[derive(Debug)]
pub enum Drive {}

impl Drive {
    pub fn open(_device: &str) -> CoreResult<Self> {
        Err(CoreError::Unsupported("audio CDs on this system".into()))
    }

    pub fn toc(&self) -> CoreResult<Vec<u8>> {
        match *self {}
    }

    pub fn cd_text(&self) -> Option<Vec<u8>> {
        match *self {}
    }

    pub fn read(&self, _first: i32, _buffer: &mut [u8]) -> bool {
        match *self {}
    }
}

pub fn eject(_device: &str) -> CoreResult<()> {
    Err(CoreError::Unsupported("discs on this system".into()))
}

pub fn drives() -> Vec<String> {
    Vec::new()
}

pub fn folder(_device: &str) -> Option<PathBuf> {
    None
}
