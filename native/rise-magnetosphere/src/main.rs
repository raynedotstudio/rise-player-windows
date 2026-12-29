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
mod stage;

#[cfg(all(windows, target_arch = "x86_64"))]
fn main() -> Result<(), String> {
    // Code for macOS does not grow its stack as Windows wants it, so it is there from the start.
    std::thread::Builder::new()
        .stack_size(16 << 20)
        .spawn(|| {
            touch_stack();
            stage::perform()
        })
        .map_err(|error| error.to_string())?
        .join()
        .map_err(|_| "Magnetosphere stopped.".to_owned())?
}

#[cfg(all(windows, target_arch = "x86_64"))]
#[inline(never)]
fn touch_stack() {
    std::hint::black_box(&mut [0_u8; 4 << 20]);
}

#[cfg(not(all(windows, target_arch = "x86_64")))]
fn main() -> Result<(), String> {
    Err("Magnetosphere only runs as an x64 program on Windows.".into())
}
