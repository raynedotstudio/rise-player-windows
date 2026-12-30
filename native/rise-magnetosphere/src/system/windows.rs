//! Memory and threads on Windows.

use std::ffi::{c_void, OsStr};
use std::sync::Mutex;

use windows::core::HSTRING;
use windows::Win32::Foundation::{CloseHandle, HANDLE};
use windows::Win32::System::Memory::{
    MapViewOfFile, OpenFileMappingW, VirtualAlloc, VirtualFree, VirtualProtect, FILE_MAP_WRITE,
    MEM_COMMIT, MEM_RELEASE, MEM_RESERVE, PAGE_EXECUTE_READ, PAGE_PROTECTION_FLAGS, PAGE_READONLY,
    PAGE_READWRITE,
};
use windows::Win32::System::Threading::{
    CreateThread, WaitForSingleObject, INFINITE, THREAD_CREATION_FLAGS,
};

use super::{Use, Work, STACK_SIZE};

extern "C" {
    fn _aligned_malloc(size: usize, alignment: usize) -> *mut c_void;
    fn _aligned_free(memory: *mut c_void);
}

/// Null when there is none. The alignment has to be a power of two.
pub fn allocate(size: usize, alignment: usize) -> *mut c_void {
    // SAFETY: any size is fine, and so is the alignment.
    unsafe { _aligned_malloc(size, alignment) }
}

/// # Safety
/// It has to come from `allocate`, or be null.
pub unsafe fn free(memory: *mut c_void) {
    // SAFETY: as the caller has promised.
    unsafe { _aligned_free(memory) };
}

/// Whole pages, which can be written.
pub fn reserve(size: usize) -> Result<*mut u8, String> {
    // SAFETY: this asks for new memory.
    let memory = unsafe { VirtualAlloc(None, size, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE) };
    if memory.is_null() {
        Err("There is no memory for Magnetosphere.".into())
    } else {
        Ok(memory.cast())
    }
}

/// # Safety
/// It has to come from `reserve` with this size, and not be used any more.
pub unsafe fn release(memory: *mut u8, _: usize) {
    // SAFETY: as the caller has promised.
    let _ = unsafe { VirtualFree(memory.cast(), 0, MEM_RELEASE) };
}

/// # Safety
/// The memory has to come from `reserve`, with nothing using it in a way that is being ruled out.
pub unsafe fn protect(from: *mut u8, size: usize, to: Use) -> Result<(), String> {
    let to = match to {
        Use::Read => PAGE_READONLY,
        Use::Run => PAGE_EXECUTE_READ,
    };
    let mut before = PAGE_PROTECTION_FLAGS::default();
    // SAFETY: as the caller has promised.
    unsafe { VirtualProtect(from.cast::<c_void>(), size, to, &mut before) }
        .map_err(|error| error.message())
}

/// The memory that `rise-visual` made under this name, for as long as the program runs.
pub fn open_shared(name: &OsStr, size: usize) -> Result<*mut u32, String> {
    // SAFETY: the name lives through the call, and the memory stays for as long as the program.
    let view = unsafe {
        let memory: HANDLE = OpenFileMappingW(FILE_MAP_WRITE.0, false, &HSTRING::from(name))
            .map_err(|error| error.message())?;
        MapViewOfFile(memory, FILE_MAP_WRITE, 0, 0, size)
    };
    if view.Value.is_null() {
        Err("There is no memory to leave pictures in.".into())
    } else {
        Ok(view.Value.cast())
    }
}

struct Order {
    work: Work,
    done: Mutex<Option<Result<(), String>>>,
}

/// Usually Windows adds to a stack page by page, and wants code to touch each of them in turn, which
/// code for macOS does not. The threads of the standard library cannot do without that. What is
/// never used of it takes no memory.
pub fn on_a_whole_stack(work: Work) -> Result<(), String> {
    let order = Order {
        work,
        done: Mutex::new(None),
    };
    // SAFETY: the order is there until the thread has ended.
    unsafe {
        let from = std::ptr::from_ref(&order).cast();
        let flags = THREAD_CREATION_FLAGS(0);
        let thread = CreateThread(None, STACK_SIZE, Some(run), Some(from), flags, None)
            .map_err(|error| error.message())?;
        WaitForSingleObject(thread, INFINITE);
        let _ = CloseHandle(thread);
    }
    let done = order.done.into_inner().ok().flatten();
    done.unwrap_or_else(|| Err("Magnetosphere stopped.".into()))
}

unsafe extern "system" fn run(order: *mut c_void) -> u32 {
    // SAFETY: `on_a_whole_stack` waits for this to end, and only reads the order after that.
    let order = unsafe { &*order.cast_const().cast::<Order>() };
    if let Ok(done) = std::panic::catch_unwind(order.work) {
        if let Ok(mut place) = order.done.lock() {
            *place = Some(done);
        }
    }
    0
}

#[cfg(test)]
mod tests {
    use super::*;
    use windows::Win32::System::Threading::GetCurrentThreadStackLimits;

    #[test]
    fn all_of_the_stack_is_there_from_the_start() {
        let done = on_a_whole_stack(|| {
            let (mut end, mut start) = (0, 0);
            // SAFETY: this is in the stack, but so far down that nothing is there yet.
            let far = unsafe {
                GetCurrentThreadStackLimits(&mut end, &mut start);
                let far = std::ptr::with_exposed_provenance_mut::<u8>(end + (64 << 10));
                far.write_volatile(7);
                far.read_volatile()
            };
            Err(format!("{far}, {}", start - end >= STACK_SIZE))
        });
        assert_eq!(done, Err("7, true".to_owned()));
    }
}
