//! Draws `MilkDrop` presets (`.milk` files, of `MilkDrop` 1 and 2) as `MilkDrop` does.
//!
//! What a preset wants to be seen is worked out without a graphics card: [`Preset`] reads it, and
//! the rest of the crate turns it and the sound into vertices, numbers and shader texts. [`Renderer`]
//! draws them on a [`Card`], of which there is one for Direct3D 11 and one for OpenGL.
//!
//! Much of it follows the source of `MilkDrop` 2: see `THIRD-PARTY.md`.

mod adjust;
mod blur;
mod card;
#[cfg(windows)]
pub mod d3d11;
mod dialect;
pub mod gl;
mod glsl;
mod mesh;
mod noise;
mod preset;
mod random;
mod renderer;
mod scene;
mod scripts;
mod shader;
mod shapes;
mod sketch;
mod sound;
mod waves;

pub use adjust::Adjust;
pub use card::{Canvas, Card};
pub use preset::Preset;
pub use renderer::Renderer;
