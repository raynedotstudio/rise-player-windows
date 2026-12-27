//! Messages Spotify's pages post to the app (see `light.js` and `bridge.js`).

use serde::Serialize;

use crate::streaming::node::read_or_default;

/// A message. Fields its kind does not carry are empty. The tokens are the listener's sign-in and
/// must never be logged.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Message {
    pub kind: &'static str,
    pub is_playing: bool,
    pub position_ms: i64,
    pub duration_ms: i64,
    pub request_id: String,
    pub message: String,
    pub premium_required: bool,
    /// Set for a song that would not play in another page either.
    pub is_final: bool,
    pub title: String,
    pub artist: String,
    pub album: String,
    pub artwork_url: String,
    pub start_ms: i64,
    pub access_token: String,
    pub client_token: String,
    /// When the access token expires, in Unix milliseconds; 0 when the page did not say.
    pub expires_at_ms: i64,
}

const KINDS: [&str; 12] = [
    "ready",
    "signedOut",
    "unreachable",
    "unavailable",
    "stalled",
    "note",
    "token",
    "state",
    "loaded",
    "loadFailed",
    "ended",
    "error",
];

/// Reads a message; `None` for one this version does not know.
pub fn parse_message(json: &[u8]) -> Option<Message> {
    read_or_default(json, |root| {
        let kind = KINDS.into_iter().find(|kind| *kind == root.text("type"))?;
        let text = |name: &str| root.text(name).to_owned();
        Some(Message {
            kind,
            is_playing: root.is_true("playing"),
            position_ms: root.millis("positionMs"),
            duration_ms: root.millis("durationMs"),
            request_id: text("requestId"),
            message: text("message"),
            premium_required: root.is_true("premiumRequired"),
            is_final: root.is_true("final"),
            title: text("title"),
            artist: text("artist"),
            album: text("album"),
            artwork_url: text("artworkUrl"),
            start_ms: root.millis("startMs"),
            access_token: text("accessToken"),
            client_token: text("clientToken"),
            expires_at_ms: root.millis("expiresAtMs"),
        })
    })
}
