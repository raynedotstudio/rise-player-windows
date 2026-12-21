//! A persistent map from catalogue tracks to the YouTube video that plays them, so a track
//! played before starts without a search.

use std::collections::BTreeMap;
use std::fs;
use std::path::{Path, PathBuf};

use serde::{Deserialize, Serialize};

use crate::error::{CoreError, CoreResult};

/// The most tracks remembered. The oldest are forgotten first.
pub const MAX_ENTRIES: usize = 5000;
/// How long a match is trusted before the track is searched for again.
pub const ENTRY_LIFETIME_SECS: i64 = 120 * 24 * 60 * 60;

/// The catalogue fields that identify a track.
#[derive(Debug, Clone, Copy)]
pub struct TrackKey<'a> {
    pub title: &'a str,
    pub artist: &'a str,
    pub album: &'a str,
    pub duration_secs: i64,
}

impl TrackKey<'_> {
    fn text(&self) -> String {
        format!(
            "{}\n{}\n{}\n{}",
            self.title.trim().to_lowercase(),
            self.artist.trim().to_lowercase(),
            self.album.trim().to_lowercase(),
            self.duration_secs.max(0)
        )
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
struct Entry {
    id: String,
    saved: i64,
}

/// The cache file. Not thread-safe: callers serialise access.
#[derive(Debug)]
pub struct ResolutionCache {
    path: PathBuf,
    entries: BTreeMap<String, Entry>,
}

impl ResolutionCache {
    /// Opens the cache at `path`, creating its folder if needed. A missing or damaged file
    /// gives an empty cache: it is only an accelerator.
    pub fn open(path: &Path) -> CoreResult<Self> {
        if let Some(dir) = path.parent() {
            fs::create_dir_all(dir).map_err(|e| CoreError::io(dir, e))?;
        }
        let entries = fs::read(path)
            .ok()
            .and_then(|bytes| serde_json::from_slice(&bytes).ok())
            .unwrap_or_default();
        Ok(Self {
            path: path.to_owned(),
            entries,
        })
    }

    /// The video id remembered for `key`, unless it is older than [`ENTRY_LIFETIME_SECS`].
    pub fn get(&self, key: TrackKey<'_>, now: i64) -> Option<&str> {
        self.entries
            .get(&key.text())
            .filter(|entry| now - entry.saved < ENTRY_LIFETIME_SECS)
            .map(|entry| entry.id.as_str())
    }

    /// Remembers `video_id` for `key` and saves. Ids that are not YouTube video ids are refused.
    pub fn put(&mut self, key: TrackKey<'_>, video_id: &str, now: i64) -> CoreResult<()> {
        if !is_video_id(video_id) {
            return Err(CoreError::InvalidArgument(format!(
                "'{video_id}' is not a YouTube video id"
            )));
        }
        self.entries.insert(
            key.text(),
            Entry {
                id: video_id.to_owned(),
                saved: now,
            },
        );
        self.trim(now);
        self.save()
    }

    /// Forgets `key`, for a match that no longer plays, and saves if anything changed.
    pub fn remove(&mut self, key: TrackKey<'_>) -> CoreResult<()> {
        if self.entries.remove(&key.text()).is_some() {
            self.save()
        } else {
            Ok(())
        }
    }

    /// The number of tracks remembered.
    pub fn len(&self) -> usize {
        self.entries.len()
    }

    /// Whether nothing is remembered.
    pub fn is_empty(&self) -> bool {
        self.entries.is_empty()
    }

    fn trim(&mut self, now: i64) {
        self.entries
            .retain(|_, entry| now - entry.saved < ENTRY_LIFETIME_SECS);
        let excess = self.entries.len().saturating_sub(MAX_ENTRIES);
        if excess == 0 {
            return;
        }
        let mut by_age: Vec<(i64, String)> = self
            .entries
            .iter()
            .map(|(key, entry)| (entry.saved, key.clone()))
            .collect();
        by_age.sort_unstable();
        for (_, key) in by_age.into_iter().take(excess) {
            self.entries.remove(&key);
        }
    }

    fn save(&self) -> CoreResult<()> {
        let json = serde_json::to_vec(&self.entries)
            .map_err(|e| CoreError::parse("resolution cache", &e))?;
        let temp = self.path.with_extension("json.tmp");
        fs::write(&temp, json).map_err(|e| CoreError::io(&temp, e))?;
        fs::rename(&temp, &self.path).map_err(|e| CoreError::io(&self.path, e))
    }
}

/// Whether `id` has the shape of a YouTube video id: eleven URL-safe Base64 characters.
pub fn is_video_id(id: &str) -> bool {
    id.len() == 11
        && id
            .bytes()
            .all(|b| b.is_ascii_alphanumeric() || b == b'-' || b == b'_')
}

#[cfg(test)]
mod tests {
    use super::*;

    fn key(title: &str) -> TrackKey<'_> {
        TrackKey {
            title,
            artist: "Artist",
            album: "Album",
            duration_secs: 200,
        }
    }

    #[test]
    fn remembers_saves_expires_and_trims() {
        let dir = std::env::temp_dir().join(format!("rise-resolution-{}", std::process::id()));
        let _ = fs::remove_dir_all(&dir);
        let file = dir.join("resolutions.json");

        let mut cache = ResolutionCache::open(&file).expect("cache");
        assert!(cache.is_empty());
        cache.put(key("Song"), "dQw4w9WgXcQ", 100).expect("cache");
        assert!(cache.put(key("Bad"), "not an id", 100).is_err());

        let reopened = ResolutionCache::open(&file).expect("cache");
        let loud = TrackKey {
            title: "  SONG ",
            ..key("x")
        };
        assert_eq!(reopened.get(loud, 200), Some("dQw4w9WgXcQ"));
        assert_eq!(reopened.get(key("Song"), 100 + ENTRY_LIFETIME_SECS), None);
        assert!(!file.with_extension("json.tmp").exists());

        let mut cache = reopened;
        cache.remove(key("Song")).expect("cache");
        assert_eq!(cache.get(key("Song"), 200), None);

        for i in 0..MAX_ENTRIES + 3 {
            cache.entries.insert(
                format!("k{i}"),
                Entry {
                    id: "dQw4w9WgXcQ".into(),
                    saved: 1000 + i as i64,
                },
            );
        }
        cache.trim(2000);
        assert_eq!(cache.len(), MAX_ENTRIES);
        assert!(!cache.entries.contains_key("k0"));
        assert!(cache.entries.contains_key(&format!("k{}", MAX_ENTRIES + 2)));

        fs::write(&file, b"garbage").expect("cache");
        assert!(ResolutionCache::open(&file).expect("cache").is_empty());
        let _ = fs::remove_dir_all(&dir);
    }
}
