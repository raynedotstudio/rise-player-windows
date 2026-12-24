//! Spotify: track ids, the web player's responses, scripts and messages, and the Canvas service.

pub mod account;
pub mod artist;
pub mod bridge;
pub mod canvas;
pub mod catalog;
pub(crate) mod entity;
pub mod home;
pub mod scripts;
pub mod search;

pub(crate) const TRACK_PREFIX: &str = "spotify:track:";

/// Whether an id has the shape of a Spotify id: 22 letters and digits. Tracks, albums and artists
/// share it.
pub fn is_id(id: &str) -> bool {
    id.len() == 22 && id.bytes().all(|b| b.is_ascii_alphanumeric())
}

/// The id in a URI such as `spotify:album:{id}`, when it has the given prefix and a proper id.
pub(crate) fn id_of<'a>(uri: &'a str, prefix: &str) -> Option<&'a str> {
    uri.strip_prefix(prefix).filter(|id| is_id(id))
}

#[cfg(test)]
mod tests;
