//! Whether the computer has internet access, so what only adds to a page is not looked for without
//! it. Reading the answer never waits: the system is asked on a thread of its own, at first use and
//! whenever the network changes.

use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Mutex, Once, PoisonError};

#[cfg(windows)]
#[path = "windows.rs"]
mod sys;
#[cfg(not(windows))]
#[path = "routes.rs"]
mod sys;

type Follower = Box<dyn Fn(bool) + Send>;

/// It is there until the system says otherwise. A lookup made too early only fails the way any can.
static IS_ONLINE: AtomicBool = AtomicBool::new(true);
/// Changes can come together. They are asked about one at a time, so the last answer is the newest.
static FOLLOWERS: Mutex<Vec<Follower>> = Mutex::new(Vec::new());
static WATCH: Once = Once::new();

pub fn is_online() -> bool {
    WATCH.call_once(|| {
        // Without the thread it stays online, which is no reason to fail.
        let _ = std::thread::Builder::new()
            .name("Rise network".into())
            .stack_size(128 * 1024)
            .spawn(|| sys::watch(refresh));
    });
    IS_ONLINE.load(Ordering::Relaxed)
}

/// Tells `follower` the answer now, and on another thread each time the system was asked again.
pub fn follow(follower: impl Fn(bool) + Send + 'static) {
    let mut followers = FOLLOWERS.lock().unwrap_or_else(PoisonError::into_inner);
    follower(is_online());
    followers.push(Box::new(follower));
}

fn refresh() {
    let followers = FOLLOWERS.lock().unwrap_or_else(PoisonError::into_inner);
    // The system can fail to say while the network changes. Lookups then find out for themselves.
    let is_online = sys::ask().unwrap_or(true);
    IS_ONLINE.store(is_online, Ordering::Relaxed);
    for follower in followers.iter() {
        follower(is_online);
    }
}

#[cfg(test)]
mod tests {
    use std::sync::mpsc::channel;
    use std::time::Duration;

    use super::*;

    #[test]
    fn a_follower_is_told_at_once_and_when_the_system_has_answered() {
        let (tell, told) = channel();
        follow(move |is_online| {
            let _ = tell.send(is_online);
        });
        assert!(told.try_recv().is_ok());
        assert!(told.recv_timeout(Duration::from_secs(10)).is_ok());
    }
}
