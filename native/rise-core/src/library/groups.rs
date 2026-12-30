//! How a library page is arranged: the groups of its rows and their order, and the choices its filter
//! menu has. A shell says what each row has, and gets back which rows belong together.

use std::cmp::Ordering;
use std::collections::HashMap;

use serde::{Deserialize, Serialize};

use super::hub::{compare_text, fold_case, HubKind, SortField};
use crate::streaming::model::Provider;

/// What a page is grouped by.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum GroupBy {
    None,
    Title,
    Album,
    Artist,
    Genre,
    TrackCount,
    Year,
    /// By day.
    Created,
    Modified,
    Length,
    Decade,
    /// Where the items are, in the bits of [`crate::media::source::from`].
    Source,
}

impl From<SortField> for GroupBy {
    fn from(field: SortField) -> Self {
        match field {
            SortField::Title => Self::Title,
            SortField::Album => Self::Album,
            SortField::Artist => Self::Artist,
            SortField::Genre => Self::Genre,
            SortField::TrackCount => Self::TrackCount,
            SortField::Year => Self::Year,
            SortField::Created => Self::Created,
            SortField::Modified => Self::Modified,
            SortField::Length => Self::Length,
        }
    }
}

impl GroupBy {
    /// Whether the groups go down at first. Those that are ranges of the sorted list go as it does.
    /// Otherwise the newest years and dates and the longest albums are more often wanted first.
    pub fn starts_descending(self, sort: SortField, descending: bool) -> bool {
        if self == Self::from(sort) {
            return descending;
        }
        use GroupBy::{Created, Decade, Modified, TrackCount, Year};
        matches!(self, TrackCount | Year | Decade | Created | Modified)
    }
}

/// How the rows are grouped, and which way the groups go.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub struct Grouping {
    pub by: GroupBy,
    pub descending: bool,
}

impl Grouping {
    /// The grouping once the list is sorted another way. Groups that were ranges of the sorted list
    /// stay so.
    pub fn after_sort(self, before: SortField, sort: SortField, descending: bool) -> Self {
        if self.by != GroupBy::from(before) {
            return self;
        }
        Self {
            by: sort.into(),
            descending,
        }
    }
}

/// What a row, or a group of them, has: a text, or a number. Dates are whole days, lengths are
/// milliseconds, and nothing or 0 is not known.
#[derive(Debug, Clone, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(untagged)]
pub enum Has {
    Number(i64),
    Text(String),
}

/// Rows that belong together, as positions in the list.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Group {
    /// The letter, name, count, year, day, first year of the decade, position in [`lengths`] or
    /// place. `None` when it is not known.
    pub key: Option<Has>,
    pub rows: Vec<usize>,
}

/// The groups in order, each with its rows in the order of the list. What is not known comes last,
/// whichever way the others go.
pub fn build(rows: &[Has], by: GroupBy, kind: HubKind, descending: bool) -> Vec<Group> {
    let mut places: HashMap<Option<Has>, usize> = HashMap::new();
    let mut groups: Vec<(i64, Group)> = Vec::new();
    for (at, row) in rows.iter().enumerate() {
        let key = key_of(row, by, kind);
        let folded = key.as_ref().map(|key| match key {
            Has::Text(text) => Has::Text(fold_case(text)),
            Has::Number(number) => Has::Number(*number),
        });
        let place = *places.entry(folded).or_insert(groups.len());
        if place == groups.len() {
            let rows = Vec::new();
            groups.push((rank_of(key.as_ref(), by), Group { key, rows }));
        }
        groups[place].1.rows.push(at);
    }
    groups.sort_by(|(rank, a), (other, b)| {
        let order = rank.cmp(other).then_with(|| match (&a.key, &b.key) {
            (Some(Has::Text(a)), Some(Has::Text(b))) => compare_text(a, b),
            _ => Ordering::Equal,
        });
        let order = if descending { order.reverse() } else { order };
        a.key.is_none().cmp(&b.key.is_none()).then(order)
    });
    groups.into_iter().map(|(_, group)| group).collect()
}

fn key_of(row: &Has, by: GroupBy, kind: HubKind) -> Option<Has> {
    match row {
        Has::Text(text) if by == GroupBy::Title => Some(Has::Text(first_letter(text))),
        Has::Text(text) => (!text.is_empty()).then(|| row.clone()),
        // Every album has some songs, and everything is somewhere.
        Has::Number(_) if matches!(by, GroupBy::TrackCount | GroupBy::Source) => Some(row.clone()),
        Has::Number(0) => None,
        Has::Number(ms) if by == GroupBy::Length => length_of(kind, *ms).map(Has::Number),
        Has::Number(year) if by == GroupBy::Decade => Some(Has::Number(year / 10 * 10)),
        Has::Number(_) => Some(row.clone()),
    }
}

fn rank_of(key: Option<&Has>, by: GroupBy) -> i64 {
    match key {
        // What is in one place comes before what is in several.
        Some(Has::Number(places)) if by == GroupBy::Source => {
            i64::from(places.count_ones()) * 16 + places
        }
        Some(Has::Number(number)) => *number,
        _ => 0,
    }
}

/// The letter a name is found under; `#` for one that starts with something else.
pub fn first_letter(name: &str) -> String {
    match name.chars().next().filter(|c| c.is_alphabetic()) {
        Some(letter) => letter.to_uppercase().collect(),
        None => "#".to_owned(),
    }
}

/// A place in the list of letters to jump to, with the group it is of, if any item starts with it.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Letter {
    pub letter: String,
    pub group: Option<usize>,
}

/// The letters to jump to in groups by title. Those that nothing starts with are among them, so that
/// the letters are always in the same places.
pub fn letters(groups: &[Group], descending: bool) -> Vec<Letter> {
    let all = ["&", "#"].map(str::to_owned).into_iter();
    let all = all.chain(('A'..='Z').map(String::from));
    let place = |letter: String| {
        let is_it = |group: &Group| matches!(&group.key, Some(Has::Text(key)) if *key == letter);
        let group = groups.iter().position(is_it);
        Letter { letter, group }
    };
    let mut letters: Vec<Letter> = all.map(place).collect();
    if descending {
        letters.reverse();
    }
    letters
}

/// The positions of these names in alphabetical order. `first` are kept before the rest, whichever
/// way that goes.
pub fn by_name(names: &[String], first: &[usize], descending: bool) -> Vec<usize> {
    let mut order: Vec<usize> = (0..names.len()).collect();
    order.sort_by(|a, b| {
        let named = compare_text(&names[*a], &names[*b]);
        let named = if descending { named.reverse() } else { named };
        first.contains(b).cmp(&first.contains(a)).then(named)
    });
    order
}

#[derive(Debug, Clone, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct AlbumSong {
    pub album: String,
    pub track_number: u32,
    pub title: String,
}

/// An artist's songs by album, each in the order of the album.
pub fn by_album(songs: &[AlbumSong]) -> Vec<Group> {
    let albums: Vec<Has> = songs
        .iter()
        .map(|song| Has::Text(song.album.trim().to_owned()))
        .collect();
    let mut groups = build(&albums, GroupBy::Album, HubKind::Songs, false);
    for group in &mut groups {
        group.rows.sort_by(|a, b| {
            let (a, b) = (&songs[*a], &songs[*b]);
            let by_number = a.track_number.cmp(&b.track_number);
            by_number.then_with(|| compare_text(&a.title, &b.title))
        });
    }
    groups
}

/// A range of lengths in whole minutes; the end is not in it.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
pub struct Length {
    pub from: Option<i64>,
    pub to: Option<i64>,
}

const fn length(from: Option<i64>, to: Option<i64>) -> Length {
    Length { from, to }
}

const SONG_LENGTHS: [Length; 4] = [
    length(None, Some(2)),
    length(Some(2), Some(5)),
    length(Some(5), Some(10)),
    length(Some(10), None),
];
const VIDEO_LENGTHS: [Length; 4] = [
    length(None, Some(5)),
    length(Some(5), Some(20)),
    length(Some(20), Some(60)),
    length(Some(60), None),
];

pub fn lengths(kind: HubKind) -> &'static [Length] {
    match kind {
        HubKind::Videos => &VIDEO_LENGTHS,
        _ => &SONG_LENGTHS,
    }
}

fn length_of(kind: HubKind, ms: i64) -> Option<i64> {
    let is_in = |length: &Length| length.to.map_or(true, |to| ms < to * 60_000);
    let at = lengths(kind).iter().position(is_in)?;
    i64::try_from(at).ok()
}

/// What a filter menu offers whatever the library has.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct UsualFilters {
    pub added_days: [u32; 4],
    /// The fewest stars.
    pub ratings: [u32; 5],
    /// Empty for albums and artists.
    pub lengths: &'static [Length],
}

pub fn usual_filters(kind: HubKind) -> UsualFilters {
    let has_length = matches!(kind, HubKind::Songs | HubKind::Videos);
    UsualFilters {
        added_days: [7, 30, 90, 365],
        ratings: [5, 4, 3, 2, 1],
        lengths: if has_length { lengths(kind) } else { &[] },
    }
}

/// Which songs every library page shows, while a streaming library is among them.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum SourceFilter {
    All,
    Local,
    /// Kept by older versions, which had one service: whichever that was.
    Streaming,
    AppleMusic,
    Spotify,
}

impl From<Provider> for SourceFilter {
    fn from(provider: Provider) -> Self {
        match provider {
            Provider::AppleMusic => Self::AppleMusic,
            Provider::Spotify => Self::Spotify,
        }
    }
}

impl SourceFilter {
    /// The filter while the library has songs from these services: everything when it asks for one
    /// that is not there, or when there is nothing to tell apart.
    pub fn in_force(self, services: &[Provider]) -> Self {
        let Some(first) = services.first() else {
            return Self::All;
        };
        match self {
            Self::All | Self::Local => self,
            Self::Streaming => (*first).into(),
            one if services.iter().any(|service| Self::from(*service) == one) => one,
            _ => Self::All,
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn texts(rows: &[&str]) -> Vec<Has> {
        rows.iter().map(|row| Has::Text((*row).into())).collect()
    }

    fn numbers(rows: &[i64]) -> Vec<Has> {
        rows.iter().map(|row| Has::Number(*row)).collect()
    }

    fn keys(groups: &[Group]) -> Vec<String> {
        let key = |group: &Group| match &group.key {
            Some(Has::Text(text)) => text.clone(),
            Some(Has::Number(number)) => number.to_string(),
            None => "?".into(),
        };
        groups.iter().map(key).collect()
    }

    #[test]
    fn what_is_not_known_is_last_either_way() {
        let rows = texts(&["rock", "", "Jazz", "Rock"]);
        let up = build(&rows, GroupBy::Genre, HubKind::Songs, false);
        assert_eq!(keys(&up), ["Jazz", "rock", "?"]);
        assert_eq!(up[1].rows, [0, 3]);
        let down = build(&rows, GroupBy::Genre, HubKind::Songs, true);
        assert_eq!(keys(&down), ["rock", "Jazz", "?"]);
    }

    #[test]
    fn numbers_go_by_their_size() {
        let years = numbers(&[1999, 0, 2004, 1991]);
        let by = |by, kind, rows: &[Has]| keys(&build(rows, by, kind, false));
        assert_eq!(
            by(GroupBy::Decade, HubKind::Albums, &years),
            ["1990", "2000", "?"]
        );
        let counts = numbers(&[10, 9, 10]);
        assert_eq!(
            by(GroupBy::TrackCount, HubKind::Albums, &counts),
            ["9", "10"]
        );
        // Apple Music and this device, this device, Spotify.
        let places = numbers(&[3, 1, 4]);
        assert_eq!(
            by(GroupBy::Source, HubKind::Songs, &places),
            ["1", "4", "3"]
        );
    }

    #[test]
    fn a_length_is_in_one_range() {
        let rows = numbers(&[119_999, 120_000, 0, 3_600_000]);
        let songs = build(&rows, GroupBy::Length, HubKind::Songs, false);
        assert_eq!(keys(&songs), ["0", "1", "3", "?"]);
        let videos = build(&rows, GroupBy::Length, HubKind::Videos, false);
        assert_eq!(keys(&videos), ["0", "3", "?"]);
    }

    #[test]
    fn letters_keep_their_places() {
        let rows = texts(&["élan", "abba", "1999", ""]);
        let groups = build(&rows, GroupBy::Title, HubKind::Songs, false);
        assert_eq!(keys(&groups), ["#", "A", "É"]);
        let all = letters(&groups, false);
        assert_eq!(all.len(), 28);
        assert_eq!(
            (all[1].group, all[2].group, all[3].group),
            (Some(0), Some(1), None)
        );
        assert_eq!(letters(&groups, true)[0].letter, "Z");
    }

    #[test]
    fn names_are_sorted_after_the_first_ones() {
        let names = ["b", "Favourites", "A"].map(str::to_owned);
        assert_eq!(by_name(&names, &[1], false), [1, 2, 0]);
        assert_eq!(by_name(&names, &[1], true), [1, 0, 2]);
    }

    #[test]
    fn an_artists_songs_are_in_the_order_of_their_albums() {
        let song = |album: &str, track_number, title: &str| AlbumSong {
            album: album.into(),
            track_number,
            title: title.into(),
        };
        let songs = [
            song("Two", 2, "a"),
            song(" ", 1, "lost"),
            song("one", 0, "z"),
            song("two", 1, "b"),
            song("One", 0, "y"),
        ];
        let groups = by_album(&songs);
        assert_eq!(keys(&groups), ["one", "Two", "?"]);
        assert_eq!(
            (&groups[0].rows, &groups[1].rows),
            (&vec![4, 2], &vec![3, 0])
        );
    }

    #[test]
    fn groups_follow_the_list_they_are_ranges_of() {
        let by_year = Grouping {
            by: GroupBy::Year,
            descending: false,
        };
        let after = by_year.after_sort(SortField::Year, SortField::Title, true);
        assert_eq!((after.by, after.descending), (GroupBy::Title, true));
        assert_eq!(
            by_year.after_sort(SortField::Title, SortField::Album, true),
            by_year
        );
        assert!(!GroupBy::Year.starts_descending(SortField::Year, false));
        assert!(GroupBy::Year.starts_descending(SortField::Title, false));
        assert!(!GroupBy::Genre.starts_descending(SortField::Title, true));
    }

    #[test]
    fn a_filter_for_a_service_that_is_gone_shows_everything() {
        use Provider::{AppleMusic, Spotify};
        for (chosen, services, shown) in [
            (SourceFilter::Local, &[][..], SourceFilter::All),
            (SourceFilter::Local, &[Spotify][..], SourceFilter::Local),
            (
                SourceFilter::Streaming,
                &[Spotify][..],
                SourceFilter::Spotify,
            ),
            (SourceFilter::AppleMusic, &[Spotify][..], SourceFilter::All),
            (
                SourceFilter::AppleMusic,
                &[Spotify, AppleMusic][..],
                SourceFilter::AppleMusic,
            ),
        ] {
            assert_eq!(chosen.in_force(services), shown);
        }
    }
}
