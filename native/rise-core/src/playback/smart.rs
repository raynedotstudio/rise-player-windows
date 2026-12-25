//! Picks songs from the user's own library that suit the song playing, for Smart queue when no
//! streaming service can recommend any: the same artists, genres and era score highest, and no
//! artist takes over the picks.

use std::collections::{HashMap, HashSet};

use serde::Deserialize;

use super::queue::XorShift64Star;
use super::taste::Liking;
use crate::text::match_key;

const SAME_ARTIST: f64 = 4.0;
const SHARED_GENRE: f64 = 3.0;
const SAME_ERA: f64 = 1.0;
const ERA_YEARS: u32 = 5;
const FAVOURITE: f64 = 2.5;
const FAVOURITE_ARTIST: f64 = 1.0;
/// One time in this many, a song to suggest less is treated like any other.
const LESS_ODDS: usize = 4;
const MOST_PER_ARTIST: usize = 2;

/// Enough about a song to judge how alike two songs are.
#[derive(Debug, Clone, Deserialize)]
pub struct SongTraits {
    pub title: String,
    pub artist: String,
    /// Tags can hold several genres ("Rock; Indie").
    pub genre: String,
    pub year: u32,
    #[serde(skip)]
    pub liking: Liking,
}

/// Whether a song to suggest less is held back this time.
pub(crate) fn is_held_back(random: &mut XorShift64Star) -> bool {
    random.below(LESS_ODDS) != 0
}

/// How two copies of a song from different sources are known to be the same.
pub fn song_key(title: &str, artist: &str) -> String {
    format!("{}|{}", match_key(title), match_key(artist))
}

struct Traits {
    /// The same song from any source has the same title and artist.
    song: (String, String),
    genres: HashSet<String>,
    year: u32,
}

impl Traits {
    fn of(song: &SongTraits) -> Self {
        Self {
            song: (match_key(&song.title), match_key(&song.artist)),
            genres: song
                .genre
                .split([';', ',', '/', '|'])
                .map(match_key)
                .filter(|genre| !genre.is_empty())
                .collect(),
            year: song.year,
        }
    }

    fn likeness(&self, seed: &Self) -> f64 {
        let mut score = 0.0;
        if !seed.song.1.is_empty() && self.song.1 == seed.song.1 {
            score += SAME_ARTIST;
        }
        if !self.genres.is_disjoint(&seed.genres) {
            score += SHARED_GENRE;
        }
        if seed.year > 0 && self.year > 0 && self.year.abs_diff(seed.year) <= ERA_YEARS {
            score += SAME_ERA;
        }
        score
    }
}

/// Where a song stands among the candidates, best first.
#[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord)]
enum Standing {
    Alike,
    Other,
    HeldBack,
}

struct Candidate {
    index: usize,
    artist: String,
    standing: Standing,
    score: f64,
}

/// Whether two songs have an artist, a genre or an era in common.
pub fn is_alike(song: &SongTraits, seed: &SongTraits) -> bool {
    Traits::of(song).likeness(&Traits::of(seed)) >= 1.0
}

/// The places in `library` of up to `count` songs like `seed`, best first with some variety. When
/// nothing is alike, songs are picked at random so the music keeps playing. Favourites come before
/// others as much alike, songs to suggest less mostly after everything else, and those never to
/// suggest not at all.
pub fn pick(
    seed: &SongTraits,
    library: &[SongTraits],
    count: usize,
    random_seed: u64,
) -> Vec<usize> {
    let seed = Traits::of(seed);
    let mut random = XorShift64Star::new(random_seed);
    let mut known = HashSet::from([seed.song.clone()]);
    let mut candidates: Vec<Candidate> = Vec::new();
    for (index, song) in library.iter().enumerate() {
        let liking = song.liking;
        let song = Traits::of(song);
        if liking == Liking::Never {
            continue;
        }
        if known.insert(song.song.clone()) {
            // A little randomness breaks ties, so the same library does not always give the same picks.
            let chance = random.below(1 << 20) as f64 / f64::from(1 << 20);
            let likeness = song.likeness(&seed);
            let standing = if liking == Liking::Less && is_held_back(&mut random) {
                Standing::HeldBack
            } else if likeness >= 1.0 {
                Standing::Alike
            } else {
                Standing::Other
            };
            let bonus = match liking {
                Liking::Favourite => FAVOURITE,
                Liking::FavouriteArtist => FAVOURITE_ARTIST,
                _ => 0.0,
            };
            candidates.push(Candidate {
                index,
                artist: song.song.1,
                standing,
                score: likeness + bonus + chance,
            });
        }
    }
    candidates.sort_by(|a, b| {
        let standing = a.standing.cmp(&b.standing);
        standing.then(b.score.total_cmp(&a.score))
    });

    // Alike songs first, keeping any one artist to a few; then, if still short, whatever is left.
    let mut picks: Vec<usize> = Vec::new();
    let mut per_artist: HashMap<&str, usize> = HashMap::new();
    for candidate in &candidates {
        if picks.len() == count || candidate.standing != Standing::Alike {
            break;
        }
        let taken = per_artist.entry(&candidate.artist).or_default();
        if *taken < MOST_PER_ARTIST {
            *taken += 1;
            picks.push(candidate.index);
        }
    }
    let chosen: HashSet<usize> = picks.iter().copied().collect();
    let missing = count - picks.len();
    picks.extend(
        candidates
            .iter()
            .map(|candidate| candidate.index)
            .filter(|index| !chosen.contains(index))
            .take(missing),
    );
    picks
}

#[cfg(test)]
mod tests {
    use super::*;

    fn song(title: &str, artist: &str, genre: &str, year: u32) -> SongTraits {
        SongTraits {
            title: title.into(),
            artist: artist.into(),
            genre: genre.into(),
            year,
            liking: Liking::Usual,
        }
    }

    #[test]
    fn alike_songs_come_first_without_repeats() {
        let seed = song("Seed", "One", "Rock; Indie", 2000);
        let library = [
            song("Far", "Else", "Jazz", 1950),
            song("Near", "Two", "indie", 2003),
            song("seed!", "ONE", "", 0),
            song("Own", "One", "Rock", 2001),
            song("own", "one", "", 0),
        ];
        assert_eq!(pick(&seed, &library, 5, 3), [3, 1, 0]);
        assert_eq!(pick(&seed, &library, 1, 3), [3]);
        assert!(pick(&seed, &library, 0, 3).is_empty());
    }

    #[test]
    fn the_listeners_taste_decides_among_alike_songs() {
        let seed = song("Seed", "One", "Rock", 2000);
        let liked = |title: &str, liking| SongTraits {
            liking,
            ..song(title, title, "Rock", 2001)
        };
        let library = [
            liked("Plain", Liking::Usual),
            liked("Never", Liking::Never),
            liked("Less", Liking::Less),
            liked("Loved", Liking::Favourite),
            SongTraits {
                liking: Liking::Favourite,
                ..song("Unlike", "Unlike", "Jazz", 1950)
            },
        ];
        let mut less_at = [0; 4];
        for random in 1..200 {
            let picks = pick(&seed, &library, 5, random);
            assert_eq!((picks.len(), picks[0]), (4, 3), "{picks:?}");
            less_at[picks.iter().position(|at| *at == 2).expect("last")] += 1;
        }
        // Sometimes it has its chance, but mostly even songs that are not alike come first.
        assert!(
            less_at[3] > 100 && less_at[1] + less_at[2] > 10,
            "{less_at:?}"
        );
    }
}
