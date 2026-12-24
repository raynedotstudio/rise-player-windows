//! Joins an artist's albums and songs in the library with everything a streaming service has of
//! theirs, so each is listed once and plays from the library when the library has it. Results name
//! entries by their place in the lists given.

use std::cmp::Reverse;
use std::collections::{HashMap, HashSet};

use serde::{Deserialize, Serialize};

use crate::text::{case_key, match_key, same_ignoring_case};

#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct OwnedAlbum {
    pub title: String,
    pub year: u32,
    pub song_count: i32,
    /// Whether any of its songs is a file here.
    pub on_device: bool,
}

#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Release {
    pub title: String,
    pub year: u32,
    pub track_count: i32,
}

/// An album to show: one of the library's, or one of the releases.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct PlacedAlbum {
    pub owned: Option<usize>,
    pub release: Option<usize>,
    pub year: u32,
}

/// One section's albums, newest first: the service's releases, with the library's own album in
/// place of each it has. `placed` holds the library's albums earlier sections listed, and gains
/// this one's. With `with_rest`, for the last section, the albums no section listed are added.
pub fn place(
    owned: &[OwnedAlbum],
    releases: &[Release],
    placed: &mut HashSet<usize>,
    with_rest: bool,
) -> Vec<PlacedAlbum> {
    let mut seen = HashSet::new();
    let distinct: Vec<usize> = (0..releases.len())
        .filter(|&index| {
            seen.insert((case_key(releases[index].title.trim()), releases[index].year))
        })
        .collect();
    let mut albums = Vec::with_capacity(distinct.len());
    for &index in &distinct {
        let release = &releases[index];
        // Some artists have several albums of one title, told apart by their years. Otherwise the
        // title is enough: a file's year is often that of a reissue.
        let shares_title = distinct
            .iter()
            .filter(|&&other| same_title(&releases[other].title, &release.title))
            .count()
            > 1;
        let own = (0..owned.len()).find(|own| {
            let album = &owned[*own];
            !placed.contains(own)
                && same_title(&album.title, &release.title)
                && (!shares_title || album.year == 0 || album.year == release.year)
        });
        placed.extend(own);
        // An album saved only in part from the service keeps the service's release, which has all
        // of its songs.
        let own =
            own.filter(|&own| owned[own].on_device || release.track_count <= owned[own].song_count);
        albums.push(PlacedAlbum {
            owned: own,
            release: own.is_none().then_some(index),
            year: release.year,
        });
    }
    // An album with no year goes last.
    albums.sort_by_key(|album| Reverse(album.year));
    if with_rest {
        for (index, album) in owned.iter().enumerate() {
            if placed.insert(index) {
                albums.push(PlacedAlbum {
                    owned: Some(index),
                    release: None,
                    year: album.year,
                });
            }
        }
        albums.sort_by_key(|album| Reverse(album.year));
    }
    albums
}

fn same_title(a: &str, b: &str) -> bool {
    same_ignoring_case(a.trim(), b.trim())
}

#[derive(Debug, Clone, Deserialize)]
pub struct OwnedSong {
    pub path: String,
    pub title: String,
    pub album: String,
    pub year: u32,
}

#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ListedSong {
    pub title: String,
    /// The path that plays it, which is also how the library lists it.
    pub queue_path: Option<String>,
}

#[derive(Debug, Clone, Deserialize)]
pub struct ListedAlbum {
    pub title: String,
    pub year: u32,
    pub songs: Vec<ListedSong>,
}

/// A song to show: one of the library's, or the service's at this place in its album.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct MergedSong {
    pub owned: Option<usize>,
    /// The service's album and the song's place in it.
    pub listed: Option<(usize, usize)>,
    /// 0 when the service does not list the song.
    pub track_number: usize,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct SongGroup {
    pub album: String,
    pub year: u32,
    pub songs: Vec<MergedSong>,
}

/// Every song, grouped by album, newest album first. The library's own song stands in for the
/// service's when both have it on the same album; the library's other songs follow in the same
/// album or their own.
pub fn merge_songs(owned: &[OwnedSong], albums: &[ListedAlbum]) -> Vec<SongGroup> {
    // The first of several copies is used; the others follow as songs the service does not list.
    let mut by_path: HashMap<String, usize> = HashMap::new();
    let mut by_title: HashMap<(String, String), usize> = HashMap::new();
    for (index, song) in owned.iter().enumerate() {
        by_path.entry(case_key(&song.path)).or_insert(index);
        by_title
            .entry((match_key(&song.album), match_key(&song.title)))
            .or_insert(index);
    }

    let mut used = HashSet::new();
    let mut groups: Vec<SongGroup> = Vec::new();
    for (album_index, album) in albums
        .iter()
        .enumerate()
        .filter(|(_, album)| !album.songs.is_empty())
    {
        let album_key = match_key(&album.title);
        let songs = album
            .songs
            .iter()
            .enumerate()
            .map(|(position, song)| {
                let own = song
                    .queue_path
                    .as_deref()
                    .and_then(|path| by_path.get(&case_key(path)))
                    .filter(|own| !used.contains(*own))
                    .or_else(|| {
                        by_title
                            .get(&(album_key.clone(), match_key(&song.title)))
                            .filter(|own| !used.contains(*own))
                    })
                    .copied();
                used.extend(own);
                MergedSong {
                    owned: own,
                    listed: own.is_none().then_some((album_index, position)),
                    track_number: position + 1,
                }
            })
            .collect();
        groups.push(SongGroup {
            album: album.title.clone(),
            year: album.year,
            songs,
        });
    }

    // A new group takes the year of the newest of its songs; the service's groups keep their own.
    let listed_groups = groups.len();
    let mut places: HashMap<String, usize> = HashMap::new();
    for (place, group) in groups.iter().enumerate() {
        places.entry(match_key(&group.album)).or_insert(place);
    }
    for (index, song) in owned
        .iter()
        .enumerate()
        .filter(|(index, _)| !used.contains(index))
    {
        let place = *places.entry(match_key(&song.album)).or_insert_with(|| {
            groups.push(SongGroup {
                album: song.album.clone(),
                year: 0,
                songs: Vec::new(),
            });
            groups.len() - 1
        });
        if place >= listed_groups {
            groups[place].year = groups[place].year.max(song.year);
        }
        groups[place].songs.push(MergedSong {
            owned: Some(index),
            listed: None,
            track_number: 0,
        });
    }
    groups.sort_by_key(|group| Reverse(group.year));
    groups
}
