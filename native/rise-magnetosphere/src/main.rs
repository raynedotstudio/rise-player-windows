//! Runs the original Magnetosphere, the visualiser of iTunes, for `rise-visual`.
//!
//! It is Intel code for macOS, so it is run by a program of its own that is built for x64, which
//! Windows on Arm can run too. Nothing of Apple's is in here: `get.ps1` takes the one file that is
//! needed out of Apple's installer.
//!
//! The program is started with the path of that file and the name of the memory to leave pictures in.
//! For each request on standard input it draws a picture, and then answers with one byte.

#[cfg(all(windows, target_arch = "x86_64"))]
mod engine;
#[cfg(all(windows, target_arch = "x86_64"))]
mod gl;
#[cfg(all(windows, target_arch = "x86_64"))]
mod image;
#[cfg(all(windows, target_arch = "x86_64"))]
mod mac;
#[cfg(any(test, all(windows, target_arch = "x86_64")))]
mod sound;
#[cfg(all(windows, target_arch = "x86_64"))]
mod stack;
#[cfg(all(windows, target_arch = "x86_64"))]
mod stage;

#[cfg(all(windows, target_arch = "x86_64"))]
fn main() -> Result<(), String> {
    stack::on_a_whole_stack(stage::perform)
}

#[cfg(not(all(windows, target_arch = "x86_64")))]
fn main() -> Result<(), String> {
    Err("Magnetosphere only runs as an x64 program on Windows.".into())
}
