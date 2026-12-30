//! The numbers of an album's songs once they were put in another order.

use serde::{Deserialize, Serialize};

/// A song, as it was before.
#[derive(Debug, Clone, Copy, Default, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct Numbered {
    pub disc: u32,
    /// 0 when it has none.
    pub track: u32,
    /// Whether its tags can be written.
    pub is_known: bool,
}

/// A line of the list the user sorts: the heading of a disc, or a song by its place before.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Line {
    Disc(u32),
    Song(usize),
}

/// Where a song is now.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
pub struct Place {
    pub song: usize,
    pub disc: u32,
    /// None for one that keeps the number it has.
    pub track: Option<u32>,
}

/// Gives each song the disc it is under, and new numbers to the songs of a disc whose order is not
/// what it was. The places come in the order of the lines.
pub fn number(songs: &[Numbered], lines: &[Line]) -> Vec<Place> {
    let song_at = |at: usize| songs.get(at).copied().unwrap_or_default();
    // One above the first heading is of that disc too.
    let heading = lines.iter().find_map(|line| match line {
        Line::Disc(disc) => Some(*disc),
        Line::Song(_) => None,
    });
    let mut disc = heading.unwrap_or_else(|| match lines.first() {
        Some(Line::Song(first)) => song_at(*first).disc,
        _ => 0,
    });
    let mut places = Vec::with_capacity(songs.len());
    for line in lines {
        match *line {
            Line::Disc(number) => disc = number,
            Line::Song(song) => places.push(Place {
                song,
                disc: if song_at(song).is_known {
                    disc
                } else {
                    song_at(song).disc
                },
                track: None,
            }),
        }
    }
    let mut discs: Vec<u32> = places.iter().map(|place| place.disc).collect();
    discs.sort_unstable();
    discs.dedup();
    for disc in discs {
        let old: Vec<usize> = (0..songs.len())
            .filter(|&song| songs[song].disc == disc)
            .collect();
        let on_disc = || places.iter().filter(|place| place.disc == disc);
        let now: Vec<usize> = on_disc().map(|place| place.song).collect();
        if now == old {
            continue;
        }
        let tracks = tracks_for(songs, &now, &old);
        let changed = places.iter_mut().filter(|place| place.disc == disc);
        for (place, track) in changed.zip(tracks) {
            place.track = song_at(place.song).is_known.then_some(track);
        }
    }
    places
}

/// The songs of an album that is not whole keep its numbers between them. Otherwise they count
/// from 1.
fn tracks_for(songs: &[Numbered], now: &[usize], old: &[usize]) -> Vec<u32> {
    let tracks = now.iter().map(|&at| songs.get(at).map_or(0, |s| s.track));
    let mut tracks: Vec<u32> = tracks.collect();
    tracks.sort_unstable();
    let are_the_same = now.len() == old.len() && now.iter().all(|song| old.contains(song));
    let are_apart = tracks.windows(2).all(|pair| pair[0] != pair[1]);
    if are_the_same && are_apart && tracks.first().is_some_and(|&first| first > 0) {
        tracks
    } else {
        (1..).take(now.len()).collect()
    }
}

#[cfg(test)]
mod tests {
    use super::Line::{Disc, Song};
    use super::*;

    fn songs(numbers: &[(u32, u32)]) -> Vec<Numbered> {
        let numbers = numbers.iter();
        numbers
            .map(|&(disc, track)| Numbered {
                disc,
                track,
                is_known: true,
            })
            .collect()
    }

    fn after(songs: &[Numbered], lines: &[Line]) -> Vec<(usize, u32, Option<u32>)> {
        let places = number(songs, lines).into_iter();
        places.map(|p| (p.song, p.disc, p.track)).collect()
    }

    #[test]
    fn songs_keep_the_numbers_they_have_between_them() {
        let some = songs(&[(1, 2), (1, 5), (1, 9)]);
        assert_eq!(
            after(&some, &[Song(2), Song(0), Song(1)]),
            [(2, 1, Some(2)), (0, 1, Some(5)), (1, 1, Some(9))]
        );
        let twice = songs(&[(1, 2), (1, 2)]);
        assert_eq!(
            after(&twice, &[Song(1), Song(0)]),
            [(1, 1, Some(1)), (0, 1, Some(2))]
        );
        assert_eq!(
            after(&some, &[Song(0), Song(1), Song(2)]),
            [(0, 1, None), (1, 1, None), (2, 1, None)]
        );
    }

    #[test]
    fn a_song_on_another_disc_makes_both_count_again() {
        let two = songs(&[(1, 1), (1, 2), (2, 1), (2, 2)]);
        let lines = [Disc(1), Song(0), Disc(2), Song(2), Song(1), Song(3)];
        assert_eq!(
            after(&two, &lines),
            [
                (0, 1, Some(1)),
                (2, 2, Some(1)),
                (1, 2, Some(2)),
                (3, 2, Some(3))
            ]
        );
        // Dropped above the first heading, and one that cannot be written.
        let mut two = two;
        two[3].is_known = false;
        let lines = [Song(2), Disc(1), Song(0), Song(1), Song(3), Disc(2)];
        assert_eq!(
            after(&two, &lines),
            [
                (2, 1, Some(1)),
                (0, 1, Some(2)),
                (1, 1, Some(3)),
                (3, 2, None)
            ]
        );
    }
}
