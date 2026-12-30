//! Memory and threads on Linux and macOS.

use std::ffi::{c_void, CString, OsStr};
use std::io::Error;
use std::os::unix::ffi::OsStrExt;
use std::ptr::null_mut;

use super::{Use, Work, STACK_SIZE};

/// Null when there is none. The alignment has to be a power of two.
pub fn allocate(size: usize, alignment: usize) -> *mut c_void {
    let mut memory = null_mut();
    // SAFETY: any size is fine, and so is the alignment once it is that of a pointer.
    let problem = unsafe { libc::posix_memalign(&mut memory, alignment.max(8), size) };
    if problem == 0 {
        memory
    } else {
        null_mut()
    }
}

/// # Safety
/// It has to come from `allocate`, or be null.
pub unsafe fn free(memory: *mut c_void) {
    // SAFETY: as the caller has promised.
    unsafe { libc::free(memory) };
}

/// Whole pages, which can be written.
pub fn reserve(size: usize) -> Result<*mut u8, String> {
    // SAFETY: this asks for new memory.
    let memory = unsafe {
        libc::mmap(
            null_mut(),
            size,
            libc::PROT_READ | libc::PROT_WRITE,
            libc::MAP_PRIVATE | libc::MAP_ANON,
            -1,
            0,
        )
    };
    if memory == libc::MAP_FAILED {
        Err("There is no memory for Magnetosphere.".into())
    } else {
        Ok(memory.cast())
    }
}

/// # Safety
/// It has to come from `reserve` with this size, and not be used any more.
pub unsafe fn release(memory: *mut u8, size: usize) {
    // SAFETY: as the caller has promised.
    unsafe { libc::munmap(memory.cast(), size) };
}

/// # Safety
/// The memory has to come from `reserve`, with nothing using it in a way that is being ruled out.
pub unsafe fn protect(from: *mut u8, size: usize, to: Use) -> Result<(), String> {
    let to = match to {
        Use::Read => libc::PROT_READ,
        Use::Run => libc::PROT_READ | libc::PROT_EXEC,
    };
    // SAFETY: as the caller has promised.
    if unsafe { libc::mprotect(from.cast(), size, to) } == 0 {
        Ok(())
    } else {
        Err(Error::last_os_error().to_string())
    }
}

/// The memory that `rise-visual` made under this name, for as long as the program runs. Its name is
/// taken away, so that nothing is left behind however either program ends.
pub fn open_shared(name: &OsStr, size: usize) -> Result<*mut u32, String> {
    let name = CString::new(name.as_bytes()).map_err(|error| error.to_string())?;
    // SAFETY: the name lives through the calls, and the memory stays without the file and the name.
    unsafe {
        let file = libc::shm_open(name.as_ptr(), libc::O_RDWR, 0);
        if file < 0 {
            return Err(Error::last_os_error().to_string());
        }
        let access = libc::PROT_READ | libc::PROT_WRITE;
        let memory = libc::mmap(null_mut(), size, access, libc::MAP_SHARED, file, 0);
        let problem = Error::last_os_error();
        libc::close(file);
        libc::shm_unlink(name.as_ptr());
        if memory == libc::MAP_FAILED {
            Err(problem.to_string())
        } else {
            Ok(memory.cast())
        }
    }
}

/// All of a stack can be used from the start here, so any thread will do.
pub fn on_a_whole_stack(work: Work) -> Result<(), String> {
    let thread = std::thread::Builder::new().stack_size(STACK_SIZE);
    let thread = thread.spawn(work).map_err(|error| error.to_string())?;
    let done = thread.join();
    done.unwrap_or_else(|_| Err("Magnetosphere stopped.".into()))
}
