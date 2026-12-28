//! Hands memory that nothing is using back to the system. Most of what opening pages and starting
//! songs brings in is not touched again, but Windows leaves it with the app until memory runs
//! short. What is still needed comes back by itself as it is used, which takes a moment, so this
//! goes easy while the listener is doing something. Linux and macOS do this by themselves.

/// Starts looking after the memory, the first time it is called. A video plays without any input,
/// and is told here so that it does not count as nothing going on.
pub fn look_after(is_playing_video: bool) {
    #[cfg(windows)]
    sys::look_after(is_playing_video);
    #[cfg(not(windows))]
    let _ = is_playing_video;
}

/// When to hand memory back. Times are in milliseconds.
#[cfg(any(windows, test))]
mod policy {
    const MB: u64 = 1024 * 1024;
    /// What the app and the browser aim to stay under together.
    const AIM: u64 = 50 * MB;
    /// After a while without input there is no hurry to have anything ready.
    const IDLE_MS: u64 = 5_000;
    const WORTH_RELEASING: u64 = 35 * MB;
    /// A short pause in clicking and scrolling is enough for this much.
    const SHORT_IDLE_MS: u64 = 1_000;
    const PLENTY: u64 = 42 * MB;
    /// With this much it does not wait at all.
    const TOO_MUCH: u64 = 45 * MB;
    const SHORTEST_GAP_MS: u64 = 1_500;
    /// Above the aim, not even a release just before puts it off for longer.
    const SOON_GAP_MS: u64 = 500;
    /// Unless it is back at once each time. Then it is needed, as for a 4K video, and is left alone
    /// for a while.
    const MOST_SOON_IN_A_ROW: u32 = 6;
    const NEEDED_GAP_MS: u64 = 12_000;
    const LONGEST_GAP_MS: u64 = 6_000;

    #[derive(Debug)]
    pub struct Policy {
        last_release: Option<u64>,
        gap: u64,
        soon_in_a_row: u32,
    }

    impl Default for Policy {
        fn default() -> Self {
            Self {
                last_release: None,
                gap: SHORTEST_GAP_MS,
                soon_in_a_row: 0,
            }
        }
    }

    impl Policy {
        /// How much has to be in use for a release now; `None` while it is too soon for any.
        /// `idle` is since the last input.
        pub fn limit(&self, now: u64, idle: u64, is_playing_video: bool) -> Option<u64> {
            let since = self.since(now);
            if since < SOON_GAP_MS {
                return None;
            }
            if is_playing_video || idle < SHORT_IDLE_MS {
                if self.soon_in_a_row >= MOST_SOON_IN_A_ROW && since < NEEDED_GAP_MS {
                    return None;
                }
                return Some(if since < self.gap { AIM } else { TOO_MUCH });
            }
            if since < SHORTEST_GAP_MS {
                return Some(AIM);
            }
            Some(if idle < IDLE_MS {
                PLENTY
            } else {
                WORTH_RELEASING
            })
        }

        /// Memory was released at `now`.
        pub fn released(&mut self, now: u64, idle: u64, is_playing_video: bool) {
            let since = self.since(now);
            if is_playing_video || idle < SHORT_IDLE_MS {
                let is_needed = self.soon_in_a_row >= MOST_SOON_IN_A_ROW;
                let is_soon = since < self.gap && !is_needed;
                self.soon_in_a_row = if is_soon { self.soon_in_a_row + 1 } else { 0 };
                // A little longer each time the memory soon turns out to be needed after all.
                self.gap = if since < self.gap * 2 {
                    (self.gap * 2).min(LONGEST_GAP_MS)
                } else {
                    SHORTEST_GAP_MS
                };
            } else {
                self.soon_in_a_row = 0;
            }
            self.last_release = Some(now);
        }

        fn since(&self, now: u64) -> u64 {
            self.last_release
                .map_or(u64::MAX / 2, |last| now.saturating_sub(last))
        }
    }
}

#[cfg(windows)]
mod sys {
    use std::sync::atomic::{AtomicBool, Ordering};
    use std::sync::Once;
    use std::thread;
    use std::time::{Duration, Instant};

    use windows::Win32::Foundation::{CloseHandle, HANDLE};
    use windows::Win32::System::ProcessStatus::{
        K32EmptyWorkingSet, K32GetProcessMemoryInfo, PROCESS_MEMORY_COUNTERS,
    };
    use windows::Win32::System::SystemInformation::GetTickCount;
    use windows::Win32::System::Threading::{
        OpenProcess, PROCESS_QUERY_INFORMATION, PROCESS_SET_QUOTA,
    };
    use windows::Win32::UI::Input::KeyboardAndMouse::{GetLastInputInfo, LASTINPUTINFO};

    use super::policy::Policy;

    const CHECK_EVERY: Duration = Duration::from_millis(250);

    static IS_PLAYING_VIDEO: AtomicBool = AtomicBool::new(false);

    pub fn look_after(is_playing_video: bool) {
        static START: Once = Once::new();
        IS_PLAYING_VIDEO.store(is_playing_video, Ordering::Relaxed);
        START.call_once(|| {
            // Without the thread the memory simply stays with the app.
            let _ = thread::Builder::new().name("rise-memory".into()).spawn(run);
        });
    }

    fn run() {
        let started = Instant::now();
        let mut policy = Policy::default();
        loop {
            thread::sleep(CHECK_EVERY);
            let now = u64::try_from(started.elapsed().as_millis()).unwrap_or(u64::MAX);
            let is_playing_video = IS_PLAYING_VIDEO.load(Ordering::Relaxed);
            let idle = idle_ms();
            if let Some(limit) = policy.limit(now, idle, is_playing_video) {
                if release_above(limit) {
                    policy.released(now, idle, is_playing_video);
                }
            }
        }
    }

    /// An open process.
    struct Process(HANDLE);

    impl Drop for Process {
        fn drop(&mut self) {
            // SAFETY: the handle is this one's own.
            let _ = unsafe { CloseHandle(self.0) };
        }
    }

    /// Task Manager counts the browser's processes as the app's, and so does this.
    fn release_above(limit: u64) -> bool {
        let mut ids = crate::web::processes();
        ids.push(std::process::id());
        let processes: Vec<Process> = ids
            .into_iter()
            .filter_map(|id| {
                let access = PROCESS_SET_QUOTA | PROCESS_QUERY_INFORMATION;
                // SAFETY: a process that has ended is refused.
                unsafe { OpenProcess(access, false, id) }.ok().map(Process)
            })
            .collect();
        let total: u64 = processes.iter().map(|p| private_working_set(p.0)).sum();
        if total < limit {
            return false;
        }
        for process in &processes {
            // SAFETY: the handle is open.
            let _ = unsafe { K32EmptyWorkingSet(process.0) };
        }
        true
    }

    /// `PROCESS_MEMORY_COUNTERS_EX2`, which the bindings do not have.
    #[repr(C)]
    #[derive(Default)]
    struct Counters {
        size: u32,
        page_faults: u32,
        others: [usize; 8],
        private: usize,
        private_working_set: usize,
        shared_commit: u64,
    }

    /// 0 on versions of Windows that do not tell. Nothing is released there.
    fn private_working_set(process: HANDLE) -> u64 {
        let size = std::mem::size_of::<Counters>() as u32;
        let mut counters = Counters {
            size,
            ..Counters::default()
        };
        let place = std::ptr::from_mut(&mut counters).cast::<PROCESS_MEMORY_COUNTERS>();
        // SAFETY: the counters are as long as is said, and begin as the shorter kind does.
        let known = unsafe { K32GetProcessMemoryInfo(process, place, size) };
        if known.as_bool() {
            counters.private_working_set as u64
        } else {
            0
        }
    }

    fn idle_ms() -> u64 {
        let mut input = LASTINPUTINFO {
            cbSize: std::mem::size_of::<LASTINPUTINFO>() as u32,
            dwTime: 0,
        };
        // SAFETY: `input` says how long it is. The clock wraps, and so does the difference.
        unsafe {
            if GetLastInputInfo(&mut input).as_bool() {
                u64::from(GetTickCount().wrapping_sub(input.dwTime))
            } else {
                0
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::policy::Policy;

    const MB: u64 = 1024 * 1024;

    #[test]
    fn less_is_left_alone_while_the_app_is_not_used() {
        let policy = Policy::default();
        assert_eq!(policy.limit(0, 0, false), Some(45 * MB));
        assert_eq!(policy.limit(0, 2_000, false), Some(42 * MB));
        assert_eq!(policy.limit(0, 9_000, false), Some(35 * MB));
        // A video plays without any input.
        assert_eq!(policy.limit(0, 9_000, true), Some(45 * MB));
    }

    #[test]
    fn a_release_is_not_repeated_at_once() {
        let mut policy = Policy::default();
        policy.released(1_000, 9_000, false);
        assert_eq!(policy.limit(1_400, 9_000, false), None);
        assert_eq!(policy.limit(2_000, 9_000, false), Some(50 * MB));
        assert_eq!(policy.limit(3_000, 9_000, false), Some(35 * MB));
    }

    #[test]
    fn memory_that_is_needed_is_left_for_a_while() {
        let mut policy = Policy::default();
        let mut now = 0;
        for _ in 0..7 {
            policy.released(now, 0, true);
            now += 1_000;
        }
        assert_eq!(policy.limit(now + 3_000, 0, true), None);
        assert!(policy.limit(now + 12_000, 0, true).is_some());
        // Once the listener leaves, it is not needed that much.
        assert!(policy.limit(now + 3_000, 9_000, false).is_some());
    }
}
