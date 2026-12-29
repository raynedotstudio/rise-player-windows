//! The same song from several places: a file, and the listener's libraries on streaming services. It is
//! one song to the listener, so it is listed once.

use std::collections::HashMap;
use std::sync::LazyLock;

use regex::Regex;

use super::artists::ArtistNames;
use super::hub::fold_case;
use super::IndexedItem;
use crate::text::match_key;

/// Services measure the same recording a little differently.
const SAME_LENGTH_MS: i64 = 4_000;
/// On the same album even an edit is the same song.
const SAME_ON_ALBUM_MS: i64 = 20_000;

/// "Song (feat. Someone)", "Song [with Someone]" and "Song - 2011 Remaster" are all "Song".
static EXTRAS: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(
        r"(?ix)
        \s*[(\[]\s*(?:feat\.?|ft\.?|featuring|with)\s[^)\]]*[)\]]
        | \s+(?:feat\.?|ft\.?|featuring)\s.*$
        | \s*(?:-\s*|[(\[]\s*)(?:\d{4}\s+)?(?:digital(?:ly)?\s+)?remaster(?:ed)?(?:\s+version)?(?:\s+\d{4})?\s*[)\]]?
        | \s*[(\[]\s*explicit\s*[)\]]",
    )
    .expect("a valid pattern")
});

/// Apple Music has these in the names of albums, and Spotify does not.
static ALBUM_EXTRAS: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"(?i)\s*-\s*(?:single|ep)\s*$|\s*[(\[]\s*explicit\s*[)\]]")
        .expect("a valid pattern")
});

/// Some names have no letters, as "÷" has not.
fn key_of(text: &str) -> String {
    let key = match_key(text);
    if key.is_empty() {
        fold_case(text.trim())
    } else {
        key
    }
}

/// What an album is known by, whichever place it is from.
pub fn album_key(title: &str) -> String {
    key_of(&ALBUM_EXTRAS.replace_all(title, ""))
}

fn song_key(title: &str) -> String {
    key_of(&EXTRAS.replace_all(title, ""))
}

/// The same for the same song from any place, where only its name is known. `None` without one.
pub fn song_id(title: &str, credit: &str, names: &ArtistNames) -> Option<(String, String)> {
    let artist = names.split(credit).first().map(|artist| key_of(artist))?;
    let title = song_key(title);
    (!title.is_empty() && !artist.is_empty()).then_some((title, artist))
}

/// Which items are the same song. An item is known by its place in the list.
#[derive(Debug, Default)]
pub struct Copies {
    /// Only the songs there are several of, with the places in order.
    songs: Vec<Vec<usize>>,
    song_of: HashMap<usize, usize>,
}

/// A song while its copies are looked for.
struct Song {
    first: usize,
    others: Vec<usize>,
}

impl Copies {
    /// `sources` are the ends of the parts of `items`, one for each place. Two songs of one place are
    /// never the same one: the listener has both on purpose.
    pub fn find(items: &[IndexedItem], sources: &[usize], names: &ArtistNames) -> Self {
        let mut songs: Vec<Song> = Vec::new();
        let mut by_title: HashMap<String, Vec<usize>> = HashMap::new();
        let mut start = 0;
        for &end in sources {
            let mut left: Vec<(usize, String)> = (start..end)
                .filter(|&at| !items[at].is_video)
                .filter_map(|at| Some((at, song_key(items[at].title.as_deref()?))))
                .filter(|(_, key)| !key.is_empty())
                .collect();
            if start > 0 {
                // Those on the same album first, so that a single does not take its place.
                for on_album in [true, false] {
                    left.retain(|(at, key)| {
                        let known = by_title.get(key).map_or(&[][..], Vec::as_slice);
                        let found = known
                            .iter()
                            .filter(|&&song| songs[song].last() < start)
                            .filter_map(|&song| {
                                let one = &items[songs[song].first];
                                Some((likeness(one, &items[*at], on_album, names)?, song))
                            })
                            .min();
                        if let Some((_, song)) = found {
                            songs[song].others.push(*at);
                        }
                        found.is_none()
                    });
                }
            }
            for (at, key) in left {
                by_title.entry(key).or_default().push(songs.len());
                songs.push(Song {
                    first: at,
                    others: Vec::new(),
                });
            }
            start = end;
        }
        let songs: Vec<Vec<usize>> = songs
            .into_iter()
            .filter(|song| !song.others.is_empty())
            .map(|song| std::iter::once(song.first).chain(song.others).collect())
            .collect();
        let song_of = songs
            .iter()
            .enumerate()
            .flat_map(|(song, places)| places.iter().map(move |&at| (at, song)))
            .collect();
        Self { songs, song_of }
    }

    /// All the places of the song an item is, in order. The first is the one to show and play.
    pub fn of<'a>(&'a self, at: &'a usize) -> &'a [usize] {
        self.song_of
            .get(at)
            .map_or(std::slice::from_ref(at), |&song| &self.songs[song])
    }
}

impl Song {
    fn last(&self) -> usize {
        self.others.last().copied().unwrap_or(self.first)
    }
}

/// How far apart two items of the same title are, or `None` when they are different songs.
fn likeness(a: &IndexedItem, b: &IndexedItem, on_album: bool, names: &ArtistNames) -> Option<i64> {
    let album = |item: &IndexedItem| album_key(item.album.as_deref().unwrap_or_default());
    let is_album = {
        let album = album(a);
        !album.is_empty() && album == self::album_key(b.album.as_deref().unwrap_or_default())
    };
    if on_album && !is_album {
        return None;
    }
    let (first, second) = (
        a.artist.as_deref().unwrap_or_default(),
        b.artist.as_deref().unwrap_or_default(),
    );
    // Spotify's library has the album's artist, which for a compilation is nobody in particular.
    let is_nobody = |name: &str| name.is_empty() || name.eq_ignore_ascii_case("Various Artists");
    let is_same_artist = share_an_artist(first, second, names)
        || is_album && (is_nobody(first) || is_nobody(second));
    if !is_same_artist {
        return None;
    }
    if a.duration_ms <= 0 || b.duration_ms <= 0 {
        return (is_album || first.eq_ignore_ascii_case(second)).then_some(0);
    }
    let apart = (a.duration_ms - b.duration_ms).abs();
    let most = if is_album {
        SAME_ON_ALBUM_MS
    } else {
        SAME_LENGTH_MS
    };
    (apart <= most).then_some(apart)
}

fn share_an_artist(a: &str, b: &str, names: &ArtistNames) -> bool {
    let theirs: Vec<String> = names.split(b).into_iter().map(key_of).collect();
    names
        .split(a)
        .into_iter()
        .any(|name| theirs.contains(&key_of(name)))
}

#[cfg(test)]
mod tests {
    use super::*;

    fn song(title: &str, album: &str, artist: &str, seconds: i64) -> IndexedItem {
        IndexedItem {
            title: Some(title.into()),
            album: Some(album.into()),
            artist: Some(artist.into()),
            duration_ms: seconds * 1000,
            ..IndexedItem::default()
        }
    }

    fn groups(items: &[IndexedItem], sources: &[usize]) -> Vec<Vec<usize>> {
        let credits = items.iter().filter_map(|item| item.artist.as_deref());
        Copies::find(items, sources, &ArtistNames::learn(credits)).songs
    }

    #[test]
    fn a_song_is_one_whichever_place_names_it() {
        let items = [
            song("Perfect", "\u{f7}", "Ed Sheeran", 263),
            song("Perfect Symphony", "\u{f7}", "Ed Sheeran", 265),
            song(
                "Come Together (Remastered 2009)",
                "Abbey Road",
                "The Beatles",
                259,
            ),
            // Apple Music
            song("Perfect", "Perfect - Single", "Ed Sheeran", 263),
            song("Perfect", "\u{f7}", "Ed Sheeran", 264),
            song("Come Together", "Abbey Road", "The Beatles", 260),
            // Spotify
            song("Come Together - 2019 Remaster", "1", "The Beatles", 258),
            song("Perfect (feat. Nobody)", "\u{f7}", "Ed Sheeran", 0),
        ];
        let found = groups(&items, &[3, 6, 8]);
        assert_eq!(found, [vec![0, 4, 7], vec![2, 5, 6]]);
    }

    #[test]
    fn different_songs_stay_apart() {
        let items = [
            song("Hello", "25", "Adele", 295),
            song("Hello", "25", "Adele", 295),
            song("Hello", "Can't Slow Down", "Lionel Richie", 250),
            song("Hello", "Live", "Adele", 330),
            song("Numb / Encore", "Hits", "Various Artists", 200),
        ];
        assert_eq!(groups(&items, &[2, 5]), Vec::<Vec<usize>>::new());
        // A place can have a song twice; only one of them is the other place's.
        let items = [items[0].clone(), items[1].clone(), items[0].clone()];
        assert_eq!(groups(&items, &[2, 3]), [vec![0, 2]]);
    }

    #[test]
    fn albums_are_known_without_what_only_one_service_adds() {
        assert_eq!(album_key("Perfect - Single"), album_key("perfect"));
        assert_eq!(album_key("\u{f7}"), "\u{f7}");
        assert_ne!(album_key("1989"), album_key("1989 (Taylor's Version)"));
    }
}
