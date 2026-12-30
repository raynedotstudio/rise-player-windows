//! Runs the original Magnetosphere, the visualiser of iTunes, for `rise-visual`.
//!
//! It is Intel code for macOS, so it is run by a program of its own that is built for x64, which
//! Windows and macOS on Arm can run too. Nothing of Apple's is in here: `get.ps1` and `get.sh` take the
//! one file that is needed out of Apple's installer.
//!
//! The program is started with the path of that file and the name of the memory to leave pictures in.
//! For each request on standard input it draws a picture, and then answers with one byte.

#[cfg(all(any(unix, windows), target_arch = "x86_64"))]
mod engine;
#[cfg(all(any(unix, windows), target_arch = "x86_64"))]
mod gl;
#[cfg(all(any(unix, windows), target_arch = "x86_64"))]
mod image;
#[cfg(all(any(unix, windows), target_arch = "x86_64"))]
mod mac;
#[cfg(any(test, all(any(unix, windows), target_arch = "x86_64")))]
mod sound;
#[cfg(all(any(unix, windows), target_arch = "x86_64"))]
mod stage;
#[cfg(all(any(unix, windows), target_arch = "x86_64"))]
mod system;

#[cfg(all(any(unix, windows), target_arch = "x86_64"))]
fn main() -> Result<(), String> {
    system::on_a_whole_stack(stage::perform)
}

#[cfg(not(all(any(unix, windows), target_arch = "x86_64")))]
fn main() -> Result<(), String> {
    Err("Magnetosphere only runs as an x64 program.".into())
}
