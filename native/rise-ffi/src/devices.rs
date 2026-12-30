//! Watches for devices, for the listeners that ask.

use std::collections::HashMap;
use std::path::Path;
use std::sync::atomic::{AtomicU32, Ordering};
use std::sync::{Arc, Mutex, OnceLock};
use std::time::Duration;

use rise_core::devices::details::Details;
use rise_core::CoreError;
use rise_system::devices::watch::{Now, Places, Watch};

use crate::abi::lock;

/// How long a question for changes can wait for one.
const LIMIT: Duration = Duration::from_secs(20);

fn watches() -> &'static Mutex<HashMap<u32, Arc<Watch>>> {
    static WATCHES: OnceLock<Mutex<HashMap<u32, Arc<Watch>>>> = OnceLock::new();
    WATCHES.get_or_init(Mutex::default)
}

/// Starts, and gives the number the other functions know it by.
pub fn start(places: Places) -> Result<u32, CoreError> {
    static NUMBER: AtomicU32 = AtomicU32::new(1);
    let watch = Watch::start(places)?;
    let number = NUMBER.fetch_add(1, Ordering::Relaxed);
    lock(watches()).insert(number, Arc::new(watch));
    Ok(number)
}

fn watch(number: u32) -> Option<Arc<Watch>> {
    lock(watches()).get(&number).cloned()
}

/// The devices, once they differ from those of a version, or after a while. `None` once it is
/// stopped.
pub fn after(number: u32, version: u64) -> Option<Now> {
    watch(number)?.after(version, LIMIT)
}

pub fn eject(number: u32, id: &str) -> bool {
    watch(number).is_some_and(|watch| watch.eject(id))
}

pub fn rename(number: u32, id: &str, name: &str) -> bool {
    watch(number).is_some_and(|watch| watch.rename(id, name))
}

/// What the page of an Apple device shows. `None` when it is gone.
pub fn details(number: u32, id: &str, wallpapers: &Path) -> Option<Arc<Details>> {
    watch(number)?.details(id, wallpapers)
}

pub fn stop(number: u32) {
    // Whoever waits for it still has it.
    if let Some(watch) = lock(watches()).remove(&number) {
        watch.stop();
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_watch_is_known_until_it_is_stopped() {
        let places = r#"{"libraries":"","icons":""}"#;
        let places = serde_json::from_str(places).expect("places");
        let number = start(places).expect("started");
        let now = after(number, 0).expect("goes on");
        assert!(now.version > 0);
        assert!(!eject(number, "none"));
        assert!(!rename(number, "none", "a"));
        assert!(details(number, "none", Path::new("")).is_none());
        stop(number);
        assert!(after(number, now.version).is_none());
    }
}
