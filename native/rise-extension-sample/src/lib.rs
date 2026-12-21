//! Listening stats: a native extension that counts the tracks played this session and the
//! artists heard most, and answers `stats.summary`. It shows every part of the ABI: a handled
//! request, a subscription, a raised event, a host request and a menu item.

use std::collections::HashMap;
use std::sync::Mutex;

use rise_extension::{export_extension, json_string, Extension, Host, MenuItem, Reply};
use serde_json::{json, Value};

/// The request that returns the summary as JSON.
pub const SUMMARY: &str = "stats.summary";
/// The request behind the menu item: shows the summary as a player notice.
pub const SHOW: &str = "stats.show";
/// The player event that names the media now playing.
pub const CURRENT_MEDIA: &str = "player.currentMedia";

#[derive(Debug, Default)]
struct Tally {
    tracks: u64,
    last_path: String,
    artists: HashMap<String, u64>,
}

/// The extension. One per player.
#[derive(Debug)]
pub struct ListeningStats {
    host: Host,
    tally: Mutex<Tally>,
}

impl ListeningStats {
    fn summary(&self) -> Value {
        let tally = self
            .tally
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        let mut artists: Vec<(&String, &u64)> = tally.artists.iter().collect();
        artists.sort_by(|a, b| b.1.cmp(a.1).then_with(|| a.0.cmp(b.0)));
        json!({
            "tracks": tally.tracks,
            "topArtists": artists.iter().take(3).map(|(name, plays)| json!({ "name": name, "plays": plays })).collect::<Vec<_>>(),
        })
    }

    fn record(&self, media: &Value) {
        let path = media
            .get("path")
            .and_then(Value::as_str)
            .unwrap_or_default();
        let mut tally = self
            .tally
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        // The player republishes the same media when its details load; count each track once.
        if path.is_empty() || path == tally.last_path {
            return;
        }
        tally.last_path = path.to_owned();
        tally.tracks += 1;
        let artist = media
            .get("artist")
            .and_then(Value::as_str)
            .unwrap_or_default()
            .trim();
        if !artist.is_empty() {
            *tally.artists.entry(artist.to_owned()).or_default() += 1;
        }
    }
}

impl Extension for ListeningStats {
    fn create(host: Host) -> Option<Self> {
        host.handle(SUMMARY);
        host.handle(SHOW);
        host.subscribe(CURRENT_MEDIA);
        host.add_menu_item(&MenuItem {
            title: "Listening stats",
            command: SHOW,
            glyph: Some("E9D9"),
            shortcut: None,
        });
        host.raise("stats.ready", None);
        Some(Self {
            host,
            tally: Mutex::default(),
        })
    }

    fn invoke(&self, name: &str, _payload: Option<&str>, reply: Reply) {
        match name {
            SUMMARY => reply.send(Some(&self.summary().to_string())),
            SHOW => {
                let summary = self.summary();
                let message = format!("{} tracks played this session.", summary["tracks"]);
                let notice = format!("{{\"message\":{}}}", json_string(&message));
                self.host.request("host.showNotice", Some(&notice));
                reply.send(None);
            }
            _ => reply.send(None),
        }
    }

    fn on_event(&self, name: &str, payload: Option<&str>) {
        if name != CURRENT_MEDIA {
            return;
        }
        if let Some(media) = payload.and_then(|p| serde_json::from_str::<Value>(p).ok()) {
            self.record(&media);
        }
    }
}

export_extension!(ListeningStats);
