//! Memory that another program sees too, on Linux and macOS.

use std::ffi::CString;
use std::io::{Error, Result};
use std::ptr::{null_mut, NonNull};

/// Pixels that another program leaves for this one.
pub(crate) struct Shared {
    name: CString,
    /// None until it is there.
    memory: Option<NonNull<u32>>,
    count: usize,
}

// SAFETY: it is only memory, which any thread can look at.
unsafe impl Send for Shared {}

impl Shared {
    /// What is never written to takes no memory.
    pub fn new(name: &str, count: usize) -> Result<Self> {
        let name = CString::new(name)?;
        let size = count * 4;
        // SAFETY: this makes new memory, and the name lives through the calls. The memory stays when
        // the file is closed.
        unsafe {
            let flags = libc::O_CREAT | libc::O_EXCL | libc::O_RDWR;
            // Only for programs of the same user.
            let file = libc::shm_open(name.as_ptr(), flags, 0o600);
            if file < 0 {
                return Err(Error::last_os_error());
            }
            // Takes the name away again if the rest fails.
            let mut shared = Self {
                name,
                memory: None,
                count,
            };
            let mut memory = libc::MAP_FAILED;
            if libc::ftruncate(file, size as libc::off_t) == 0 {
                memory = libc::mmap(null_mut(), size, libc::PROT_READ, libc::MAP_SHARED, file, 0);
            }
            let problem = Error::last_os_error();
            libc::close(file);
            if memory == libc::MAP_FAILED {
                return Err(problem);
            }
            shared.memory = NonNull::new(memory.cast());
            Ok(shared)
        }
    }

    /// Only to be looked at while the other program is not writing.
    pub fn pixels(&self) -> &[u32] {
        self.memory.map_or(&[], |memory| {
            // SAFETY: there are as many, for as long as this lives, and any bits are a pixel.
            unsafe { std::slice::from_raw_parts(memory.as_ptr(), self.count) }
        })
    }
}

impl Drop for Shared {
    fn drop(&mut self) {
        // SAFETY: the memory is this one's, and nothing is read from it any more. The other program
        // has usually taken the name away already, so that may fail.
        unsafe {
            if let Some(memory) = self.memory {
                libc::munmap(memory.as_ptr().cast(), self.count * 4);
            }
            libc::shm_unlink(self.name.as_ptr());
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn what_another_writes_is_seen() {
        let name = format!("/rise-test-{}", std::process::id());
        let shared = Shared::new(&name, 5000).expect("memory");
        assert!(Shared::new(&name, 1).is_err(), "a name is only used once");
        assert_eq!(shared.pixels(), [0; 5000]);
        let name = CString::new(name).expect("a name");
        // SAFETY: as the other program does it.
        unsafe {
            let file = libc::shm_open(name.as_ptr(), libc::O_RDWR, 0);
            let access = libc::PROT_READ | libc::PROT_WRITE;
            let memory = libc::mmap(null_mut(), 20_000, access, libc::MAP_SHARED, file, 0);
            assert_ne!(memory, libc::MAP_FAILED);
            libc::close(file);
            memory.cast::<u32>().add(4999).write(7);
            libc::munmap(memory, 20_000);
        }
        assert_eq!(shared.pixels()[4999], 7);
        drop(shared);
        // SAFETY: the name lives through the call.
        assert!(unsafe { libc::shm_open(name.as_ptr(), libc::O_RDWR, 0) } < 0);
    }
}
