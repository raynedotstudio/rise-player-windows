//! Finds the catalogue song that is the same recording as a song in the listener's library. Apple
//! gives no catalogue id for some library songs, and its web player starts only catalogue songs
//! reliably.

use std::sync::LazyLock;

use regex::Regex;

use super::api::read_tracks;
use super::link::is_numeric;
use crate::streaming::albums;
use crate::streaming::model::Track;
use crate::streaming::node::read_or_default;
use crate::text::{pattern, same_ignoring_case};

/// Reissues trim or pad the ends by a second or two. A live or extended version differs by much more.
const DURATION_TOLERANCE_MS: i64 = 4000;

// Guests are written into some titles and left out of others for the same recording. Words such as
// "Live" and "Remix" stay, because they name a different one.
static GUEST_CREDIT: LazyLock<Regex> =
    LazyLock::new(|| pattern(r"(?i)\s*[(\[](?:feat\.?|ft\.?|featuring|with)\s[^)\]]*[)\]]"));

/// The song a library song's own response (read with `include=catalog`) describes, with its
/// catalogue id when Apple names one.
pub fn parse_library_song(json: &[u8]) -> Option<Track> {
    read_or_default(json, |root| {
        let mut song = read_tracks(root).tracks.into_iter().next()?;
        if !song.apple_music_id.as_deref().is_some_and(is_numeric) {
            let catalog = root.first("data").path(&["relationships", "catalog"]);
            if let Some(id) = catalog
                .list("data")
                .map(|song| song.text("id"))
                .find(|id| is_numeric(id))
            {
                song.apple_music_id = Some(id.to_owned());
            }
        }
        Some(song)
    })
}

/// The songs in a catalogue search's response, best match first as Apple ranks them.
pub fn parse_song_search(json: &[u8]) -> Vec<Track> {
    read_or_default(json, |root| {
        read_tracks(root.path(&["results", "songs"])).tracks
    })
}

/// The catalogue id of the candidate that is the same recording: the same title, a shared artist
/// and the same length, from the same album when there is a choice. `None` when none is, since
/// playing a different song is worse than looking elsewhere.
pub fn find_same(wanted: &Track, candidates: &[Track]) -> Option<String> {
    let id_of = |song: &Track| song.apple_music_id.clone().filter(|id| is_numeric(id));
    let songs = candidates.iter().filter(|song| id_of(song).is_some());
    find_recording(wanted, songs).and_then(id_of)
}

/// The candidate that is the same recording, as [`find_same`] says, whichever service it is on.
pub fn find_recording<'a>(
    wanted: &Track,
    candidates: impl Iterator<Item = &'a Track>,
) -> Option<&'a Track> {
    let title = title_key(&wanted.title);
    let mut other = None;
    for candidate in candidates {
        let same_length = wanted.duration <= 0
            || candidate.duration <= 0
            || (wanted.duration - candidate.duration).abs() <= DURATION_TOLERANCE_MS;
        if !same_length
            || !same_ignoring_case(&title_key(&candidate.title), &title)
            || !albums::share_an_artist(&candidate.artist, &wanted.artist)
        {
            continue;
        }
        if albums::is_same_album(&candidate.album, &wanted.album) {
            return Some(candidate);
        }
        other.get_or_insert(candidate);
    }
    other
}

/// What to search the catalogue for: the title without its guests, and the artist.
pub fn search_term(title: &str, artist: &str) -> String {
    format!("{} {artist}", GUEST_CREDIT.replace_all(title, ""))
        .trim()
        .to_owned()
}

fn title_key(title: &str) -> String {
    let plain = GUEST_CREDIT.replace_all(title, "").replace('’', "'");
    let letters: String = plain.chars().filter(|c| c.is_alphanumeric()).collect();
    if letters.is_empty() {
        plain.trim().to_owned()
    } else {
        letters
    }
}
