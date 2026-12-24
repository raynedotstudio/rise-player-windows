//! Which albums and artists are the same: editions of one album, and credits that share an artist.

use std::collections::HashMap;
use std::sync::LazyLock;

use regex::Regex;
use serde::Deserialize;

use super::model::CatalogAlbum;
use crate::text::{case_key, is_blank, lower, pattern, same_ignoring_case};

const EDITION_WORDS: &str = "deluxe|expanded|edition|remaster(?:ed)?|anniversary|bonus|special|version|explicit|clean|complete|super|collector'?s|platinum|extended|reissue|legacy|sped up|slowed|tour|3am";

static BRACKETED: LazyLock<Regex> = LazyLock::new(|| {
    pattern(&format!(
        r"(?i)\s*[(\[][^)\]]*\b(?:{EDITION_WORDS})\b[^)\]]*[)\]]"
    ))
});
static DASHED: LazyLock<Regex> = LazyLock::new(|| {
    pattern(&format!(
        r"(?i)\s+[-–—]\s+[^-–—]*\b(?:{EDITION_WORDS})\b[^-–—]*$"
    ))
});
static FULL_EDITION: LazyLock<Regex> =
    LazyLock::new(|| pattern(r"(?i)\b(?:deluxe|expanded|complete|super|platinum|collector'?s)\b"));
static CREDIT_SEPARATOR: LazyLock<Regex> =
    LazyLock::new(|| pattern(r"(?i)[,;&/]|\s(?:feat\.?|ft\.?|featuring)\s"));

/// The album's title without its edition: "Midnights (3am Edition)", "Midnights - Deluxe" and
/// "Midnights" all give "midnights". Parts that name a different record ("Vol. 2", "Live at
/// Wembley") are kept.
pub fn base_title(title: &str) -> String {
    let text = BRACKETED.replace_all(title, " ");
    let text = DASHED.replace_all(&text, " ");
    let text = text.split_whitespace().collect::<Vec<_>>().join(" ");
    lower(text.trim_end_matches(['-', ':', ',', ' ']))
}

/// Whether two titles are editions of the same album.
pub fn is_same_album(a: &str, b: &str) -> bool {
    base_title(a) == base_title(b)
}

/// One album per base title, in the order each first appears: the edition with the most tracks,
/// then one named deluxe or expanded, then the explicit one. Singles are left out.
pub fn prefer_fullest_editions(albums: Vec<CatalogAlbum>) -> Vec<CatalogAlbum> {
    let mut best: Vec<CatalogAlbum> = Vec::new();
    let mut places: HashMap<String, usize> = HashMap::new();
    for album in albums {
        if album.is_single || is_blank(&album.title) {
            continue;
        }
        match places.get(&base_title(&album.title)) {
            Some(&place) => {
                if is_fuller(&album, &best[place]) {
                    best[place] = album;
                }
            }
            None => {
                places.insert(base_title(&album.title), best.len());
                best.push(album);
            }
        }
    }
    best
}

fn is_fuller(candidate: &CatalogAlbum, current: &CatalogAlbum) -> bool {
    if candidate.track_count != current.track_count {
        return candidate.track_count > current.track_count;
    }
    let deluxe = FULL_EDITION.is_match(&candidate.title);
    if deluxe != FULL_EDITION.is_match(&current.title) {
        return deluxe;
    }
    current.is_clean && !candidate.is_clean
}

/// The artists in a credit such as "A, B feat. C". A band whose own name holds a separator
/// ("Earth, Wind & Fire") splits the same way on both sides, so it still matches itself.
pub fn artist_names(credit: &str) -> Vec<&str> {
    CREDIT_SEPARATOR
        .split(credit)
        .map(str::trim)
        .filter(|name| !name.is_empty())
        .collect()
}

/// Whether two credits have an artist in common. Part of a name is not enough: "Eagles" is not
/// "Eagles of Death Metal".
pub fn share_an_artist(a: &str, b: &str) -> bool {
    let names: Vec<String> = artist_names(a).into_iter().map(case_key).collect();
    artist_names(b)
        .into_iter()
        .any(|name| names.contains(&case_key(name)))
}

/// Whether `title` and `artist` name the album. Titles compare whole: another edition is another
/// album here. The artists only have to share one, and when either side names none the title decides.
pub fn is_album(album_title: &str, album_artist: &str, title: &str, artist: &str) -> bool {
    !is_blank(title)
        && same_ignoring_case(album_title.trim(), title.trim())
        && (is_blank(album_artist) || is_blank(artist) || share_an_artist(album_artist, artist))
}

/// What a search found, as far as telling two results apart needs.
#[derive(Debug, Clone, Deserialize)]
pub struct Found {
    pub title: String,
    pub artist: String,
    pub album: String,
}

/// What two search results of one kind must share to be the same.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum FoundKind {
    /// The same song on another album (live, remastered) is another song.
    Songs,
    /// An artist is its name, which is the title.
    Artists,
    /// Albums, playlists and videos.
    Others,
}

/// The places in `found` of results that are not among `owned`, so that a service's results do not
/// repeat the library's.
pub fn not_owned(found: &[Found], owned: &[Found], kind: FoundKind) -> Vec<usize> {
    // By title first: few share one, so the closer look is at a handful.
    let mut by_title: HashMap<String, Vec<&Found>> = HashMap::new();
    for own in owned {
        by_title
            .entry(case_key(own.title.trim()))
            .or_default()
            .push(own);
    }
    let is_owned = |item: &Found| {
        let same_title = by_title.get(&case_key(item.title.trim()));
        same_title.is_some_and(|all| all.iter().any(|own| is_same_result(own, item, kind)))
    };
    (0..found.len()).filter(|&i| !is_owned(&found[i])).collect()
}

fn is_same_result(own: &Found, found: &Found, kind: FoundKind) -> bool {
    kind == FoundKind::Artists
        || is_album(&own.title, &own.artist, &found.title, &found.artist)
            && (kind != FoundKind::Songs
                || own.album.is_empty()
                || found.album.is_empty()
                || same_ignoring_case(own.album.trim(), found.album.trim()))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_services_results_leave_out_the_librarys() {
        let result = |title: &str, artist: &str, album: &str| Found {
            title: title.into(),
            artist: artist.into(),
            album: album.into(),
        };
        let owned = [result("One", "Band", "First")];
        let found = [
            result("one ", "BAND feat. Guest", "first"),
            result("One", "Band", "Live"),
            result("One", "Band", ""),
            result("One", "Other", "First"),
            result("Two", "Band", "First"),
        ];
        assert_eq!(not_owned(&found, &owned, FoundKind::Songs), [1, 3, 4]);
        assert_eq!(not_owned(&found, &owned, FoundKind::Others), [3, 4]);
        assert_eq!(not_owned(&found, &owned, FoundKind::Artists), [4]);
    }

    #[test]
    fn editions_share_a_base_title() {
        for title in [
            "Midnights",
            "Midnights (3am Edition)",
            "Midnights - Deluxe",
            "MIDNIGHTS [Explicit]",
        ] {
            assert_eq!(base_title(title), "midnights", "{title}");
        }
        assert_eq!(base_title("Hits - Vol. 2"), "hits - vol. 2");
        assert_eq!(base_title("Live (at Wembley)"), "live (at wembley)");
    }

    #[test]
    fn artists_match_whole_names_only() {
        assert!(share_an_artist("Main, Guest", "main feat. Other"));
        assert!(!share_an_artist("Eagles", "Eagles of Death Metal"));
        assert!(share_an_artist("Earth, Wind & Fire", "Earth, Wind & Fire"));
        assert!(is_album("Record", "", "record ", "Anyone"));
    }
}
