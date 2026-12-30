//! How much threads matter to the system.

/// Has this thread wait for those that matter more, such as the ones that draw the page and play the
/// music. Does nothing where the system does not allow it.
pub fn give_way() {
    #[cfg(windows)]
    {
        use windows::Win32::System::Threading::{
            GetCurrentThread, SetThreadPriority, THREAD_PRIORITY_BELOW_NORMAL,
        };
        // SAFETY: a plain call for the thread itself.
        let _ = unsafe { SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_BELOW_NORMAL) };
    }
    #[cfg(target_os = "linux")]
    // SAFETY: a plain call. On Linux 0 is this thread only, and not the process.
    let _ = unsafe { libc::setpriority(libc::PRIO_PROCESS, 0, 5) };
    #[cfg(target_os = "macos")]
    // SAFETY: a plain call for the thread itself.
    let _ = unsafe { libc::pthread_set_qos_class_self_np(libc::qos_class_t::QOS_CLASS_UTILITY, 0) };
}
