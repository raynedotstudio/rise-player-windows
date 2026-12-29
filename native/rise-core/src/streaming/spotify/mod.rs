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
const EPISODE_PREFIX: &str = "spotify:episode:";
/// Marks the id of a podcast's episode or an audiobook's chapter. They play as songs do.
const EPISODE: &str = "episode:";

/// Whether an id has the shape of a Spotify id: 22 letters and digits. Tracks, albums and artists
/// share it.
pub fn is_id(id: &str) -> bool {
    id.len() == 22 && id.bytes().all(|b| b.is_ascii_alphanumeric())
}

/// The id in a URI such as `spotify:album:{id}`, when it has the given prefix and a proper id.
pub(crate) fn id_of<'a>(uri: &'a str, prefix: &str) -> Option<&'a str> {
    uri.strip_prefix(prefix).filter(|id| is_id(id))
}

/// Whether an id is that of a song, or of an episode or chapter: `episode:` and then its id.
pub fn is_playable_id(id: &str) -> bool {
    is_id(id.strip_prefix(EPISODE).unwrap_or(id))
}

/// The URI that Spotify's player takes for a song's or episode's id.
pub fn playable_uri(id: &str) -> Option<String> {
    is_playable_id(id).then(|| match id.strip_prefix(EPISODE) {
        Some(id) => format!("{EPISODE_PREFIX}{id}"),
        None => format!("{TRACK_PREFIX}{id}"),
    })
}

/// The id of the song or episode a URI is of, as [`playable_uri`] takes it.
pub fn playable_id(uri: &str) -> Option<String> {
    let song = id_of(uri, TRACK_PREFIX).map(str::to_owned);
    song.or_else(|| id_of(uri, EPISODE_PREFIX).map(episode_id))
}

pub(crate) fn episode_id(id: &str) -> String {
    format!("{EPISODE}{id}")
}

pub(crate) fn is_episode(uri: &str) -> bool {
    id_of(uri, EPISODE_PREFIX).is_some()
}

/// The page on open.spotify.com of what a URI plays.
pub fn web_page_of(uri: &str) -> Option<String> {
    let page = |kind, id| format!("https://open.spotify.com/{kind}/{id}");
    let song = id_of(uri, TRACK_PREFIX).map(|id| page("track", id));
    song.or_else(|| id_of(uri, EPISODE_PREFIX).map(|id| page("episode", id)))
}

#[cfg(test)]
mod tests;
