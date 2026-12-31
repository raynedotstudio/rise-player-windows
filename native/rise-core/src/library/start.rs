//! What the search page offers from the library before anything is searched for.

use std::cmp::Reverse;
use std::collections::{HashMap, HashSet};
use std::hash::{Hash, Hasher};

use serde::{Deserialize, Serialize};

use super::hub::{fold_case, genres_in, HubCatalog, HubEntry, HubKind};

const MOST_GENRES: usize = 12;
const MOST_CARDS: usize = 16;
/// With fewer albums than this, those added last are most of what there is.
const LEAST_FOR_ADDED: usize = 8;
/// One or two by themselves are what the other parts left over, and no suggestion.
const LEAST_CARDS: usize = 3;

/// A genre to look around in.
#[derive(Debug, Clone, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Genre {
    pub name: String,
    pub song_count: usize,
    /// A song of it whose cover stands for it. No two genres have one from the same album while there
    /// are others.
    pub sample: HubEntry,
}

#[derive(Debug, Clone, Default, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct SearchStart {
    /// Those with the most songs, the largest first.
    pub genres: Vec<Genre>,
    /// The albums that came last, the latest first.
    pub added: Vec<HubEntry>,
    /// Others that were not played lately.
    pub artists: Vec<HubEntry>,
    pub albums: Vec<HubEntry>,
}

#[derive(Debug, Clone, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct StartRequest {
    /// The paths of what was played lately.
    pub recent: Vec<String>,
    /// Counts the days. What is suggested stays the same for one, and is something else the next.
    pub day: i64,
}

pub fn start(catalog: &HubCatalog, request: &StartRequest) -> SearchStart {
    let recent: HashSet<String> = request.recent.iter().map(|path| fold_case(path)).collect();
    let is_rested = |entry: &&HubEntry| {
        let mut paths = entry.paths.iter().chain(&entry.elsewhere);
        !paths.any(|path| recent.contains(&fold_case(path)))
    };
    let albums = catalog.entries(HubKind::Albums);
    let added = if albums.len() < LEAST_FOR_ADDED {
        Vec::new()
    } else {
        let mut latest: Vec<&HubEntry> = albums.iter().filter(|it| it.created_ms > 0).collect();
        latest.sort_by_key(|album| Reverse(album.created_ms));
        latest.truncate(MOST_CARDS);
        latest
    };
    let is_new = |album: &HubEntry| added.iter().any(|it| std::ptr::eq(*it, album));
    let albums = albums.iter().filter(is_rested).filter(|it| !is_new(it));
    let artists = catalog.entries(HubKind::Artists).iter().filter(is_rested);
    SearchStart {
        genres: genres(catalog),
        artists: of_the_day(artists, request.day),
        albums: of_the_day(albums, request.day),
        added: added.into_iter().cloned().collect(),
    }
}

/// Some of these, picked by the day.
fn of_the_day<'a>(entries: impl Iterator<Item = &'a HubEntry>, day: i64) -> Vec<HubEntry> {
    let mut picked: Vec<&HubEntry> = entries.collect();
    if picked.len() < LEAST_CARDS {
        return Vec::new();
    }
    picked.sort_by_cached_key(|entry| {
        let mut hasher = std::hash::DefaultHasher::new();
        (day, fold_case(&entry.title), fold_case(&entry.artist)).hash(&mut hasher);
        hasher.finish()
    });
    picked.into_iter().take(MOST_CARDS).cloned().collect()
}

fn genres(catalog: &HubCatalog) -> Vec<Genre> {
    let mut slots: HashMap<String, usize> = HashMap::new();
    let mut genres: Vec<(&str, Vec<&HubEntry>)> = Vec::new();
    for song in catalog.entries(HubKind::Songs) {
        for name in genres_in(&song.genre) {
            let slot = *slots.entry(fold_case(name)).or_insert_with(|| {
                genres.push((name, Vec::new()));
                genres.len() - 1
            });
            genres[slot].1.push(song);
        }
    }
    genres.sort_by_key(|(name, songs)| (Reverse(songs.len()), fold_case(name)));
    genres.truncate(MOST_GENRES);
    let mut used = HashSet::new();
    let tiles = genres.into_iter().map(|(name, songs)| {
        let unused = |song: &&&HubEntry| !song.album.is_empty() && !used.contains(&song.album);
        let sample = songs.iter().find(unused).unwrap_or(&songs[0]);
        used.insert(sample.album.clone());
        Genre {
            name: name.to_owned(),
            song_count: songs.len(),
            sample: (*sample).clone(),
        }
    });
    tiles.collect()
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::library::IndexedItem;

    fn song(n: u32, album: &str, artist: &str, genre: &str) -> IndexedItem {
        IndexedItem {
            path: format!("C:\\m\\{n}.mp3"),
            name: format!("{n}.mp3"),
            extension: ".mp3".into(),
            size_bytes: 1,
            modified_ms: 1,
            created_ms: i64::from(n),
            title: Some(format!("Song {n}")),
            album: Some(album.into()),
            artist: Some(artist.into()),
            genre: Some(genre.into()),
            year: 2000,
            duration_ms: 60_000,
            rating: None,
            track_number: 1,
            is_video: false,
        }
    }

    fn titles(entries: &[HubEntry]) -> Vec<&str> {
        entries.iter().map(|entry| entry.title.as_str()).collect()
    }

    #[test]
    fn genres_come_by_size_each_with_its_own_cover() {
        let items = vec![
            song(1, "One", "Ana", "Rock; Pop"),
            song(2, "Two", "Bo", "rock"),
            song(3, "Two", "Bo", "Rock"),
            song(4, "Three", "Cy", "Pop"),
            song(5, "Four", "Di", ""),
        ];
        let start = start(&HubCatalog::new(items, &[]), &StartRequest::default());
        let genres = start.genres.iter();
        let shown = genres.map(|it| (it.name.as_str(), it.song_count, it.sample.album.as_str()));
        assert_eq!(
            shown.collect::<Vec<_>>(),
            [("Rock", 3, "One"), ("Pop", 2, "Three")]
        );
        assert!(start.added.is_empty(), "too few albums for the latest");
        assert_eq!(start.albums.len(), 4);
    }

    #[test]
    fn what_is_left_over_is_no_suggestion() {
        let named = |n| song(n, &format!("Album {n}"), "Ana", "Rock");
        let from = |albums| {
            let catalog = HubCatalog::new((1..=albums).map(named).collect(), &[]);
            let start = start(&catalog, &StartRequest::default());
            (start.added.len(), start.albums.len(), start.artists.len())
        };
        assert_eq!(from(18), (16, 0, 0));
        assert_eq!(from(19), (16, 3, 0));
    }

    #[test]
    fn suggestions_change_by_the_day_and_leave_out_what_was_just_played() {
        let named = |n| song(n, &format!("Album {n}"), &format!("Artist {n}"), "Rock");
        let catalog = HubCatalog::new((1..=60).map(named).collect(), &[]);
        let on = |day| {
            let recent = vec!["c:\\M\\7.mp3".to_owned()];
            start(&catalog, &StartRequest { recent, day })
        };
        let first = on(1);
        assert_eq!(first, on(1));
        assert_ne!(first.artists, on(2).artists);
        assert_eq!(first.artists.len(), 16);
        assert_eq!(titles(&first.added)[..2], ["Album 60", "Album 59"]);
        for day in 0..30 {
            let start = on(day);
            assert!(!titles(&start.artists).contains(&"Artist 7"));
            let albums = titles(&start.albums);
            assert!(!albums.contains(&"Album 7") && !albums.contains(&"Album 60"));
        }
    }
}
