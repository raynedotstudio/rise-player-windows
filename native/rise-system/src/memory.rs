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

/// When to hand memory back, and how much. Times are in milliseconds.
#[cfg(any(windows, test))]
mod policy {
    const MB: u64 = 1024 * 1024;
    /// The app and the browser stay under 100 MB together. They can take some more before the next
    /// look, so nothing puts this one off. Only a little goes at a time, as anything taken that is
    /// still needed has to come back, and that shows while scrolling.
    const TOO_MUCH: u64 = 90 * MB;
    const TOO_MUCH_LEAVES: u64 = 86 * MB;
    /// A video takes memory in larger pieces, and gets less of it.
    const VIDEO_TOO_MUCH: u64 = 82 * MB;
    const VIDEO_TOO_MUCH_LEAVES: u64 = 76 * MB;
    /// Close enough to too much to look more often.
    const NEAR: u64 = 70 * MB;
    const SHORTEST_GAP_MS: u64 = 1_500;
    const LONGEST_GAP_MS: u64 = 12_000;
    /// After a while without input there is no hurry to have anything ready.
    const IDLE_MS: u64 = 5_000;
    const IDLE: u64 = 50 * MB;
    const IDLE_LEAVES: u64 = 42 * MB;
    /// What Windows itself holds the processes to, however fast they take more between two looks.
    const MOST: u64 = 94 * MB;
    const VIDEO_MOST: u64 = 88 * MB;

    #[derive(Debug)]
    pub struct Policy {
        last_release: Option<u64>,
        gap: u64,
    }

    impl Default for Policy {
        fn default() -> Self {
            Self {
                last_release: None,
                gap: SHORTEST_GAP_MS,
            }
        }
    }

    impl Policy {
        /// How much of the memory in use to keep; `None` while there is no need to release any.
        /// `idle` is since the last input.
        pub fn keep(
            &mut self,
            used: u64,
            now: u64,
            idle: u64,
            is_playing_video: bool,
        ) -> Option<u64> {
            let since = self
                .last_release
                .map_or(u64::MAX / 2, |last| now.saturating_sub(last));
            let is_idle = idle >= IDLE_MS && !is_playing_video;
            let (too_much, leaves) = if is_playing_video {
                (VIDEO_TOO_MUCH, VIDEO_TOO_MUCH_LEAVES)
            } else {
                (TOO_MUCH, TOO_MUCH_LEAVES)
            };
            let keep = if used >= too_much {
                leaves
            } else if since < self.gap {
                return None;
            } else if is_idle && used >= IDLE {
                IDLE_LEAVES
            } else {
                return None;
            };
            // Twice as long each time the memory soon turns out to be needed after all.
            self.gap = if since < self.gap * 2 {
                (self.gap * 2).min(LONGEST_GAP_MS)
            } else {
                SHORTEST_GAP_MS
            };
            self.last_release = Some(now);
            Some(keep)
        }

        /// How much more the app may take until the next look, and then each of the `others`.
        pub fn room(used: u64, others: u64, is_playing_video: bool) -> (u64, u64) {
            let most = if is_playing_video { VIDEO_MOST } else { MOST };
            let left = most.saturating_sub(used);
            match (left / 2).checked_div(others) {
                Some(each) => (left / 2, each),
                None => (left, 0),
            }
        }

        /// How long until the next look, which is soon while there is little room left.
        pub fn next_look(used: u64) -> u64 {
            if used >= NEAR {
                15
            } else {
                100
            }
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
    use windows::Win32::System::Memory::{
        SetProcessWorkingSetSizeEx, QUOTA_LIMITS_HARDWS_MAX_ENABLE,
        QUOTA_LIMITS_HARDWS_MIN_DISABLE, SETPROCESSWORKINGSETSIZEEX_FLAGS,
    };
    use windows::Win32::System::ProcessStatus::{K32GetProcessMemoryInfo, PROCESS_MEMORY_COUNTERS};
    use windows::Win32::System::SystemInformation::GetTickCount;
    use windows::Win32::System::Threading::{
        GetProcessWorkingSetSize, OpenProcess, PROCESS_QUERY_INFORMATION, PROCESS_SET_QUOTA,
    };
    use windows::Win32::UI::Input::KeyboardAndMouse::{GetLastInputInfo, LASTINPUTINFO};

    use super::policy::Policy;

    /// The least memory a process can be left with, for the shared part that is not counted.
    const LEAST: usize = 4 * 1024 * 1024;
    /// What is released is partly shared with other programs, so once is not always enough.
    const MOST_ROUNDS: u32 = 4;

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
            let processes = open_processes();
            let used = processes.iter().map(|p| in_use(p.0).private).sum();
            let now = u64::try_from(started.elapsed().as_millis()).unwrap_or(u64::MAX);
            let is_playing_video = IS_PLAYING_VIDEO.load(Ordering::Relaxed);
            if let Some(keep) = policy.keep(used, now, idle_ms(), is_playing_video) {
                release(&processes, used, keep);
            }
            limit(&processes, is_playing_video);
            drop(processes);
            thread::sleep(Duration::from_millis(Policy::next_look(used)));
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
    fn open_processes() -> Vec<Process> {
        let mut ids = crate::web::processes();
        ids.push(std::process::id());
        ids.into_iter()
            .filter_map(|id| {
                let access = PROCESS_SET_QUOTA | PROCESS_QUERY_INFORMATION;
                // SAFETY: a process that has ended is refused.
                unsafe { OpenProcess(access, false, id) }.ok().map(Process)
            })
            .collect()
    }

    /// Lets every process take its part of what is left and no more. One that needs more then gives
    /// up what it has not used for the longest, which is slower but never too much.
    fn limit(processes: &[Process], is_playing_video: bool) {
        let in_use: Vec<InUse> = processes.iter().map(|p| in_use(p.0)).collect();
        let used = in_use.iter().map(|one| one.private).sum();
        // The app is the last one.
        let others = processes.len().saturating_sub(1);
        let (own, other) = Policy::room(used, others as u64, is_playing_video);
        for (index, (process, now)) in processes.iter().zip(&in_use).enumerate() {
            let room = if index == others { own } else { other };
            let room = usize::try_from(room).unwrap_or(usize::MAX);
            // Nothing is known about a process on versions of Windows that do not tell.
            if now.private > 0 {
                set_most(process.0, now.all.saturating_add(room).max(LEAST));
            }
        }
    }

    /// Each process gives up its share of what is too much.
    fn release(processes: &[Process], used: u64, keep: u64) {
        for process in processes {
            let share = in_use(process.0).private.saturating_mul(keep) / used.max(1);
            for _ in 0..MOST_ROUNDS {
                let now = in_use(process.0);
                if now.private <= share || !shrink(process.0, now.all, now.private - share) {
                    break;
                }
            }
        }
    }

    /// Takes away the memory that was not used for the longest, which nothing misses. Emptying the
    /// process instead would stop it for as long as it takes to get back all that it is using.
    fn shrink(process: HANDLE, all: usize, excess: u64) -> bool {
        let excess = usize::try_from(excess).unwrap_or(usize::MAX);
        let most = all.saturating_sub(excess).max(LEAST);
        if most >= all {
            return false;
        }
        set_most(process, most)
    }

    fn set_most(process: HANDLE, most: usize) -> bool {
        let (mut least, mut usual_most) = (0, 0);
        // SAFETY: the handle is open, and the places are there to be written to.
        unsafe {
            GetProcessWorkingSetSize(process, &mut least, &mut usual_most).is_ok()
                && SetProcessWorkingSetSizeEx(
                    process,
                    least.min(LEAST / 2),
                    most,
                    SETPROCESSWORKINGSETSIZEEX_FLAGS(
                        QUOTA_LIMITS_HARDWS_MAX_ENABLE.0 | QUOTA_LIMITS_HARDWS_MIN_DISABLE.0,
                    ),
                )
                .is_ok()
        }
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

    struct InUse {
        /// With what it shares with other programs, such as the code of Windows itself.
        all: usize,
        /// 0 on versions of Windows that do not tell. Nothing is released there.
        private: u64,
    }

    fn in_use(process: HANDLE) -> InUse {
        let size = std::mem::size_of::<Counters>() as u32;
        let mut counters = Counters {
            size,
            ..Counters::default()
        };
        let place = std::ptr::from_mut(&mut counters).cast::<PROCESS_MEMORY_COUNTERS>();
        // SAFETY: the counters are as long as is said, and begin as the shorter kind does.
        let known = unsafe { K32GetProcessMemoryInfo(process, place, size) };
        if known.as_bool() {
            InUse {
                all: counters.others[1],
                private: counters.private_working_set as u64,
            }
        } else {
            InUse { all: 0, private: 0 }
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
    fn it_never_waits_with_too_much() {
        let mut policy = Policy::default();
        for now in (0..5_000).step_by(50) {
            assert_eq!(policy.keep(95 * MB, now, 0, true), Some(76 * MB));
            assert_eq!(policy.keep(95 * MB, now, 0, false), Some(86 * MB));
        }
        assert!(Policy::next_look(80 * MB) < Policy::next_look(40 * MB));
    }

    #[test]
    fn everything_together_stays_under_the_most() {
        for used in [40 * MB, 90 * MB, 120 * MB] {
            for others in 0..9 {
                let (own, other) = Policy::room(used, others, false);
                assert!(used + own + other * others <= (94 * MB).max(used));
            }
        }
        assert_eq!(Policy::room(48 * MB, 5, true), (20 * MB, 4 * MB));
    }

    #[test]
    fn what_is_in_use_is_left_alone() {
        let mut policy = Policy::default();
        assert_eq!(policy.keep(80 * MB, 0, 0, false), None);
        // Less is kept while the app is not used. A video plays without any input.
        assert_eq!(policy.keep(60 * MB, 60_000, 9_000, true), None);
        assert_eq!(policy.keep(60 * MB, 60_000, 9_000, false), Some(42 * MB));
        assert_eq!(policy.keep(45 * MB, 120_000, 9_000, false), None);
    }

    #[test]
    fn memory_that_is_needed_after_all_is_left_for_longer() {
        let mut policy = Policy::default();
        let releases: Vec<u64> = (0..60_000)
            .step_by(100)
            .filter(|now| policy.keep(60 * MB, *now, 9_000, false).is_some())
            .collect();
        assert_eq!(releases[..4], [0, 1_500, 4_500, 10_500]);
        assert!(releases.len() < 10);
    }
}
