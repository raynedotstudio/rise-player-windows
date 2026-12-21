//! The settings file: one JSON object, rewritten atomically on every change.

use std::collections::BTreeMap;
use std::fs;
use std::path::{Path, PathBuf};

use serde_json::Value;

use super::spec::{
    distinct, spec_for, Spec, LEGACY_FOLDER_KEYS, LIBRARY_FOLDERS, MAX_RESUME_POSITIONS,
    RESUME_POSITIONS,
};
use crate::error::{CoreError, CoreResult};
use crate::playback::session::{resume_update, ResumeUpdate};

/// How a store came to be open.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Opened {
    /// The file was read.
    Existing,
    /// There was no file yet: the shell may import settings from an earlier store.
    New,
    /// The file could not be read; it was set aside as `<name>.bad` and the store starts empty.
    Recovered,
}

/// Persistent settings. Reads apply each key's rules (see [`spec`](super::spec)); writes save the
/// whole file through a temporary file, so a crash never leaves it half written.
#[derive(Debug)]
pub struct Store {
    path: PathBuf,
    values: BTreeMap<String, Value>,
}

impl Store {
    /// Opens the store at `path`, creating its folder if needed. A file that is not a JSON
    /// object is set aside rather than failing, so a damaged file never stops the app starting.
    pub fn open(path: &Path) -> CoreResult<(Self, Opened)> {
        if let Some(dir) = path.parent() {
            fs::create_dir_all(dir).map_err(|e| CoreError::io(dir, e))?;
        }
        let (values, opened) = match fs::read(path) {
            Ok(bytes) => match serde_json::from_slice::<BTreeMap<String, Value>>(&bytes) {
                Ok(values) => (values, Opened::Existing),
                Err(_) => {
                    let bad = path.with_extension("json.bad");
                    fs::rename(path, &bad).map_err(|e| CoreError::io(path, e))?;
                    (BTreeMap::new(), Opened::Recovered)
                }
            },
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => (BTreeMap::new(), Opened::New),
            Err(e) => return Err(CoreError::io(path, e)),
        };
        Ok((
            Self {
                path: path.to_owned(),
                values,
            },
            opened,
        ))
    }

    /// The value for `key` under its rules: the default when nothing usable is stored. Keys
    /// without rules read back as stored, or `Null`.
    pub fn get(&self, key: &str) -> Value {
        let stored = self.values.get(key);
        match spec_for(key) {
            Some(Spec::ResumeMap) => stored.cloned().unwrap_or(Value::Null),
            Some(spec) => stored
                .and_then(|v| spec.normalise(v))
                .unwrap_or_else(|| spec.default_value()),
            None => stored.cloned().unwrap_or(Value::Null),
        }
    }

    /// Whether anything is stored for `key`.
    pub fn contains(&self, key: &str) -> bool {
        self.values.contains_key(key)
    }

    /// Stores `value` under `key` after applying the key's rules. A value of the wrong shape for
    /// a known key is refused; keys without rules accept booleans, numbers and text.
    pub fn set(&mut self, key: &str, value: &Value) -> CoreResult<()> {
        let stored = Self::accept(key, value)?;
        if self.values.get(key) == Some(&stored) {
            return Ok(());
        }
        self.values.insert(key.to_owned(), stored);
        self.save()
    }

    /// Forgets `key`, so it reads as its default.
    pub fn remove(&mut self, key: &str) -> CoreResult<()> {
        if self.values.remove(key).is_some() {
            self.save()?;
        }
        Ok(())
    }

    /// Adds `items` to a list setting, skipping ones already there (compared without regard to
    /// case).
    pub fn list_add(&mut self, key: &str, items: &[String]) -> CoreResult<()> {
        let mut list = self.list(key)?;
        list.extend(items.iter().cloned());
        self.set(key, &Value::from(list))
    }

    /// Removes `items` from a list setting (compared without regard to case).
    pub fn list_remove(&mut self, key: &str, items: &[String]) -> CoreResult<()> {
        let gone: std::collections::HashSet<String> =
            items.iter().map(|i| i.to_lowercase()).collect();
        let list: Vec<String> = self
            .list(key)?
            .into_iter()
            .filter(|i| !gone.contains(&i.to_lowercase()))
            .collect();
        if list.is_empty() {
            return self.remove(key);
        }
        self.set(key, &Value::from(list))
    }

    /// Copies settings from an earlier store, for keys not already set. Values that do not fit
    /// a key's rules are skipped. Music and video folder lists from older builds are merged into
    /// the library folders. Returns how many keys were imported.
    pub fn import(&mut self, values: &BTreeMap<String, Value>) -> CoreResult<usize> {
        let mut imported = 0;
        for (key, value) in values {
            if LEGACY_FOLDER_KEYS.contains(&key.as_str()) || self.values.contains_key(key) {
                continue;
            }
            let accepted = if key == RESUME_POSITIONS {
                value.as_str().map(parse_legacy_resume)
            } else {
                Self::accept(key, value).ok()
            };
            if let Some(stored) = accepted {
                self.values.insert(key.clone(), stored);
                imported += 1;
            }
        }
        let legacy: Vec<&Value> = LEGACY_FOLDER_KEYS
            .iter()
            .filter_map(|k| values.get(*k))
            .collect();
        if !legacy.is_empty() {
            let mut folders = self.list(LIBRARY_FOLDERS)?;
            for value in legacy {
                if let Some(Value::Array(list)) =
                    spec_for(LIBRARY_FOLDERS).and_then(|s| s.normalise(value))
                {
                    folders.extend(list.iter().filter_map(|v| v.as_str().map(str::to_owned)));
                }
            }
            self.values.insert(
                LIBRARY_FOLDERS.to_owned(),
                Value::from(distinct(folders.iter().map(String::as_str))),
            );
            imported += 1;
        }
        if imported > 0 {
            self.save()?;
        }
        Ok(imported)
    }

    /// The stored resume position for `path`, compared without regard to case.
    pub fn resume_get(&self, path: &str) -> Option<i64> {
        self.resume_entries()
            .into_iter()
            .find(|(p, _)| same(p, path))
            .map(|(_, ms)| ms)
    }

    /// Applies a playback tick to `path`'s resume position (see
    /// [`resume_update`](crate::playback::session::resume_update)). The most recently updated
    /// file is kept last, and only the newest [`MAX_RESUME_POSITIONS`] are kept. Returns whether
    /// anything changed.
    pub fn resume_update(
        &mut self,
        path: &str,
        position_ms: i64,
        duration_ms: i64,
    ) -> CoreResult<bool> {
        if path.is_empty() || duration_ms <= 0 {
            return Ok(false);
        }
        let mut entries = self.resume_entries();
        let stored = entries.iter().position(|(p, _)| same(p, path));
        match resume_update(position_ms, duration_ms, stored.map(|i| entries[i].1)) {
            ResumeUpdate::Keep => return Ok(false),
            ResumeUpdate::Clear => {
                if let Some(i) = stored {
                    entries.remove(i);
                }
            }
            ResumeUpdate::Store => {
                if let Some(i) = stored {
                    entries.remove(i);
                }
                entries.push((path.to_owned(), position_ms));
                let excess = entries.len().saturating_sub(MAX_RESUME_POSITIONS);
                entries.drain(..excess);
            }
        }
        self.store_resume(entries)?;
        Ok(true)
    }

    /// Forgets `path`'s resume position, or every position when `path` is `None`.
    pub fn resume_clear(&mut self, path: Option<&str>) -> CoreResult<()> {
        match path {
            None => self.remove(RESUME_POSITIONS),
            Some(path) => {
                let mut entries = self.resume_entries();
                let before = entries.len();
                entries.retain(|(p, _)| !same(p, path));
                if entries.len() == before {
                    return Ok(());
                }
                self.store_resume(entries)
            }
        }
    }

    fn resume_entries(&self) -> Vec<(String, i64)> {
        match self.values.get(RESUME_POSITIONS) {
            Some(Value::Array(entries)) => entries
                .iter()
                .filter_map(|e| Some((e.get(0)?.as_str()?.to_owned(), e.get(1)?.as_i64()?)))
                .collect(),
            _ => Vec::new(),
        }
    }

    fn store_resume(&mut self, entries: Vec<(String, i64)>) -> CoreResult<()> {
        let value = Value::from(
            entries
                .into_iter()
                .map(|(p, ms)| Value::from(vec![Value::from(p), Value::from(ms)]))
                .collect::<Vec<_>>(),
        );
        self.values.insert(RESUME_POSITIONS.to_owned(), value);
        self.save()
    }

    fn list(&self, key: &str) -> CoreResult<Vec<String>> {
        match spec_for(key) {
            Some(Spec::List { .. }) => Ok(match self.values.get(key) {
                Some(Value::Array(items)) => items
                    .iter()
                    .filter_map(|v| v.as_str().map(str::to_owned))
                    .collect(),
                _ => Vec::new(),
            }),
            _ => Err(CoreError::InvalidArgument(format!(
                "{key} is not a list setting"
            ))),
        }
    }

    fn accept(key: &str, value: &Value) -> CoreResult<Value> {
        let refused =
            || CoreError::InvalidArgument(format!("{value} does not fit the setting {key}"));
        match spec_for(key) {
            Some(Spec::ResumeMap) => Err(CoreError::InvalidArgument(format!(
                "{key} changes only through the resume calls"
            ))),
            Some(spec) => spec.normalise(value).ok_or_else(refused),
            None if value.is_boolean() || value.is_number() || value.is_string() => {
                Ok(value.clone())
            }
            None => Err(refused()),
        }
    }

    fn save(&self) -> CoreResult<()> {
        let json = serde_json::to_vec_pretty(&self.values)
            .map_err(|e| CoreError::parse("settings", &e))?;
        let temp = self.path.with_extension("json.tmp");
        fs::write(&temp, json).map_err(|e| CoreError::io(&temp, e))?;
        fs::rename(&temp, &self.path).map_err(|e| CoreError::io(&self.path, e))
    }
}

fn same(a: &str, b: &str) -> bool {
    a.to_lowercase() == b.to_lowercase()
}

/// Reads resume positions stored by earlier builds as `path\tmilliseconds` lines.
fn parse_legacy_resume(raw: &str) -> Value {
    let entries: Vec<Value> = raw
        .lines()
        .filter_map(|line| {
            let (path, ms) = line.rsplit_once('\t')?;
            let ms: i64 = ms.parse().ok()?;
            (!path.is_empty()).then(|| Value::from(vec![Value::from(path), Value::from(ms)]))
        })
        .collect();
    let excess = entries.len().saturating_sub(MAX_RESUME_POSITIONS);
    Value::from(entries[excess..].to_vec())
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    struct Temp(PathBuf);

    impl Temp {
        fn new(name: &str) -> Self {
            let dir =
                std::env::temp_dir().join(format!("rise-settings-{name}-{}", std::process::id()));
            let _ = fs::remove_dir_all(&dir);
            Self(dir)
        }

        fn file(&self) -> PathBuf {
            self.0.join("settings.json")
        }
    }

    impl Drop for Temp {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }

    #[test]
    fn values_persist_and_read_through_their_rules() {
        let dir = Temp::new("persist");
        let (mut store, opened) = Store::open(&dir.file()).expect("open");
        assert_eq!(opened, Opened::New);
        assert_eq!(store.get("Player.Volume"), json!(100));
        store.set("Player.Volume", &json!(140)).expect("set");
        store
            .set("Component.Lyrics.Enabled", &json!(false))
            .expect("set");
        assert!(store.set("Player.Volume", &json!("loud")).is_err());
        assert!(store.set("Component.X", &json!([1])).is_err());
        assert!(store.set(RESUME_POSITIONS, &json!([])).is_err());

        let (store, opened) = Store::open(&dir.file()).expect("reopen");
        assert_eq!(opened, Opened::Existing);
        assert_eq!(store.get("Player.Volume"), json!(100));
        assert_eq!(store.get("Component.Lyrics.Enabled"), json!(false));
        assert_eq!(store.get("Unknown.Key"), Value::Null);
        assert!(!dir.file().with_extension("json.tmp").exists());
    }

    #[test]
    fn a_damaged_file_is_set_aside() {
        let dir = Temp::new("damaged");
        fs::create_dir_all(&dir.0).expect("dir");
        fs::write(dir.file(), "{not json").expect("write");
        let (store, opened) = Store::open(&dir.file()).expect("open");
        assert_eq!(opened, Opened::Recovered);
        assert!(dir.file().with_extension("json.bad").exists());
        assert_eq!(store.get("Player.StartInContentHub"), json!(true));
    }

    #[test]
    fn import_fills_missing_keys_and_merges_legacy_folders() {
        let dir = Temp::new("import");
        let (mut store, _) = Store::open(&dir.file()).expect("open");
        store.set("Player.Volume", &json!(30)).expect("set");
        let legacy: BTreeMap<String, Value> = serde_json::from_value(json!({
            "Player.Volume": 80,
            "Player.Seek.BackSeconds": 7,
            "Theme.Name": "Dark",
            "Player.Library.MusicFolders": "C:\\Music\nD:\\Songs",
            "Player.Library.VideoFolders": "c:\\music\nE:\\Films",
            "Player.Resume.Positions": "C:\\a.mkv\t60000\nbroken\nC:\\b\tc.mkv\t90000",
        }))
        .expect("json");
        assert_eq!(store.import(&legacy).expect("import"), 3);
        assert_eq!(store.get("Player.Volume"), json!(30));
        assert_eq!(store.get("Player.Seek.BackSeconds"), json!(10));
        assert_eq!(store.get("Theme.Name"), json!("Dark"));
        assert_eq!(
            store.get(LIBRARY_FOLDERS),
            json!(["C:\\Music", "D:\\Songs", "E:\\Films"])
        );
        assert_eq!(store.resume_get("c:\\A.MKV"), Some(60_000));
        assert_eq!(store.resume_get("C:\\b\tc.mkv"), Some(90_000));
    }

    #[test]
    fn lists_add_and_remove_without_regard_to_case() {
        let dir = Temp::new("lists");
        let (mut store, _) = Store::open(&dir.file()).expect("open");
        store
            .list_add(
                "Library.HiddenPaths",
                &["C:\\a.mp3".into(), "C:\\b.mp3".into()],
            )
            .expect("add");
        store
            .list_add("Library.HiddenPaths", &["c:\\A.MP3".into()])
            .expect("add");
        assert_eq!(
            store.get("Library.HiddenPaths"),
            json!(["C:\\a.mp3", "C:\\b.mp3"])
        );
        store
            .list_remove(
                "Library.HiddenPaths",
                &["C:\\B.mp3".into(), "C:\\a.mp3".into()],
            )
            .expect("remove");
        assert!(!store.contains("Library.HiddenPaths"));
        assert!(store.list_add("Player.Volume", &[]).is_err());
    }

    #[test]
    fn resume_positions_follow_the_session_rules_and_stay_capped() {
        let dir = Temp::new("resume");
        let (mut store, _) = Store::open(&dir.file()).expect("open");
        let hour = 3_600_000;
        assert!(store
            .resume_update("C:\\a.mkv", 60_000, hour)
            .expect("update"));
        assert!(!store
            .resume_update("C:\\a.mkv", 62_000, hour)
            .expect("small move"));
        assert_eq!(store.resume_get("C:\\A.mkv"), Some(60_000));
        assert!(store
            .resume_update("C:\\a.mkv", hour - 1_000, hour)
            .expect("end"));
        assert_eq!(store.resume_get("C:\\a.mkv"), None);

        for i in 0..=MAX_RESUME_POSITIONS {
            store
                .resume_update(&format!("C:\\{i}.mkv"), 60_000, hour)
                .expect("update");
        }
        assert_eq!(store.resume_get("C:\\0.mkv"), None);
        assert_eq!(
            store.resume_get(&format!("C:\\{MAX_RESUME_POSITIONS}.mkv")),
            Some(60_000)
        );
        store.resume_clear(Some("C:\\5.mkv")).expect("clear one");
        assert_eq!(store.resume_get("C:\\5.mkv"), None);
        store.resume_clear(None).expect("clear all");
        assert_eq!(store.resume_get("C:\\6.mkv"), None);
    }
}
