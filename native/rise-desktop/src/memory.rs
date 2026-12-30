//! Gives memory that the app is done with back to the system.

/// Has the system's own heaps let go of the blocks they keep to hand out again.
pub fn give_back_heaps() {
    #[cfg(windows)]
    {
        use windows::Win32::System::Memory::{HeapOptimizeResources, HeapSetInformation};
        use windows::Win32::System::SystemServices::HEAP_OPTIMIZE_RESOURCES_INFORMATION;
        let how = HEAP_OPTIMIZE_RESOURCES_INFORMATION {
            Version: 1,
            Flags: 0,
        };
        // SAFETY: No heap means all of them, and the size is that of what is pointed to. It only
        // saves memory, so nothing is lost when it does not work.
        let _ = unsafe {
            HeapSetInformation(
                None,
                HeapOptimizeResources,
                Some(std::ptr::from_ref(&how).cast()),
                std::mem::size_of_val(&how),
            )
        };
    }
    #[cfg(all(target_os = "linux", target_env = "gnu"))]
    // SAFETY: It can be called at any time.
    unsafe {
        libc::malloc_trim(0);
    }
    #[cfg(target_os = "macos")]
    {
        extern "C" {
            fn malloc_zone_pressure_relief(zone: *mut std::ffi::c_void, goal: usize) -> usize;
        }
        // SAFETY: No zone means all of them, and no goal as much as there is.
        unsafe { malloc_zone_pressure_relief(std::ptr::null_mut(), 0) };
    }
}

/// Offers the system what the app has read and written so far, most of which is not needed again.
/// What is still in use comes straight back, which takes a moment. Linux and macOS have no such
/// offer for a whole app: they look for what is unused by themselves.
pub fn give_back_pages() {
    #[cfg(windows)]
    {
        use windows::Win32::System::Threading::{GetCurrentProcess, SetProcessWorkingSetSize};
        // SAFETY: It is this process, and these two sizes mean that all of it may go.
        let _ = unsafe { SetProcessWorkingSetSize(GetCurrentProcess(), usize::MAX, usize::MAX) };
    }
}

#[cfg(test)]
mod tests {
    #[test]
    fn what_is_in_use_stays() {
        let kept = vec![7_u8; 1 << 20];
        super::give_back_heaps();
        super::give_back_pages();
        assert!(kept.iter().all(|&byte| byte == 7));
    }
}
