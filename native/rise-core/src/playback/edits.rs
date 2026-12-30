//! The queue's editing commands, as new playback orders for the queue to arrange itself by. An
//! order is positions in the queue's list, first to play first. The current track always stays, and
//! tracks already played stay before it.

use std::cmp::Ordering;
use std::collections::HashSet;
use std::path::{Path, PathBuf};

use serde::{Deserialize, Serialize};

use super::queue::XorShift64Star;
use crate::streaming::albums;
use crate::text::{case_key, compare_names, is_blank};

type Position = i32;

fn place_of(order: &[Position], position: Position) -> Option<usize> {
    order.iter().position(|own| *own == position)
}

/// Splits an order into the tracks that stay and the picked ones, each in playing order.
fn take(
    order: &[Position],
    current: Position,
    picked: &[Position],
) -> (Vec<Position>, Vec<Position>) {
    let picked: HashSet<_> = picked.iter().collect();
    order
        .iter()
        .partition(|position| **position == current || !picked.contains(position))
}

/// Puts the picked tracks straight after the current one, in the order they already play in.
pub fn play_next(order: &[Position], current: Position, picked: &[Position]) -> Vec<Position> {
    let (mut rest, moved) = take(order, current, picked);
    let at = place_of(&rest, current).map_or(0, |place| place + 1);
    rest.splice(at..at, moved);
    rest
}

/// Puts the picked tracks at the end.
pub fn play_last(order: &[Position], current: Position, picked: &[Position]) -> Vec<Position> {
    let (mut rest, moved) = take(order, current, picked);
    rest.extend(moved);
    rest
}

/// Moves tracks to sit straight before `before`, or at the end when it is `None`. Dropping them on
/// themselves changes nothing.
pub fn move_before(
    order: &[Position],
    current: Position,
    picked: &[Position],
    before: Option<Position>,
) -> Vec<Position> {
    // Where the target is itself being moved, the next track that stays put marks the same place.
    let before = before.and_then(|target| {
        if !picked.contains(&target) {
            return Some(target);
        }
        let from = place_of(order, target)?;
        order[from..]
            .iter()
            .find(|position| !picked.contains(position))
            .copied()
    });
    let (mut rest, moved) = take(order, current, picked);
    let at = before
        .and_then(|target| place_of(&rest, target))
        .unwrap_or(rest.len());
    rest.splice(at..at, moved);
    rest
}

/// Moves one track a place earlier or later, but never past the current track.
pub fn nudge(
    order: &[Position],
    current: Position,
    track: Position,
    offset: isize,
) -> Vec<Position> {
    let mut result = order.to_vec();
    if let Some(from) = place_of(order, track) {
        if let Some(to) = from
            .checked_add_signed(offset)
            .filter(|to| *to < order.len())
        {
            if track != current && order[to] != current {
                result.swap(from, to);
            }
        }
    }
    result
}

pub fn remove(order: &[Position], current: Position, picked: &[Position]) -> Vec<Position> {
    take(order, current, picked).0
}

/// Removes everything after the current track.
pub fn clear_up_next(order: &[Position], current: Position) -> Vec<Position> {
    order[..up_next(order, current)].to_vec()
}

/// Removes everything before the current track.
pub fn clear_played(order: &[Position], current: Position) -> Vec<Position> {
    order[place_of(order, current).unwrap_or(0)..].to_vec()
}

/// What tells a song in the queue from another.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct QueuedSong {
    pub path: String,
    pub title: String,
    pub artist: String,
}

impl QueuedSong {
    /// The same song can be queued from two places, so it is known by its title and artist where it
    /// has them.
    fn key(&self) -> String {
        if is_blank(&self.artist) {
            case_key(&self.path)
        } else {
            case_key(&format!("{}\n{}", self.title, self.artist))
        }
    }
}

/// Keeps one of each song. `songs` has the one at each place in `order`. The current one is kept
/// over its copies, and otherwise the first to play is.
pub fn remove_duplicates(
    order: &[Position],
    current: Position,
    songs: &[QueuedSong],
) -> Vec<Position> {
    let keys: Vec<String> = songs.iter().map(QueuedSong::key).collect();
    let mut seen: HashSet<&str> = place_of(order, current)
        .and_then(|place| keys.get(place))
        .map(String::as_str)
        .into_iter()
        .collect();
    order
        .iter()
        .enumerate()
        .filter(|(place, position)| {
            **position == current || keys.get(*place).map_or(true, |key| seen.insert(key))
        })
        .map(|(_, position)| *position)
        .collect()
}

/// Sorts what is still to play. Those that compare equal keep their order.
fn sort_up_next<K>(
    order: &[Position],
    current: Position,
    keys: &[K],
    compare: impl Fn(&K, &K) -> Ordering,
) -> Vec<Position> {
    let start = up_next(order, current);
    let mut rest: Vec<_> = order.iter().zip(keys).skip(start).collect();
    // One without a key cannot be placed, and an order that leaves songs out would remove them.
    if start + rest.len() < order.len() {
        return order.to_vec();
    }
    rest.sort_by(|(_, a), (_, b)| compare(a, b));
    let sorted = rest.into_iter().map(|(position, _)| *position);
    order[..start].iter().copied().chain(sorted).collect()
}

/// Sorts what is still to play by the name, such as the title, at each place in `order`.
pub fn sort_by_name(order: &[Position], current: Position, names: &[String]) -> Vec<Position> {
    sort_up_next(order, current, names, |a, b| compare_names(a, b))
}

/// Sorts what is still to play by the length at each place in `order`, the shortest first.
pub fn sort_by_length(order: &[Position], current: Position, lengths: &[i64]) -> Vec<Position> {
    sort_up_next(order, current, lengths, i64::cmp)
}

pub fn reverse_up_next(order: &[Position], current: Position) -> Vec<Position> {
    let mut result = order.to_vec();
    result[up_next(order, current)..].reverse();
    result
}

/// Mixes up what is still to play, once: unlike shuffle mode, the new order can then be edited.
pub fn mix_up_next(order: &[Position], current: Position, seed: u64) -> Vec<Position> {
    let mut result = order.to_vec();
    let next = &mut result[up_next(order, current)..];
    let mut random = XorShift64Star::new(seed);
    for last in (1..next.len()).rev() {
        next.swap(last, random.below(last + 1));
    }
    result
}

fn up_next(order: &[Position], current: Position) -> usize {
    place_of(order, current).map_or(0, |place| place + 1)
}

/// A row of the queue, as far as its album goes.
#[derive(Debug, Clone, Deserialize)]
pub struct AlbumSong {
    /// In the list, in the order the songs were added.
    pub position: Position,
    pub path: String,
    pub album: String,
    pub artist: String,
}

/// The other songs of the album that plays, in the order they were added: for an album that is its
/// own, even while the queue is shuffled.
pub fn rest_of_album(songs: &[AlbumSong], current: Position) -> Vec<Position> {
    let Some(playing) = songs.iter().find(|song| song.position == current) else {
        return Vec::new();
    };
    let folder = folder_of(&playing.path);
    let is_on_it = |song: &&AlbumSong| {
        song.position != current
            && (albums::is_album(&playing.album, &playing.artist, &song.album, &song.artist)
                // Files in one folder may credit different artists, as a compilation's do.
                || (folder.is_some()
                    && !is_blank(&playing.album)
                    && case_key(playing.album.trim()) == case_key(song.album.trim())
                    && folder == folder_of(&song.path)))
    };
    let mut found: Vec<_> = songs
        .iter()
        .filter(is_on_it)
        .map(|song| song.position)
        .collect();
    found.sort_unstable();
    found
}

fn folder_of(path: &str) -> Option<String> {
    let path = Path::new(path);
    let folder = path.parent().filter(|_| path.is_absolute())?;
    // Put together again, so that it does not matter how its parts were separated.
    let folder: PathBuf = folder.components().collect();
    Some(case_key(&folder.to_string_lossy()))
}

/// An artist can have thousands of songs, which would take minutes to queue one by one. This many
/// are queued around the one picked, and a few before it stay within reach of Previous.
const MOST_QUEUED: usize = 200;
const QUEUED_BEFORE: usize = 25;

/// The part of a long list to queue: from `first` on, `count` songs, starting with the one at
/// `start` among them.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
pub struct Window {
    pub first: usize,
    pub count: usize,
    pub start: usize,
}

pub fn window(songs: usize, picked: usize) -> Window {
    let picked = picked.min(songs.saturating_sub(1));
    let first = picked.saturating_sub(QUEUED_BEFORE);
    Window {
        first,
        count: (songs - first).min(MOST_QUEUED),
        start: picked - first,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_long_list_is_queued_around_the_song_picked() {
        let of = |songs, picked| {
            let Window {
                first,
                count,
                start,
            } = window(songs, picked);
            (first, count, start)
        };
        assert_eq!(of(10, 3), (0, 10, 3));
        assert_eq!(of(3000, 1000), (975, 200, 25));
        assert_eq!(of(3000, 2999), (2974, 26, 25));
        assert_eq!(of(0, 0), (0, 0, 0));
    }

    #[test]
    fn the_rest_of_an_album_goes_by_artist_or_folder() {
        let root = if cfg!(windows) { "C:\\M" } else { "/m" };
        let song = |position, path: &str, album: &str, artist: &str| AlbumSong {
            position,
            path: path.replace('~', root),
            album: album.into(),
            artist: artist.into(),
        };
        let songs = [
            song(4, "~/x/5.mp3", "Hits", "Eve"),
            song(2, "~/x/3.mp3", "Hits", "Ann"),
            song(0, "~/x/1.mp3", " hits", "Bob feat. Ann"),
            song(1, "~/y/2.mp3", "Hits", "Cid"),
            song(3, "~/x/4.mp3", "Other", "Ann"),
            song(5, "spotify:track:1", "Hits", "Ann"),
        ];
        assert_eq!(rest_of_album(&songs, 2), [0, 4, 5]);
        assert!(rest_of_album(&songs, 9).is_empty());
        let untitled = [song(0, "~/x/1.mp3", "", "A"), song(1, "~/x/2.mp3", "", "A")];
        assert!(rest_of_album(&untitled, 0).is_empty());
    }

    const ORDER: [i32; 5] = [3, 0, 2, 4, 1];

    #[test]
    fn picked_tracks_move_around_the_current_one() {
        assert_eq!(play_next(&ORDER, 0, &[1, 3]), [0, 3, 1, 2, 4]);
        assert_eq!(play_last(&ORDER, 0, &[0, 2]), [3, 0, 4, 1, 2]);
        assert_eq!(move_before(&ORDER, 0, &[1], Some(2)), [3, 0, 1, 2, 4]);
        assert_eq!(move_before(&ORDER, 0, &[2, 4], Some(2)), ORDER);
        assert_eq!(nudge(&ORDER, 0, 2, -1), ORDER);
        assert_eq!(nudge(&ORDER, 0, 2, 1), [3, 0, 4, 2, 1]);
    }

    #[test]
    fn clearing_keeps_the_current_track() {
        assert_eq!(clear_up_next(&ORDER, 0), [3, 0]);
        assert_eq!(clear_played(&ORDER, 0), [0, 2, 4, 1]);
        assert_eq!(remove(&ORDER, 0, &[0, 3]), [0, 2, 4, 1]);
    }

    fn queued(path: &str, title: &str, artist: &str) -> QueuedSong {
        QueuedSong {
            path: path.into(),
            title: title.into(),
            artist: artist.into(),
        }
    }

    #[test]
    fn a_song_is_known_by_its_name_or_else_its_path() {
        let songs = ["a", "b", "B", "c", "A"].map(|path| queued(path, "", " "));
        assert_eq!(remove_duplicates(&ORDER, 0, &songs), [3, 0, 4]);
        let songs = [
            queued("1", "Song", "Band"),
            queued("2", "Other", "Band"),
            queued("3", "song", "band"),
            queued("4", "Song", ""),
            queued("5", "Other", "Someone"),
        ];
        assert_eq!(remove_duplicates(&ORDER, 0, &songs), [3, 0, 4, 1]);
    }

    #[test]
    fn what_is_up_next_is_sorted() {
        let names = ["z", "y", "Éclair", "east", "eclair"].map(str::to_owned);
        assert_eq!(sort_by_name(&ORDER, 0, &names), [3, 0, 4, 1, 2]);
        assert_eq!(sort_by_length(&ORDER, 0, &[9, 8, 5, 2, 5]), [3, 0, 4, 2, 1]);
        assert_eq!(sort_by_length(&ORDER, 0, &[1, 2]), ORDER);
    }

    #[test]
    fn mixing_leaves_what_has_played() {
        let mut mixed = mix_up_next(&ORDER, 0, 7);
        assert_eq!(mixed[..2], [3, 0]);
        mixed.sort_unstable();
        assert_eq!(mixed, [0, 1, 2, 3, 4]);
    }
}
