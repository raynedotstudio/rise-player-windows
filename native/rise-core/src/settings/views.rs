//! How each library page was last sorted and shown, by names such as `Albums.Year`. They are kept as one
//! setting, and only while the user has them remembered.

use std::collections::BTreeMap;
use std::sync::Mutex;

use serde_json::Value;

use super::store::Store;
use crate::error::CoreResult;
use crate::tasks::lock;

const REMEMBERS: &str = "Hub.RememberViews";
const VIEWS: &str = "Hub.Views";

type Choices = BTreeMap<String, String>;

/// What was chosen under a name. `None` when nothing was, or is not to be remembered.
pub fn chosen(settings: &Mutex<Store>, name: &str) -> Option<String> {
    let store = lock(settings);
    remembers(&store).then(|| read(&store).remove(name))?
}

pub fn choose(settings: &Mutex<Store>, name: &str, value: &str) -> CoreResult<()> {
    let mut store = lock(settings);
    if !remembers(&store) {
        return Ok(());
    }
    let mut choices = read(&store);
    choices.insert(name.to_owned(), value.to_owned());
    let text = serde_json::to_string(&choices).unwrap_or_default();
    store.set(VIEWS, &Value::from(text))
}

fn remembers(store: &Store) -> bool {
    store.get(REMEMBERS) == Value::Bool(true)
}

/// Nothing when it cannot be read.
fn read(store: &Store) -> Choices {
    let text = store.get(VIEWS);
    serde_json::from_str(text.as_str().unwrap_or_default()).unwrap_or_default()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn choices_are_kept_while_they_are_wanted() {
        let file = std::env::temp_dir().join(format!("rise-views-{}.json", std::process::id()));
        let _ = std::fs::remove_file(&file);
        let settings = Mutex::new(Store::open(&file).expect("open").0);
        let put = |key: &str, value: Value| lock(&settings).set(key, &value).expect("set");

        put(REMEMBERS, true.into());
        assert_eq!(chosen(&settings, "Albums.Year"), None);
        choose(&settings, "Albums.Year", "True").expect("choose");
        choose(&settings, "Albums.Size", "Large").expect("choose");
        assert_eq!(chosen(&settings, "Albums.Year").as_deref(), Some("True"));
        // As released versions wrote it.
        let written = lock(&settings).get(VIEWS);
        assert_eq!(written, r#"{"Albums.Size":"Large","Albums.Year":"True"}"#);

        put(REMEMBERS, false.into());
        assert_eq!(chosen(&settings, "Albums.Year"), None);
        choose(&settings, "Albums.Year", "False").expect("choose");
        put(REMEMBERS, true.into());
        assert_eq!(chosen(&settings, "Albums.Year").as_deref(), Some("True"));

        put(VIEWS, "not what it was".into());
        assert_eq!(chosen(&settings, "Albums.Year"), None);
        choose(&settings, "Home.Rows", "True").expect("choose");
        assert_eq!(chosen(&settings, "Home.Rows").as_deref(), Some("True"));
        let _ = std::fs::remove_file(&file);
    }
}
