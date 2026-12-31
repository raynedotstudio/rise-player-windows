//! What the listener searched for lately, newest first. Kept and shown only while they want to see
//! what they played lately, as it says as much about them.

use std::sync::Mutex;

use serde_json::Value;

use super::spec::RECENT_SEARCHES;
use super::store::Store;
use crate::error::CoreResult;
use crate::tasks::lock;

const SHOWS_RECENT: &str = "Privacy.ShowRecentMedia";
/// One letter is a search that was only begun.
const LEAST_LETTERS: usize = 2;

pub fn recent(settings: &Mutex<Store>) -> Vec<String> {
    read(&lock(settings))
}

/// Puts a search first. One made before moves there, however it was written then.
pub fn record(settings: &Mutex<Store>, search: &str) -> CoreResult<()> {
    let mut store = lock(settings);
    let search = search.split_whitespace().collect::<Vec<_>>().join(" ");
    if !is_shown(&store) || search.chars().count() < LEAST_LETTERS {
        return Ok(());
    }
    let mut all = vec![search];
    all.append(&mut read(&store));
    // The setting leaves out repeats, and the oldest once there are too many.
    store.set(RECENT_SEARCHES, &Value::from(all))
}

/// Forgets one search, or all of them for `None`.
pub fn forget(settings: &Mutex<Store>, search: Option<&str>) -> CoreResult<()> {
    let mut store = lock(settings);
    let Some(search) = search else {
        return store.remove(RECENT_SEARCHES);
    };
    let mut all = read(&store);
    all.retain(|it| it != search);
    store.set(RECENT_SEARCHES, &Value::from(all))
}

fn is_shown(store: &Store) -> bool {
    store.get(SHOWS_RECENT) == Value::Bool(true)
}

fn read(store: &Store) -> Vec<String> {
    let all = is_shown(store).then(|| store.get(RECENT_SEARCHES));
    all.and_then(|all| serde_json::from_value(all).ok())
        .unwrap_or_default()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_latest_searches_are_kept_once_each() {
        let file = std::env::temp_dir().join(format!("rise-searches-{}.json", std::process::id()));
        let _ = std::fs::remove_file(&file);
        let settings = Mutex::new(Store::open(&file).expect("open").0);
        let add = |search: &str| record(&settings, search).expect("recorded");

        assert!(recent(&settings).is_empty());
        for search in ["Queen", "a", " ", "  daft   punk ", "QUEEN"] {
            add(search);
        }
        assert_eq!(recent(&settings), ["QUEEN", "daft punk"]);
        forget(&settings, Some("QUEEN")).expect("forgotten");
        assert_eq!(recent(&settings), ["daft punk"]);
        for n in 0..20 {
            add(&format!("search {n}"));
        }
        let all = recent(&settings);
        assert_eq!((all.len(), all[0].as_str()), (10, "search 19"));

        let show = |show: bool| {
            lock(&settings)
                .set(SHOWS_RECENT, &show.into())
                .expect("set")
        };
        show(false);
        add("secret");
        assert!(recent(&settings).is_empty());
        show(true);
        assert_eq!(recent(&settings)[0], "search 19");
        forget(&settings, None).expect("forgotten");
        assert!(recent(&settings).is_empty());
        let _ = std::fs::remove_file(&file);
    }
}
