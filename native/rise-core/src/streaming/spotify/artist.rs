//! An artist's page, from the web player's artist queries.

use std::collections::HashSet;

use serde::Serialize;

use super::entity::{is_playable, read_album, read_image, read_playlist, read_track};
use crate::streaming::model::{ArtistCatalog, ArtistRef, Item, ItemKind};
use crate::streaming::node::{read_or_default, Node};

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum ReleaseType {
    Album,
    /// A single or an EP, which Spotify lists together.
    Single,
    Compilation,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Release {
    pub item: Item,
    #[serde(rename = "type")]
    pub release_type: ReleaseType,
}

/// One page of an artist's releases, and how many there are in all.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ReleasePage {
    pub releases: Vec<Release>,
    pub total_count: i32,
}

fn read_artist<T: Default>(json: &[u8], read: impl FnOnce(Node<'_>) -> T) -> T {
    read_or_default(json, |root| {
        root.path(&["data", "artistUnion"])
            .present()
            .map(read)
            .unwrap_or_default()
    })
}

/// The artist, top songs, latest release and the first of its videos, playlists and guest
/// appearances. The full discography is a query of its own ([`parse_releases`]).
pub fn parse_overview(json: &[u8], artist: ArtistRef) -> Option<ArtistCatalog> {
    read_artist(json, |union| {
        let discography = union.object("discography");
        Some(ArtistCatalog {
            latest_release: read_album(discography.object("latest"), "", &artist.name),
            top_songs: items(discography.object("topTracks"), "track")
                .filter(|track| is_playable(*track))
                .filter_map(|track| read_track(track, ""))
                .collect(),
            albums: Vec::new(),
            singles: Vec::new(),
            live_albums: Vec::new(),
            compilations: Vec::new(),
            appears_on: read_appears_on(union),
            playlists: read_playlists(union),
            music_videos: read_videos(union),
            artist,
        })
    })
}

/// The links of the pictures on the artist's page: the wide one at its top, and then the gallery.
pub fn parse_pictures(json: &[u8]) -> Vec<String> {
    read_artist(json, |union| {
        let visuals = union.object("visuals");
        let mut pictures: Vec<String> = [
            union.path(&["headerImage", "data"]),
            visuals.object("headerImage"),
        ]
        .into_iter()
        .chain(visuals.object("gallery").list("items"))
        .filter_map(read_image)
        .filter(|url| url.starts_with("https://"))
        .collect();
        // An artist without a gallery still has the round picture.
        if pictures.is_empty() {
            pictures.extend(read_image(visuals.object("avatarImage")));
        }
        let mut seen = HashSet::new();
        pictures.retain(|url| seen.insert(url.clone()));
        pictures
    })
}

/// One page of the whole discography, newest first as it was asked for.
pub fn parse_releases(json: &[u8], artist_name: &str) -> ReleasePage {
    read_artist(json, |union| {
        let all = union.path(&["discography", "all"]);
        ReleasePage {
            releases: first_releases(all)
                .filter_map(|release| {
                    Some(Release {
                        item: read_album(release, "", artist_name)?,
                        release_type: match release.text("type") {
                            "SINGLE" | "EP" => ReleaseType::Single,
                            "COMPILATION" => ReleaseType::Compilation,
                            _ => ReleaseType::Album,
                        },
                    })
                })
                .collect(),
            total_count: all.int("totalCount"),
        }
    })
}

/// The playlists the artist made or features on their page.
pub fn parse_playlists(json: &[u8]) -> Vec<Item> {
    read_artist(json, read_playlists)
}

/// Other artists' records the artist is on.
pub fn parse_appears_on(json: &[u8]) -> Vec<Item> {
    read_artist(json, read_appears_on)
}

pub fn parse_music_videos(json: &[u8]) -> Vec<Item> {
    read_artist(json, read_videos)
}

fn read_playlists(union: Node<'_>) -> Vec<Item> {
    items(union.path(&["profile", "playlistsV2"]), "data")
        .filter_map(|playlist| read_playlist(playlist, ""))
        .collect()
}

fn read_appears_on(union: Node<'_>) -> Vec<Item> {
    first_releases(union.path(&["relatedContent", "appearsOn"]))
        .filter_map(|release| read_album(release, "", ""))
        .collect()
}

// Spotify lists a music video as a track. It is shown as a video here, so it plays as one.
fn read_videos(union: Node<'_>) -> Vec<Item> {
    let mut seen = HashSet::new();
    items(union.object("relatedMusicVideos"), "data")
        .filter_map(|video| read_track(video, ""))
        .filter(|video| seen.insert(video.id.clone()))
        .map(|video| Item {
            kind: ItemKind::MusicVideo,
            album: String::new(),
            ..video
        })
        .collect()
}

// Editions of one release are listed together; the first is the one Spotify shows.
fn first_releases(list: Node<'_>) -> impl Iterator<Item = Node<'_>> {
    list.list("items")
        .filter_map(|group| group.object("releases").first("items").present())
}

fn items<'a>(list: Node<'a>, name: &'static str) -> impl Iterator<Item = Node<'a>> {
    list.list("items")
        .filter_map(move |item| item.object(name).present())
}
