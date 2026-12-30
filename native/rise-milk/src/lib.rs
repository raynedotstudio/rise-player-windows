//! Draws `MilkDrop` presets (`.milk` files, of `MilkDrop` 1 and 2) as `MilkDrop` does.
//!
//! What a preset wants to be seen is worked out without a graphics card: [`Preset`] reads it, and
//! the rest of the crate turns it and the sound into vertices, numbers and shader texts. Only
//! `d3d11` draws them, so that another graphics interface can be put next to it.
//!
//! Much of it follows the source of `MilkDrop` 2: see `THIRD-PARTY.md`.

#![cfg_attr(not(windows), allow(dead_code))]

mod adjust;
mod blur;
#[cfg(windows)]
mod d3d11;
mod dialect;
mod glsl;
mod mesh;
mod noise;
mod preset;
mod random;
mod scene;
mod scripts;
mod shader;
mod shapes;
mod sketch;
mod sound;
mod waves;

pub use adjust::Adjust;
#[cfg(windows)]
pub use d3d11::Renderer;
pub use preset::Preset;
