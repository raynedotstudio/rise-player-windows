//! The web player's `searchDesktop` response, and its track radio.

use std::sync::LazyLock;

use regex::Regex;

use super::entity::{is_playable, read_album, read_artist, read_playlist, read_track};
use super::{id_of, TRACK_PREFIX};
use crate::streaming::model::{Item, SearchResults};
use crate::streaming::node::{read_or_default, Node};
use crate::text::{match_key, pattern};

/// The whole response. Spotify's search has no music videos: what it lists as videos are podcast
/// episodes. Songs Spotify cannot play here are left out.
pub fn parse_search(json: &[u8]) -> SearchResults {
    read_or_default(json, |root| {
        let search = root.path(&["data", "searchV2"]);
        let read = |list: &str, read: &dyn Fn(Node<'_>) -> Option<Item>| {
            entities(search, list).filter_map(read).collect::<Vec<_>>()
        };
        SearchResults {
            songs: read("tracksV2", &|track| {
                if is_playable(track) {
                    read_track(track, "")
                } else {
                    None
                }
            }),
            albums: read("albumsV2", &|album| read_album(album, "", "")),
            artists: read("artists", &|artist| read_artist(artist, "")),
            videos: Vec::new(),
            playlists: read("playlists", &|playlist| read_playlist(playlist, "")),
        }
    })
}

/// The id of the album with this title by this artist.
pub fn find_album_id(json: &[u8], title: &str, artist: &str) -> Option<String> {
    find(json, "albumsV2", title, artist, |uri| {
        uri.strip_prefix("spotify:album:")
            .filter(|id| !id.is_empty())
    })
}

/// The id of the track with this title by this artist.
pub fn find_track_id(json: &[u8], title: &str, artist: &str) -> Option<String> {
    find(json, "tracksV2", title, artist, |uri| {
        id_of(uri, TRACK_PREFIX)
    })
}

fn find(
    json: &[u8],
    list: &str,
    title: &str,
    artist: &str,
    read_id: impl Fn(&str) -> Option<&str>,
) -> Option<String> {
    let title = match_key(title);
    let artist = match_key(artist);
    if title.is_empty() {
        return None;
    }
    read_or_default(json, |root| {
        entities(root.path(&["data", "searchV2"]), list)
            .filter(|entity| match_key(entity.text("name")) == title && is_by(*entity, &artist))
            .find_map(|entity| read_id(entity.text("uri")).map(str::to_owned))
    })
}

fn is_by(entity: Node<'_>, wanted: &str) -> bool {
    wanted.is_empty()
        || entity
            .object("artists")
            .list("items")
            .map(|artist| match_key(artist.object("profile").text("name")))
            .any(|name| !name.is_empty() && (wanted.contains(&name) || name.contains(wanted)))
}

// Each result is wrapped, tracks twice over. Older responses did not wrap albums.
fn entities<'a>(search: Node<'a>, list: &str) -> impl Iterator<Item = Node<'a>> {
    search.object(list).list("items").map(|item| {
        item.object("item")
            .present()
            .unwrap_or(item)
            .object("data")
            .present()
            .unwrap_or(item)
    })
}

/// The tracks a radio response recommends, in its order, without the seed or repeats. Its layout
/// varies between Spotify's versions, so every track URI in it is read.
pub fn recommended_track_ids(json: &str, seed: Option<&str>) -> Vec<String> {
    static TRACK: LazyLock<Regex> = LazyLock::new(|| pattern("spotify:track:([A-Za-z0-9]{22})"));
    let mut ids: Vec<String> = Vec::new();
    for found in TRACK.captures_iter(json) {
        let id = &found[1];
        if Some(id) != seed && !ids.iter().any(|known| known == id) {
            ids.push(id.to_owned());
        }
    }
    ids
}
