//! A stack for code that was made for macOS.

use std::ffi::c_void;
use std::sync::Mutex;

use windows::Win32::Foundation::CloseHandle;
use windows::Win32::System::Threading::{
    CreateThread, WaitForSingleObject, INFINITE, THREAD_CREATION_FLAGS,
};

const SIZE: usize = 4 << 20;

type Work = fn() -> Result<(), String>;

struct Order {
    work: Work,
    done: Mutex<Option<Result<(), String>>>,
}

/// Runs something on a stack that is there from the start. Usually Windows adds to a stack page by
/// page, and wants code to touch each of them in turn, which code for macOS does not. The threads of
/// the standard library cannot do without that. What is never used of it takes no memory.
pub fn on_a_whole_stack(work: Work) -> Result<(), String> {
    let order = Order {
        work,
        done: Mutex::new(None),
    };
    // SAFETY: the order is there until the thread has ended.
    unsafe {
        let from = std::ptr::from_ref(&order).cast();
        let flags = THREAD_CREATION_FLAGS(0);
        let thread = CreateThread(None, SIZE, Some(run), Some(from), flags, None)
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
            Err(format!("{far}, {}", start - end >= SIZE))
        });
        assert_eq!(done, Err("7, true".to_owned()));
        assert!(on_a_whole_stack(|| panic!("on purpose")).is_err());
    }
}
