//! Messages the Apple Music web player bridge posts to the app (see `bridge.js`).

use serde::Serialize;

use crate::streaming::node::read_or_default;

/// A message. Fields its kind does not carry are empty. `developer_token` and `user_token` are the
/// listener's sign-in and must never be logged.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Message {
    pub kind: &'static str,
    pub is_authorized: bool,
    pub is_playing: bool,
    pub position_ms: i64,
    pub duration_ms: i64,
    pub request_id: String,
    pub message: String,
    pub title: String,
    pub artist: String,
    pub album: String,
    pub artwork_url: String,
    /// The song's full length in the catalogue, which a preview clip is much shorter than.
    pub catalog_duration_ms: i64,
    pub queue_ms: i64,
    pub start_ms: i64,
    pub diagnostics: String,
    pub developer_token: String,
    pub user_token: String,
    pub storefront: String,
}

const KINDS: [&str; 10] = [
    "ready",
    "session",
    "state",
    "loaded",
    "nowPlaying",
    "loadFailed",
    "ended",
    "error",
    "note",
    "warmedUp",
];

/// Reads a message; `None` for one this version does not know.
pub fn parse_message(json: &[u8]) -> Option<Message> {
    read_or_default(json, |root| {
        let kind = KINDS.into_iter().find(|kind| *kind == root.text("type"))?;
        let text = |name: &str| root.text(name).to_owned();
        Some(Message {
            kind,
            is_authorized: root.is_true("authorized"),
            is_playing: root.is_true("playing"),
            position_ms: root.millis("positionMs"),
            duration_ms: root.millis("durationMs"),
            request_id: text("requestId"),
            message: text("message"),
            title: text("title"),
            artist: text("artist"),
            album: text("album"),
            artwork_url: text("artworkUrl"),
            catalog_duration_ms: root.millis("catalogDurationMs"),
            queue_ms: root.millis("queueMs"),
            start_ms: root.millis("startMs"),
            diagnostics: text("diagnostics"),
            developer_token: text("developerToken"),
            user_token: text("userToken"),
            storefront: text("storefront"),
        })
    })
}
