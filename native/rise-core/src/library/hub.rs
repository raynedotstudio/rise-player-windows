//! The browsable library: songs, albums, artists and videos built from the index, plus sorting,
//! search and suggestions over them.
//!
//! A [`HubCatalog`] is built once per library change. Pages read its sections, or a scoped view
//! (one artist, or a fixed set of files), and search refers back to section entries by position
//! so a shell can keep one view object per entry across keystrokes.

use std::cmp::Ordering;
use std::collections::{HashMap, HashSet};
use std::path::Path;

use serde::{Deserialize, Serialize};

use super::artists::{guests_in_title, ArtistNames};
use super::copies::{album_key, Copies};
use super::search::{normalize_for_search, score_search_entry};
use super::IndexedItem;
use crate::media::source::{from, is, kinds_of, place_of};
use crate::playback::smart::{self, SongTraits};
use crate::playback::taste::{Liking, Taste};
use crate::streaming::albums::is_album;
use crate::streaming::model::{LibrarySong, Provider};
use crate::text::{same_ignoring_case, words};

/// The sections of the library, in the order search lists them.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum HubKind {
    Songs,
    Albums,
    Artists,
    Videos,
}

impl HubKind {
    pub const ALL: [Self; 4] = [Self::Songs, Self::Albums, Self::Artists, Self::Videos];

    fn slot(self) -> usize {
        self as usize
    }
}

/// What a library search is limited to.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum SearchFilter {
    #[default]
    All,
    Songs,
    Albums,
    Artists,
    Videos,
}

impl SearchFilter {
    fn includes(self, kind: HubKind) -> bool {
        self == Self::All || self == Self::from(kind)
    }
}

impl From<HubKind> for SearchFilter {
    fn from(kind: HubKind) -> Self {
        match kind {
            HubKind::Songs => Self::Songs,
            HubKind::Albums => Self::Albums,
            HubKind::Artists => Self::Artists,
            HubKind::Videos => Self::Videos,
        }
    }
}

/// The column entries are ordered by.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum SortField {
    #[default]
    Title,
    Album,
    Artist,
    Genre,
    TrackCount,
    Year,
    Created,
    Modified,
    Length,
}

/// One row on a library page: a single file for songs and videos, a group of files for albums
/// and artists. Times are Unix epoch milliseconds.
#[derive(Debug, Clone, PartialEq, Default, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct HubEntry {
    pub title: String,
    pub album: String,
    pub artist: String,
    pub genre: String,
    pub year: u32,
    pub track_number: u32,
    pub track_count: usize,
    pub created_ms: i64,
    pub modified_ms: i64,
    pub duration_ms: i64,
    /// The file's rating, or for a group the mean of its rated files; `None` when unrated.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub rating: Option<f64>,
    /// The file name with extension; empty for groups.
    pub file_name: String,
    pub paths: Vec<String>,
    /// Where else a song is: its copies in other places. For a group, one song from each place that
    /// `paths` has none of.
    #[serde(skip_serializing_if = "Vec::is_empty")]
    pub elsewhere: Vec<String>,
    pub is_video: bool,
    /// The cover of a song or album from a streaming service, which has no file to read one from.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub artwork_url: Option<String>,
    /// Everywhere the item, or some of its songs, can be played from, in the bits of [`from`].
    pub source: u32,
    /// False for a link to a service that was put in a playlist by hand. The songs a service's own
    /// player plays come from the listener's library there.
    pub in_library: bool,
}

impl HubEntry {
    /// A file that the library knows nothing about.
    pub fn of_file(path: &str) -> Self {
        Self {
            title: file_name(path).to_owned(),
            file_name: file_name(path).to_owned(),
            track_count: 1,
            paths: vec![path.to_owned()],
            ..Self::default()
        }
        .placed()
    }

    fn placed(mut self) -> Self {
        self.in_library = true;
        for path in &self.paths {
            let place = place_of(path);
            if place != from::LOCAL && self.source & place == 0 {
                self.in_library &= kinds_of(path) & (is::APPLE_MUSIC | is::SPOTIFY) != 0;
            }
            self.source |= place;
        }
        for path in &self.elsewhere {
            self.source |= place_of(path);
        }
        if self.source == 0 {
            self.source = from::LOCAL;
        }
        self
    }
}

/// An artist like another.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct RelatedArtist {
    pub name: String,
    /// Their songs in the library; empty for one who is not in it.
    pub paths: Vec<String>,
}

const MOST_RELATED: usize = 24;

/// The genre most of these are of, one for each song; `None` when none is known.
pub fn main_genre(genres: &[String]) -> Option<&str> {
    let named = genres.iter().filter(|genre| !genre.trim().is_empty());
    let mut counts: Vec<(String, &str, usize)> = Vec::new();
    for genre in named {
        let key = fold_case(genre);
        match counts.iter_mut().find(|(known, ..)| *known == key) {
            Some((.., count)) => *count += 1,
            None => counts.push((key, genre, 1)),
        }
    }
    // The first of those with as many.
    let most = counts.iter().rev().max_by_key(|(.., count)| *count);
    most.map(|(_, genre, _)| *genre)
}

/// Where songs are.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum HubSource {
    /// Files on this computer.
    Local,
    /// The listener's library on any streaming service.
    Streaming,
    AppleMusic,
    Spotify,
}

/// A narrower view of one section, for detail pages.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct HubScope {
    /// Only files that credit this artist, alone or with others (compared without regard to case).
    #[serde(default)]
    pub artist: Option<String>,
    /// Only these files (compared without regard to case).
    #[serde(default)]
    pub paths: Option<Vec<String>>,
    #[serde(default)]
    pub source: Option<HubSource>,
    #[serde(default)]
    pub filter: Option<HubFilter>,
}

/// What a page is filtered by. A song or video has to have all of it. An album or artist stays whole
/// when any of its songs has, but it is an album's own rating that counts.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct HubFilter {
    /// Only these files (compared without regard to case), such as the favourites.
    pub among: Option<Vec<String>>,
    pub genre: Option<String>,
    /// The first year of one, such as 1990.
    pub decade: Option<u32>,
    pub added_since_ms: Option<i64>,
    pub min_rating: Option<f64>,
    pub min_length_ms: Option<i64>,
    /// Shorter than this.
    pub max_length_ms: Option<i64>,
}

impl HubFilter {
    /// Whether an item has all of it but [`Self::among`].
    fn allows(&self, item: &IndexedItem, by_file: bool) -> bool {
        self.genre.as_ref().map_or(true, |genre| {
            genres_of(item).any(|own| same_ignoring_case(own, genre))
        }) && self
            .decade
            .map_or(true, |decade| decade_of(item.year) == Some(decade))
            && self
                .added_since_ms
                .map_or(true, |since| item.created_ms >= since)
            && self
                .min_length_ms
                .map_or(true, |least| item.duration_ms >= least)
            && self
                .max_length_ms
                .map_or(true, |most| (1..most).contains(&item.duration_ms))
            && (!by_file || self.has_rating(item.rating))
    }

    fn has_rating(&self, rating: Option<f64>) -> bool {
        self.min_rating
            .map_or(true, |least| rating.is_some_and(|rating| rating >= least))
    }
}

/// What a section can be filtered by: only what it has.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct FilterChoices {
    /// In alphabetical order.
    pub genres: Vec<String>,
    /// The latest first.
    pub decades: Vec<u32>,
    pub has_ratings: bool,
}

/// A file can name several genres. Apple Music has some with a slash or a comma in their name.
fn genres_of(item: &IndexedItem) -> impl Iterator<Item = &str> {
    genres_in(item.genre.as_deref().unwrap_or(""))
}

pub(super) fn genres_in(text: &str) -> impl Iterator<Item = &str> {
    let genres = text.split(';').map(str::trim);
    genres.filter(|genre| !genre.is_empty())
}

fn decade_of(year: u32) -> Option<u32> {
    (year >= 1000).then_some(year / 10 * 10)
}

/// A search over the catalog's sections.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SearchRequest {
    pub query: String,
    #[serde(default)]
    pub filter: SearchFilter,
    #[serde(default)]
    pub sort: SortField,
    #[serde(default)]
    pub descending: bool,
}

/// The matches in one section, as positions in [`HubCatalog::entries`] for that section.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct SearchSection {
    pub kind: HubKind,
    pub entries: Vec<usize>,
}

/// The sidecar files read as a song's lyrics, in order of preference.
const LYRICS_SIDECARS: [&str; 3] = ["elrc", "lrc", "txt"];

/// The library as its pages see it. Hidden files are left out of every section and of search.
#[derive(Debug, Default)]
pub struct HubCatalog {
    /// The files, and then the songs of each streaming library.
    items: Vec<IndexedItem>,
    file_count: usize,
    /// Which service the songs before each place are from, after the files.
    services: Vec<(usize, Provider)>,
    copies: Copies,
    /// The covers of the streaming library, by folded path.
    covers: HashMap<String, String>,
    visible: Vec<usize>,
    sections: [Vec<HubEntry>; 4],
    /// How this library's credits split into artists, learnt from all of them.
    names: ArtistNames,
    /// Normalised lyrics by folded path, for songs whose lyrics are known.
    lyrics: HashMap<String, String>,
}

impl HubCatalog {
    pub fn new(items: Vec<IndexedItem>, hidden: &[String]) -> Self {
        Self::fused(items, &[], hidden)
    }

    /// As [`HubCatalog::new`], with the listener's libraries on streaming services, whose songs join
    /// every section and search as if they were files. A song that is in several places is listed
    /// once, as the first of them has it.
    pub fn fused(
        mut items: Vec<IndexedItem>,
        streamed: &[(Provider, &[LibrarySong])],
        hidden: &[String],
    ) -> Self {
        let file_count = items.len();
        let mut services = Vec::new();
        let mut covers = HashMap::new();
        for (provider, songs) in streamed {
            items.extend(songs.iter().map(as_item));
            services.push((items.len(), *provider));
            for song in *songs {
                let url = song.artwork_url.as_ref();
                if let Some(url) = url.filter(|url| !url.trim().is_empty()) {
                    covers.insert(fold_case(&song.path), url.clone());
                }
            }
        }
        let music = items.iter().filter(|item| !item.is_video);
        let names = ArtistNames::learn(music.filter_map(|item| item.artist.as_deref()));
        let ends = services.iter().map(|(end, _)| *end);
        let ends: Vec<usize> = std::iter::once(file_count).chain(ends).collect();
        let copies = Copies::find(&items, &ends, &names);
        let mut catalog = Self {
            items,
            file_count,
            services,
            copies,
            covers,
            visible: Vec::new(),
            sections: Default::default(),
            names,
            lyrics: HashMap::new(),
        };
        // Hiding a song hides all its copies.
        let hidden: HashSet<String> = hidden.iter().map(|p| fold_case(p)).collect();
        let is_hidden = |at: &usize| hidden.contains(&fold_case(&catalog.items[*at].path));
        let visible = (0..catalog.items.len())
            .filter(|at| hidden.is_empty() || !catalog.copies.of(at).iter().any(is_hidden));
        catalog.visible = visible.collect();
        catalog.sections = HubKind::ALL.map(|kind| catalog.build(kind, &catalog.visible));
        catalog
    }

    /// `None` for a file.
    fn service_of(&self, at: usize) -> Option<Provider> {
        if at < self.file_count {
            return None;
        }
        let service = self.services.iter().find(|(end, _)| at < *end);
        service.map(|(_, provider)| *provider)
    }

    fn is_from(&self, at: usize, source: HubSource) -> bool {
        let service = self.service_of(at);
        match source {
            HubSource::Local => service.is_none(),
            HubSource::Streaming => service.is_some(),
            HubSource::AppleMusic => service == Some(Provider::AppleMusic),
            HubSource::Spotify => service == Some(Provider::Spotify),
        }
    }

    /// Every entry of a section, in index order (by file name for songs and videos, by first
    /// appearance for albums and artists).
    pub fn entries(&self, kind: HubKind) -> &[HubEntry] {
        &self.sections[kind.slot()]
    }

    /// A section built from only the visible files `scope` allows.
    pub fn scoped(&self, kind: HubKind, scope: &HubScope) -> Vec<HubEntry> {
        let artist = scope.artist.as_deref().map(fold_case);
        let paths: Option<HashSet<String>> = scope
            .paths
            .as_ref()
            .map(|paths| paths.iter().map(|p| fold_case(p)).collect());
        let is_wanted = |at: &usize| {
            let item = &self.items[*at];
            scope
                .source
                .map_or(true, |source| self.is_from(*at, source))
                && artist.as_ref().map_or(true, |artist| {
                    item.artist
                        .as_deref()
                        .is_some_and(|credit| self.names.credits(credit, artist))
                })
                && paths
                    .as_ref()
                    .map_or(true, |set| set.contains(&fold_case(&item.path)))
        };
        let all: Vec<usize> = self.visible.iter().copied().filter(is_wanted).collect();
        let Some(filter) = &scope.filter else {
            return self.build(kind, &all);
        };
        // Whichever of its copies is a favourite, the song is one.
        let among: Option<HashSet<usize>> = filter.among.as_ref().map(|paths| {
            let paths: HashSet<String> = paths.iter().map(|path| fold_case(path)).collect();
            (0..self.items.len())
                .filter(|&at| paths.contains(&fold_case(&self.items[at].path)))
                .map(|at| self.copies.of(&at)[0])
                .collect()
        });
        let is_file = matches!(kind, HubKind::Songs | HubKind::Videos);
        // A song is wanted when any of its copies is, but is shown as it always is.
        let wanted: HashSet<usize> = all
            .iter()
            .filter(|at| {
                let song = self.copies.of(at)[0];
                among.as_ref().map_or(true, |among| among.contains(&song))
                    && filter.allows(&self.items[**at], is_file)
            })
            .map(|at| self.copies.of(at)[0])
            .collect();
        let is_wanted = |at: &usize| wanted.contains(&self.copies.of(at)[0]);
        let some: Vec<usize> = all.iter().copied().filter(is_wanted).collect();
        let entries = self.build(kind, &some);
        if is_file {
            return entries;
        }
        let key = |title: &str| match kind {
            HubKind::Albums => album_key(title),
            _ => fold_case(title),
        };
        let titles: HashSet<String> = entries.iter().map(|e| key(&e.title)).collect();
        let mut entries = self.build(kind, &all);
        entries.retain(|e| titles.contains(&key(&e.title)) && filter.has_rating(e.rating));
        entries
    }

    /// What there is to filter a section by.
    pub fn filter_choices(&self, kind: HubKind) -> FilterChoices {
        let mut genres: HashMap<String, &str> = HashMap::new();
        let mut decades = HashSet::new();
        let mut has_ratings = false;
        let is_video = kind == HubKind::Videos;
        for item in self.visible_items().filter(|i| i.is_video == is_video) {
            for genre in genres_of(item) {
                genres.entry(fold_case(genre)).or_insert(genre);
            }
            decades.extend(decade_of(item.year));
            has_ratings |= item.rating.is_some_and(|rating| rating > 0.0);
        }
        let mut genres: Vec<(String, &str)> = genres.into_iter().collect();
        genres.sort_unstable();
        let mut decades: Vec<u32> = decades.into_iter().collect();
        decades.sort_unstable_by(|a, b| b.cmp(a));
        FilterChoices {
            genres: genres.into_iter().map(|(_, g)| g.to_owned()).collect(),
            decades,
            has_ratings,
        }
    }

    /// One row per path, in the order given, for playlists. Paths missing from the index (or
    /// hidden) still get a row named after the file.
    pub fn rows_for_paths(&self, paths: &[String]) -> Vec<HubEntry> {
        let wanted: HashSet<String> = paths.iter().map(|path| fold_case(path)).collect();
        let mut by_path: HashMap<String, usize> = HashMap::new();
        for (at, item) in self.items.iter().enumerate() {
            let path = fold_case(&item.path);
            if wanted.contains(&path) {
                by_path.entry(path).or_insert(at);
            }
        }
        paths
            .iter()
            .map(|path| match by_path.get(&fold_case(path)) {
                Some(&at) => self.file_entry(at, music_title(&self.items[at])),
                None => HubEntry::of_file(path),
            })
            .collect()
    }

    /// The album that holds any of the songs, or else the one of this name.
    pub fn find_album(&self, songs: &[String], title: &str, artist: &str) -> Option<&HubEntry> {
        let songs: HashSet<String> = songs.iter().map(|path| fold_case(path)).collect();
        let albums = self.entries(HubKind::Albums);
        // An album lists one copy of each song, and the song may be another.
        let copies = (0..self.items.len())
            .filter(|&at| songs.contains(&fold_case(&self.items[at].path)))
            .flat_map(|at| self.copies.of(&at).to_vec());
        let songs: HashSet<&str> = copies.map(|at| self.items[at].path.as_str()).collect();
        let holds_one = |album: &&HubEntry| {
            let mut paths = album.paths.iter();
            paths.any(|path| songs.contains(path.as_str()))
        };
        let by_song = albums.iter().find(holds_one);
        by_song.or_else(|| {
            let mut albums = albums.iter();
            albums.find(|album| is_album(&album.title, &album.artist, title, artist))
        })
    }

    /// The songs of an album, in its order.
    pub fn album_songs(&self, songs: &[String]) -> Vec<HubEntry> {
        let scope = HubScope {
            paths: Some(songs.to_vec()),
            ..HubScope::default()
        };
        let mut songs = self.scoped(HubKind::Songs, &scope);
        songs.sort_by_cached_key(|song| (song.track_number, fold_case(&song.title)));
        songs
    }

    /// The album that a page is of after its songs, `title` until then, were edited: the one that most
    /// of them are in now. So editing one song does not take the page elsewhere, and renaming the album
    /// does. `None` when the last of them has gone.
    pub fn album_after_edit(&self, songs: &[String], title: &str) -> Option<&HubEntry> {
        let scope = HubScope {
            paths: Some(songs.to_vec()),
            ..HubScope::default()
        };
        let title = fold_case(title);
        let parts = self.scoped(HubKind::Albums, &scope);
        let most = parts.iter().rev().max_by_key(|part| {
            let is_same = fold_case(&part.title) == title;
            (part.track_count, is_same)
        })?;
        self.find_album(&most.paths, &most.title, &most.artist)
    }

    /// The artist whose page a song opens, when several are credited: the one that `credit` names
    /// alone, or else the first.
    pub fn lead_artist(&self, songs: &[String], credit: &str) -> Option<String> {
        let scope = HubScope {
            paths: Some(songs.to_vec()),
            ..HubScope::default()
        };
        let artists = self.scoped(HubKind::Artists, &scope);
        let credited = fold_case(credit);
        let named = artists.iter().find(|a| fold_case(&a.title) == credited);
        named.or(artists.first()).map(|artist| artist.title.clone())
    }

    /// The artists to show with one: those of the library with songs of `genre`, and then those a
    /// service says are `similar`.
    pub fn related(
        &self,
        artist: &str,
        genre: Option<&str>,
        similar: &[String],
    ) -> Vec<RelatedArtist> {
        let genre = genre.map(fold_case);
        let songs = self.visible_items().filter(|item| {
            let own = item.genre.as_deref().map(fold_case);
            !item.is_video && genre.is_some() && own == genre
        });
        let alike: HashSet<&str> = songs.map(|item| item.path.as_str()).collect();
        let artists = self.entries(HubKind::Artists);
        let here = artists
            .iter()
            .filter(|artist| artist.paths.iter().any(|path| alike.contains(&**path)))
            .map(|artist| &artist.title);
        let mut seen = HashSet::from([fold_case(artist)]);
        let new = here
            .chain(similar)
            .filter(|name| seen.insert(fold_case(name)));
        let names: Vec<&String> = new.take(MOST_RELATED).collect();
        let paths_of = |name: &str| {
            let name = fold_case(name);
            let known = artists
                .iter()
                .find(|artist| fold_case(&artist.title) == name);
            known.map_or_else(Vec::new, |artist| artist.paths.clone())
        };
        let names = names.into_iter().map(|name| RelatedArtist {
            paths: paths_of(name),
            name: name.clone(),
        });
        names.collect()
    }

    /// The artist of the library that someone a song credits is, by a name that can be written a little
    /// differently. Most writers and producers are none.
    pub fn person(&self, name: &str) -> Option<&str> {
        let key = |name: &str| words(name, &[]).concat();
        let wanted = key(name);
        let artists = self.entries(HubKind::Artists);
        let mut named = artists.iter().map(|artist| artist.title.as_str());
        named.find(|title| !wanted.is_empty() && key(title) == wanted)
    }

    /// Whether any song credits this artist.
    pub fn has_artist(&self, name: &str) -> bool {
        let name = fold_case(name);
        self.entries(HubKind::Songs)
            .iter()
            .any(|song| self.names.credits(&song.artist, &name))
    }

    /// Songs like `song`, for Smart queue (see [`smart::pick`]). `exclude` holds the paths and the
    /// [`smart::song_key`]s of songs to leave out. With `only_favourites` nothing else is given, and
    /// none that is not alike.
    pub fn similar(
        &self,
        song: &SongTraits,
        exclude: &[String],
        taste: &Taste,
        only_favourites: bool,
        count: usize,
        random_seed: u64,
    ) -> Vec<&HubEntry> {
        let exclude: HashSet<String> = exclude.iter().map(|key| fold_case(key)).collect();
        let seed = song;
        let (songs, traits): (Vec<&HubEntry>, Vec<SongTraits>) = self
            .entries(HubKind::Songs)
            .iter()
            .filter(|song| !song.is_video)
            .filter(|song| song.paths.iter().all(|p| !exclude.contains(&fold_case(p))))
            .filter(|song| {
                let key = smart::song_key(&song.title, &song.artist);
                !exclude.contains(&fold_case(&key))
            })
            .map(|song| {
                let traits = SongTraits {
                    title: song.title.clone(),
                    artist: song.artist.clone(),
                    genre: song.genre.clone(),
                    year: song.year,
                    liking: taste.of(&song.paths[0], &song.title, &song.artist),
                };
                (song, traits)
            })
            .filter(|(_, traits)| {
                let is_wanted = || traits.liking == Liking::Favourite;
                !only_favourites || (is_wanted() && smart::is_alike(traits, seed))
            })
            .unzip();
        let picks = smart::pick(seed, &traits, count, random_seed);
        picks.into_iter().map(|index| songs[index]).collect()
    }

    /// The artists `credits` (one per song) name, most credited first and otherwise in the order they
    /// first appear. The songs need not be in the library; it only decides which joined credits are
    /// one name.
    pub fn artists_in(&self, credits: &[String]) -> Vec<String> {
        most_named(credits.iter().flat_map(|credit| self.names.split(credit)))
    }

    /// Every artist of a song, in order: those in its credit, and then the guests only its title names.
    pub fn artists_of<'a>(&self, title: &'a str, credit: &'a str) -> Vec<&'a str> {
        let mut artists = self.names.split(credit);
        let titled = guests_in_title(title).map(|guests| self.names.split(guests));
        for name in titled.unwrap_or_default() {
            if !artists.iter().any(|n| fold_case(n) == fold_case(name)) {
                artists.push(name);
            }
        }
        artists
    }

    /// The artists who appear on an album by `album_artist` without it being theirs, in the order of
    /// [`Self::artists_in`]. A song names its guests in its credit, its title, or both.
    pub fn featured_on(
        &self,
        album_artist: &str,
        titles: &[String],
        credits: &[String],
    ) -> Vec<String> {
        let mut own: Vec<String> = vec![fold_case(album_artist.trim())];
        own.extend(self.names.split(album_artist).into_iter().map(fold_case));
        let songs = titles.iter().zip(credits);
        most_named(songs.flat_map(|(title, credit)| {
            let mut guests = self.artists_of(title, credit);
            guests.retain(|name| !own.contains(&fold_case(name)));
            guests
        }))
    }

    /// Records a song's lyrics for search. Blank text forgets them.
    pub fn set_lyrics(&mut self, path: &str, text: &str) {
        let normalized = normalize_for_search(&strip_lrc_timestamps(text));
        if normalized.is_empty() {
            self.lyrics.remove(&fold_case(path));
        } else {
            self.lyrics.insert(fold_case(path), normalized);
        }
    }

    /// Visible songs whose lyrics are not known yet, for a caller to look up (see
    /// [`read_sidecar_lyrics`]) without holding the catalog while it reads files.
    pub fn songs_without_lyrics(&self) -> Vec<String> {
        self.entries(HubKind::Songs)
            .iter()
            .filter_map(|song| song.paths.first())
            .filter(|path| !self.lyrics.contains_key(&fold_case(path)))
            .cloned()
            .collect()
    }

    /// Matches `request.query` against each section the filter includes. On the All filter
    /// sections and their entries are ranked by relevance; otherwise entries follow the sort.
    pub fn search(&self, request: &SearchRequest) -> Vec<SearchSection> {
        let term = normalize_for_search(&request.query);
        if term.is_empty() {
            return Vec::new();
        }
        let mut ranked: Vec<(SearchSection, i32)> = Vec::new();
        for kind in HubKind::ALL {
            if !request.filter.includes(kind) {
                continue;
            }
            let entries = self.entries(kind);
            let mut matches: Vec<(usize, i32)> = entries
                .iter()
                .enumerate()
                .map(|(i, entry)| (i, self.score(kind, entry, &term)))
                .filter(|&(_, score)| score > 0)
                .collect();
            let Some(best) = matches.iter().map(|&(_, score)| score).max() else {
                continue;
            };
            if request.filter == SearchFilter::All {
                matches.sort_by_key(|&(_, score)| std::cmp::Reverse(score));
            } else {
                matches.sort_by(|a, b| {
                    compare_entries(
                        &entries[a.0],
                        &entries[b.0],
                        request.sort,
                        request.descending,
                    )
                });
            }
            let ids = matches.into_iter().map(|(i, _)| i).collect();
            ranked.push((SearchSection { kind, entries: ids }, best));
        }
        if request.filter == SearchFilter::All {
            // Stable, so equal best scores keep the fixed section order.
            ranked.sort_by_key(|(_, best)| std::cmp::Reverse(*best));
        }
        ranked.into_iter().map(|(section, _)| section).collect()
    }

    /// The filters that have any match for `query`, whatever filter is active. With nothing typed
    /// every filter is available.
    pub fn available_filters(&self, query: &str) -> Vec<SearchFilter> {
        let term = normalize_for_search(query);
        if term.is_empty() {
            return [SearchFilter::All]
                .into_iter()
                .chain(HubKind::ALL.map(SearchFilter::from))
                .collect();
        }
        let found: Vec<SearchFilter> = HubKind::ALL
            .into_iter()
            .filter(|&kind| {
                self.entries(kind)
                    .iter()
                    .any(|e| self.score(kind, e, &term) > 0)
            })
            .map(SearchFilter::from)
            .collect();
        if found.is_empty() {
            return found;
        }
        std::iter::once(SearchFilter::All).chain(found).collect()
    }

    fn visible_items(&self) -> impl Iterator<Item = &IndexedItem> {
        self.visible.iter().map(|&i| &self.items[i])
    }

    fn score(&self, kind: HubKind, entry: &HubEntry, term: &str) -> i32 {
        let lyrics = match (kind, entry.paths.first()) {
            (HubKind::Songs, Some(path)) => {
                self.lyrics.get(&fold_case(path)).map_or("", String::as_str)
            }
            _ => "",
        };
        score_search_entry(
            &entry.title,
            &entry.artist,
            &entry.album,
            &entry.file_name,
            lyrics,
            term,
        )
    }
}

impl HubCatalog {
    /// Builds one section from the items at these places: songs and videos are a row per file; albums
    /// and artists group files with a non-blank album or artist (compared without regard to case). A
    /// song by several artists is listed under each of them.
    fn build(&self, kind: HubKind, at: &[usize]) -> Vec<HubEntry> {
        let music = || at.iter().copied().filter(|&i| !self.items[i].is_video);
        match kind {
            HubKind::Songs => self
                .once(music())
                .map(|i| self.file_entry(i, music_title(&self.items[i])))
                .collect(),
            HubKind::Videos => at
                .iter()
                .filter(|&&i| self.items[i].is_video)
                .map(|&i| self.file_entry(i, file_name(&self.items[i].path).to_owned()))
                .collect(),
            HubKind::Albums => self.group(music(), |i| {
                let title = i.album.as_deref().filter(|title| !title.trim().is_empty());
                title.map(|t| (album_key(t), t)).into_iter().collect()
            }),
            HubKind::Artists => {
                let mut artists = self.group(music(), |i| {
                    let names = i.artist.as_deref().map(|a| self.names.split(a));
                    let names = names.unwrap_or_default().into_iter();
                    names
                        .filter(|name| !name.trim().is_empty())
                        .map(|name| (fold_case(name), name))
                        .collect()
                });
                // A song's own credit can name someone else first.
                for entry in &mut artists {
                    entry.artist.clone_from(&entry.title);
                }
                artists
            }
        }
    }

    /// Each song once, as the first of its copies among these.
    fn once<'a>(
        &'a self,
        items: impl Iterator<Item = usize> + 'a,
    ) -> impl Iterator<Item = usize> + 'a {
        let mut seen = HashSet::new();
        items.filter(move |at| {
            let copies = self.copies.of(at);
            copies.len() == 1 || seen.insert(copies[0])
        })
    }

    fn group<'a>(
        &'a self,
        items: impl Iterator<Item = usize>,
        keys: impl Fn(&'a IndexedItem) -> Vec<(String, &'a str)>,
    ) -> Vec<HubEntry> {
        let mut slots: HashMap<String, usize> = HashMap::new();
        let mut groups: Vec<(&str, Vec<usize>)> = Vec::new();
        for item in items {
            for (key, name) in keys(&self.items[item]) {
                let slot = *slots.entry(key).or_insert_with(|| {
                    groups.push((name, Vec::new()));
                    groups.len() - 1
                });
                groups[slot].1.push(item);
            }
        }
        groups
            .into_iter()
            .map(|(title, files)| self.group_entry(title.to_owned(), &files))
            .collect()
    }

    fn group_entry(&self, title: String, all: &[usize]) -> HubEntry {
        let songs: Vec<usize> = self.once(all.iter().copied()).collect();
        let files: Vec<&IndexedItem> = songs.iter().map(|&at| &self.items[at]).collect();
        let first = |field: fn(&IndexedItem) -> Option<&str>| {
            // What the shown copies do not say, another may.
            let others = all.iter().map(|&at| &self.items[at]);
            files
                .iter()
                .copied()
                .chain(others)
                .filter_map(field)
                .find(|v| !v.trim().is_empty())
                .unwrap_or_default()
                .to_owned()
        };
        let mut places: Vec<Option<Provider>> =
            songs.iter().map(|&at| self.service_of(at)).collect();
        places.dedup();
        let mut elsewhere = Vec::new();
        for &at in all {
            let place = self.service_of(at);
            if !places.contains(&place) {
                places.push(place);
                elsewhere.push(self.items[at].path.clone());
            }
        }
        let rated: Vec<f64> = files.iter().filter_map(|f| f.rating).collect();
        HubEntry {
            title,
            album: first(|f| f.album.as_deref()),
            artist: first(|f| f.artist.as_deref()),
            genre: first(|f| f.genre.as_deref()),
            year: files.iter().map(|f| f.year).max().unwrap_or_default(),
            track_count: files.len(),
            created_ms: files.iter().map(|f| f.created_ms).min().unwrap_or_default(),
            modified_ms: files.iter().map(|f| f.modified_ms).max().unwrap_or_default(),
            duration_ms: files.iter().map(|f| f.duration_ms).sum(),
            #[allow(clippy::cast_precision_loss)] // A rating count is far below 2^52.
            rating: (!rated.is_empty()).then(|| rated.iter().sum::<f64>() / rated.len() as f64),
            paths: files.iter().map(|f| f.path.clone()).collect(),
            elsewhere,
            artwork_url: files.first().and_then(|f| self.cover_of(&f.path)),
            ..HubEntry::default()
        }
        .placed()
    }

    fn file_entry(&self, at: usize, title: String) -> HubEntry {
        let item = &self.items[at];
        let copies = self.copies.of(&at).iter().filter(|&&copy| copy != at);
        let copies: Vec<&IndexedItem> = copies.map(|&copy| &self.items[copy]).collect();
        let is_filled = |text: &&str| !text.trim().is_empty();
        let genre = item.genre.as_deref().filter(is_filled).or_else(|| {
            let mut genres = copies.iter().filter_map(|copy| copy.genre.as_deref());
            genres.find(is_filled)
        });
        let year = std::iter::once(&item).chain(&copies).map(|i| i.year);
        HubEntry {
            title,
            album: item.album.clone().unwrap_or_default(),
            artist: item.artist.clone().unwrap_or_default(),
            genre: genre.unwrap_or_default().to_owned(),
            year: year.into_iter().find(|&year| year > 0).unwrap_or_default(),
            track_number: item.track_number,
            track_count: 1,
            created_ms: item.created_ms,
            modified_ms: item.modified_ms,
            duration_ms: item.duration_ms,
            rating: item.rating,
            file_name: file_name(&item.path).to_owned(),
            paths: vec![item.path.clone()],
            elsewhere: copies.iter().map(|copy| copy.path.clone()).collect(),
            is_video: item.is_video,
            artwork_url: self.cover_of(&item.path),
            ..HubEntry::default()
        }
        .placed()
    }

    fn cover_of(&self, path: &str) -> Option<String> {
        // Most libraries have none, and then there is no path to fold.
        (!self.covers.is_empty())
            .then(|| self.covers.get(&fold_case(path)).cloned())
            .flatten()
    }
}

/// Orders entries by `field`; strings compare without regard to case. Equal keys keep their order.
pub fn sort_entries(entries: &mut [HubEntry], field: SortField, descending: bool) {
    entries.sort_by(|a, b| compare_entries(a, b, field, descending));
}

fn compare_entries(a: &HubEntry, b: &HubEntry, field: SortField, descending: bool) -> Ordering {
    let order = match field {
        SortField::Title => compare_text(&a.title, &b.title),
        SortField::Album => compare_text(&a.album, &b.album),
        SortField::Artist => compare_text(&a.artist, &b.artist),
        SortField::Genre => compare_text(&a.genre, &b.genre),
        SortField::TrackCount => a.track_count.cmp(&b.track_count),
        SortField::Year => a.year.cmp(&b.year),
        SortField::Created => a.created_ms.cmp(&b.created_ms),
        SortField::Modified => a.modified_ms.cmp(&b.modified_ms),
        SortField::Length => a.duration_ms.cmp(&b.duration_ms),
    };
    if descending {
        order.reverse()
    } else {
        order
    }
}

pub(super) fn compare_text(a: &str, b: &str) -> Ordering {
    a.chars().map(fold_char).cmp(b.chars().map(fold_char))
}

fn as_item(song: &LibrarySong) -> IndexedItem {
    IndexedItem {
        path: song.path.clone(),
        name: song.title.clone(),
        extension: String::new(),
        size_bytes: 0,
        modified_ms: song.added_ms,
        created_ms: song.added_ms,
        title: Some(song.title.clone()),
        album: Some(song.album.clone()),
        artist: Some(song.artist.clone()),
        genre: Some(song.genre.clone()),
        year: song.year,
        duration_ms: song.duration_ms,
        rating: None,
        track_number: song.track_number,
        is_video: false,
    }
}

fn music_title(item: &IndexedItem) -> String {
    match item.title.as_deref() {
        Some(title) if !title.trim().is_empty() => title.to_owned(),
        _ => file_name(&item.path).to_owned(),
    }
}

fn file_name(path: &str) -> &str {
    path.rsplit(['/', '\\']).next().unwrap_or(path)
}

/// Folds case one character at a time, the way Windows compares paths (no length changes).
fn fold_char(c: char) -> char {
    let mut upper = c.to_uppercase();
    match (upper.next(), upper.next()) {
        (Some(u), None) => u,
        _ => c,
    }
}

pub(crate) fn fold_case(text: &str) -> String {
    text.chars().map(fold_char).collect()
}

/// Reads `.elrc`, `.lrc` or `.txt` lyrics stored next to a media file, in that order of preference.
pub fn read_sidecar_lyrics(media_path: &str) -> Option<String> {
    if media_path.contains("://") {
        return None;
    }
    let path = Path::new(media_path);
    LYRICS_SIDECARS
        .iter()
        .map(|ext| path.with_extension(ext))
        .find(|sidecar| sidecar.is_file())
        .and_then(|sidecar| std::fs::read_to_string(sidecar).ok())
}

/// Drops `[mm:ss.xx]` line tags and `<mm:ss.xx>` word tags so only the words are searched.
fn strip_lrc_timestamps(raw: &str) -> String {
    let mut out = String::with_capacity(raw.len());
    let mut closing = None;
    for c in raw.chars() {
        match (closing, c) {
            (None, '[') => closing = Some(']'),
            (None, '<') => closing = Some('>'),
            (None, c) => out.push(c),
            (Some(end), c) if c == end => {
                closing = None;
                out.push(' ');
            }
            (Some(_), _) => {}
        }
    }
    out
}

/// Each name once, the most frequent first and otherwise in the order they first appear.
fn most_named<'a>(names: impl Iterator<Item = &'a str>) -> Vec<String> {
    let mut found: Vec<(&str, usize)> = Vec::new();
    let mut positions: HashMap<String, usize> = HashMap::new();
    for name in names {
        let next = found.len();
        let at = *positions.entry(fold_case(name)).or_insert(next);
        if at == next {
            found.push((name, 0));
        }
        found[at].1 += 1;
    }
    found.sort_by_key(|&(_, songs)| std::cmp::Reverse(songs));
    found.into_iter().map(|(name, _)| name.to_owned()).collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    fn song(path: &str, title: &str, album: &str, artist: &str) -> IndexedItem {
        IndexedItem {
            path: path.into(),
            name: file_name(path).into(),
            extension: ".mp3".into(),
            size_bytes: 1,
            modified_ms: 10,
            created_ms: 5,
            title: (!title.is_empty()).then(|| title.into()),
            album: (!album.is_empty()).then(|| album.into()),
            artist: (!artist.is_empty()).then(|| artist.into()),
            genre: None,
            year: 2000,
            duration_ms: 60_000,
            rating: None,
            track_number: 1,
            is_video: false,
        }
    }

    fn library() -> Vec<IndexedItem> {
        let mut video = song("C:\\v\\clip.mp4", "", "", "");
        video.is_video = true;
        let mut rated = song("C:\\m\\b.mp3", "Bravo", "album one", "Ana");
        rated.rating = Some(4.0);
        rated.year = 2010;
        vec![
            song("C:\\m\\a.mp3", "Alpha", "Album One", "Ana"),
            rated,
            song("C:\\m\\c.mp3", "", "Second", "Bo"),
            song("C:\\m\\d.mp3", "Delta", "", ""),
            video,
        ]
    }

    #[test]
    fn a_person_is_found_however_the_name_is_written() {
        let items = vec![song("a.mp3", "Halo", "I Am", "Beyonc\u{e9}")];
        let catalog = HubCatalog::new(items, &[]);
        for name in ["Beyonc\u{e9}", "beyonce", "BEYONCE!"] {
            assert_eq!(catalog.person(name), Some("Beyonc\u{e9}"), "{name}");
        }
        assert_eq!(catalog.person("Someone"), None);
        assert_eq!(catalog.person("..."), None);
    }

    #[test]
    fn sections_split_files_and_group_case_insensitively() {
        let catalog = HubCatalog::new(library(), &[]);
        let songs = catalog.entries(HubKind::Songs);
        assert_eq!(songs.len(), 4);
        assert_eq!(songs[2].title, "c.mp3");
        assert_eq!(catalog.entries(HubKind::Videos)[0].title, "clip.mp4");

        let albums = catalog.entries(HubKind::Albums);
        assert_eq!(albums.len(), 2);
        assert_eq!(albums[0].title, "Album One");
        assert_eq!(albums[0].track_count, 2);
        assert_eq!(albums[0].year, 2010);
        assert_eq!(albums[0].duration_ms, 120_000);
        assert_eq!(albums[0].rating, Some(4.0));
        assert_eq!(albums[0].file_name, "");
        assert_eq!(catalog.entries(HubKind::Artists).len(), 2);
    }

    #[test]
    fn a_song_by_two_artists_is_listed_under_each() {
        let mut items = library();
        items.push(song("C:\\m\\duet.mp3", "Duet", "Album One", "Ana & Zed"));
        let catalog = HubCatalog::new(items, &[]);
        let artists: Vec<&str> = catalog
            .entries(HubKind::Artists)
            .iter()
            .map(|e| e.title.as_str())
            .collect();
        assert!(artists.contains(&"Zed"));
        assert!(!artists.contains(&"Ana & Zed"));
        let scope = HubScope {
            artist: Some("zed".into()),
            ..HubScope::default()
        };
        assert_eq!(catalog.scoped(HubKind::Songs, &scope)[0].title, "Duet");
    }

    #[test]
    fn an_item_knows_where_it_is() {
        let song = |path: &str| LibrarySong {
            path: path.into(),
            title: "Alpha".into(),
            album: "Album One".into(),
            artist: "Ana".into(),
            genre: String::new(),
            year: 0,
            track_number: 1,
            duration_ms: 60_000,
            added_ms: 1,
            artwork_url: None,
        };
        let songs = [song("applemusic://song/1")];
        let catalog = HubCatalog::fused(library(), &[(Provider::AppleMusic, &songs)], &[]);
        let album = &catalog.entries(HubKind::Albums)[0];
        assert_eq!(album.source, from::LOCAL | from::APPLE_MUSIC);
        assert!(album.in_library);
        let paths = ["https://music.apple.com/us/album/a/1", "x.mp3"].map(str::to_owned);
        let rows = catalog.rows_for_paths(&paths);
        assert_eq!(
            (rows[0].source, rows[0].in_library),
            (from::APPLE_MUSIC, false)
        );
        assert_eq!((rows[1].source, rows[1].in_library), (from::LOCAL, true));
    }

    #[test]
    fn related_artists_share_a_genre_or_are_said_to_be_alike() {
        let mut items = library();
        items[0].genre = Some("Rock".into());
        items[2].genre = Some("rock".into());
        let catalog = HubCatalog::new(items, &[]);
        let similar = ["bo", "ANA", "Cleo"].map(str::to_owned);
        let related = catalog.related("Ana", Some("ROCK"), &similar);
        let names: Vec<&str> = related.iter().map(|a| a.name.as_str()).collect();
        assert_eq!(names, ["Bo", "Cleo"]);
        assert_eq!((related[0].paths.len(), related[1].paths.len()), (1, 0));
        assert_eq!(catalog.related("Ana", None, &similar)[0].name, "bo");
    }

    #[test]
    fn the_main_genre_is_the_most_named_one() {
        let genres = ["Pop", "rock", "", "Rock", "Pop"].map(str::to_owned);
        assert_eq!(main_genre(&genres), Some("Pop"));
        assert_eq!(main_genre(&genres[1..]), Some("rock"));
        assert_eq!(main_genre(&genres[2..3]), None);
    }

    #[test]
    fn hidden_files_leave_every_section() {
        let catalog = HubCatalog::new(library(), &["c:\\M\\A.MP3".into()]);
        assert_eq!(catalog.entries(HubKind::Songs).len(), 3);
        assert_eq!(catalog.entries(HubKind::Albums)[0].track_count, 1);
        // Playlist rows still name a hidden file rather than dropping it.
        assert_eq!(
            catalog.rows_for_paths(&["C:\\m\\a.mp3".into()])[0].title,
            "Alpha"
        );
    }

    #[test]
    fn sorting_ignores_case_and_keeps_ties_in_order() {
        let catalog = HubCatalog::new(library(), &[]);
        let sorted = |field, descending| {
            let mut entries = catalog.entries(HubKind::Songs).to_vec();
            sort_entries(&mut entries, field, descending);
            entries
        };
        let titles: Vec<String> = sorted(SortField::Title, false)
            .into_iter()
            .map(|e| e.title)
            .collect();
        assert_eq!(titles, ["Alpha", "Bravo", "c.mp3", "Delta"]);
        let years = sorted(SortField::Year, true);
        assert_eq!(years[0].title, "Bravo");
        assert_eq!(years[1].title, "Alpha");
    }

    #[test]
    fn scopes_limit_a_section_to_an_artist_or_paths() {
        let catalog = HubCatalog::new(library(), &[]);
        let scope = HubScope {
            artist: Some("ana".into()),
            ..HubScope::default()
        };
        assert_eq!(catalog.scoped(HubKind::Albums, &scope).len(), 1);
        let scope = HubScope {
            paths: Some(vec!["C:\\M\\D.MP3".into()]),
            ..HubScope::default()
        };
        assert_eq!(catalog.scoped(HubKind::Songs, &scope)[0].title, "Delta");
    }

    #[test]
    fn rows_for_paths_keep_order_and_name_unknown_files() {
        let catalog = HubCatalog::new(library(), &[]);
        let rows = catalog.rows_for_paths(&["D:\\x\\new.flac".into(), "C:\\m\\a.mp3".into()]);
        assert_eq!(rows[0].title, "new.flac");
        assert_eq!(rows[0].paths, ["D:\\x\\new.flac"]);
        assert_eq!(rows[1].title, "Alpha");
    }

    #[test]
    fn a_page_follows_the_album_most_of_its_songs_are_in() {
        let song = |path: &str, title: &str, album: &str, track_number| IndexedItem {
            path: path.into(),
            title: Some(title.into()),
            album: Some(album.into()),
            artist: Some("Band".into()),
            track_number,
            ..library().remove(0)
        };
        let songs = vec![
            song("1.mp3", "b", "New", 2),
            song("2.mp3", "C", "New", 1),
            song("3.mp3", "a", "New", 2),
            song("4.mp3", "d", "Old", 1),
        ];
        let paths: Vec<String> = songs.iter().map(|song| song.path.clone()).collect();
        let catalog = HubCatalog::new(songs, &[]);
        let after = |paths: &[String]| {
            let album = catalog.album_after_edit(paths, "Old");
            album.map(|album| album.title.clone())
        };
        assert_eq!(after(&paths).as_deref(), Some("New"));
        // As many in each: it stays where it was.
        assert_eq!(after(&paths[2..]).as_deref(), Some("Old"));
        assert_eq!(after(&["gone.mp3".into()]), None);
        let titles: Vec<_> = catalog
            .album_songs(&paths[..3])
            .into_iter()
            .map(|s| s.title)
            .collect();
        assert_eq!(titles, ["C", "a", "b"]);
    }

    #[test]
    fn search_ranks_sections_and_follows_the_sort_when_filtered() {
        let catalog = HubCatalog::new(library(), &[]);
        let all = catalog.search(&SearchRequest {
            query: "ana".into(),
            ..SearchRequest::default()
        });
        assert_eq!(all[0].kind, HubKind::Artists);
        assert!(all.iter().any(|s| s.kind == HubKind::Songs));

        let songs = catalog.search(&SearchRequest {
            query: "ana".into(),
            filter: SearchFilter::Songs,
            sort: SortField::Title,
            descending: true,
        });
        assert_eq!(songs.len(), 1);
        let titles: Vec<&str> = songs[0]
            .entries
            .iter()
            .map(|&i| catalog.entries(HubKind::Songs)[i].title.as_str())
            .collect();
        assert_eq!(titles, ["Bravo", "Alpha"]);
        assert!(catalog.search(&SearchRequest::default()).is_empty());
    }

    #[test]
    fn lyrics_make_songs_findable() {
        let mut catalog = HubCatalog::new(library(), &[]);
        let request = SearchRequest {
            query: "moonlight".into(),
            filter: SearchFilter::Songs,
            ..SearchRequest::default()
        };
        assert!(catalog.search(&request).is_empty());
        catalog.set_lyrics("C:\\m\\d.mp3", "[00:01.00]Under the <00:02.00>moonlight");
        assert_eq!(catalog.search(&request)[0].entries, [3]);
        assert_eq!(
            catalog.available_filters("moonlight"),
            [SearchFilter::All, SearchFilter::Songs]
        );
        catalog.set_lyrics("C:\\m\\d.mp3", "");
        assert!(catalog.available_filters("moonlight").is_empty());
    }

    #[test]
    fn an_album_features_everyone_but_its_own_artist() {
        let catalog = HubCatalog::new(library(), &[]);
        let songs = [
            ("Hall of Fame (feat. will.i.am)", "The Script"),
            ("Six Degrees", "the script"),
            ("Bright", "The Script & Kat"),
            ("Again [Ft. Kat & Dua] - Live", "The Script feat. Kat"),
        ];
        let titles = songs.map(|(title, _)| title.to_owned());
        let credits = songs.map(|(_, credit)| credit.to_owned());
        assert_eq!(
            catalog.featured_on("The Script", &titles, &credits),
            ["Kat", "will.i.am", "Dua"]
        );
        // An album by two artists features neither.
        assert!(catalog
            .featured_on("Kit & Dua", &["One".into()], &["Dua".into()])
            .is_empty());
    }

    #[test]
    fn a_song_is_by_its_artists_and_its_guests() {
        let catalog = HubCatalog::new(library(), &[]);
        for (title, credit, expected) in [
            (
                "California Gurls",
                "Katy Perry feat. Snoop Dogg",
                vec!["Katy Perry", "Snoop Dogg"],
            ),
            (
                "California Gurls (feat. Snoop Dogg)",
                "Katy Perry",
                vec!["Katy Perry", "Snoop Dogg"],
            ),
            // Named in both, a guest counts once.
            (
                "California Gurls (feat. Snoop Dogg)",
                "Katy Perry & snoop dogg",
                vec!["Katy Perry", "snoop dogg"],
            ),
            (
                "September",
                "Earth, Wind & Fire",
                vec!["Earth, Wind & Fire"],
            ),
            ("Untitled", "", vec![]),
        ] {
            assert_eq!(catalog.artists_of(title, credit), expected, "{title}");
        }
    }

    #[test]
    fn artists_in_credits_are_split_and_ranked_by_how_many_songs_they_have() {
        let catalog = HubCatalog::new(library(), &[]);
        let credits = ["Kit", "Kat & Dua", "dua", "Earth, Wind & Fire", ""].map(String::from);
        assert_eq!(
            catalog.artists_in(&credits),
            ["Dua", "Kit", "Kat", "Earth, Wind & Fire"]
        );
        assert!(catalog.artists_in(&[]).is_empty());
    }

    #[test]
    fn sidecar_lyrics_are_read_next_to_the_song() {
        let dir = std::env::temp_dir().join(format!("rise-hub-lyrics-{}", std::process::id()));
        std::fs::create_dir_all(&dir).expect("dir");
        let media = dir.join("song.mp3");
        std::fs::write(dir.join("song.lrc"), "[00:00.00]Starlight").expect("lrc");
        let mut item = song(media.to_str().expect("utf8"), "Song", "", "");
        item.path = media.to_string_lossy().into_owned();
        let mut catalog = HubCatalog::new(vec![item], &[]);
        let pending = catalog.songs_without_lyrics();
        assert_eq!(pending.len(), 1);
        let text = read_sidecar_lyrics(&pending[0]).expect("sidecar");
        catalog.set_lyrics(&pending[0], &text);
        assert!(catalog.songs_without_lyrics().is_empty());
        let found = catalog.search(&SearchRequest {
            query: "starlight".into(),
            ..SearchRequest::default()
        });
        assert_eq!(found.len(), 1);
        std::fs::remove_dir_all(dir).ok();
    }

    #[test]
    fn filters_keep_albums_whole_and_offer_only_what_there_is() {
        let mut items = library();
        items[0].genre = Some("Rock; Indie".into());
        items[0].created_ms = 100;
        items[1].genre = Some("rock".into());
        items[2].genre = Some("R&B/Soul".into());
        items[2].duration_ms = 0;
        let catalog = HubCatalog::new(items, &[]);
        let titles = |kind, filter: HubFilter| {
            let scope = HubScope {
                filter: Some(filter),
                ..HubScope::default()
            };
            let entries = catalog.scoped(kind, &scope);
            let titles = entries.into_iter().map(|e| (e.title, e.track_count));
            titles.collect::<Vec<_>>()
        };
        let indie = || HubFilter {
            genre: Some("INDIE".into()),
            ..HubFilter::default()
        };
        assert_eq!(titles(HubKind::Songs, indie()), [("Alpha".to_owned(), 1)]);
        assert_eq!(
            titles(HubKind::Albums, indie()),
            [("Album One".to_owned(), 2)]
        );
        let both = HubFilter {
            decade: Some(2010),
            ..indie()
        };
        assert!(titles(HubKind::Albums, both).is_empty());
        let rated = |least| HubFilter {
            min_rating: Some(least),
            ..HubFilter::default()
        };
        assert_eq!(
            titles(HubKind::Artists, rated(4.0)),
            [("Ana".to_owned(), 2)]
        );
        assert!(titles(HubKind::Artists, rated(4.5)).is_empty());
        let recent = HubFilter {
            added_since_ms: Some(50),
            among: Some(vec!["c:\\M\\A.MP3".into(), "C:\\m\\c.mp3".into()]),
            ..HubFilter::default()
        };
        assert_eq!(titles(HubKind::Songs, recent), [("Alpha".to_owned(), 1)]);
        // A length that is not known is not a short one.
        let short = HubFilter {
            max_length_ms: Some(60_001),
            ..HubFilter::default()
        };
        assert_eq!(titles(HubKind::Songs, short).len(), 3);

        let choices = catalog.filter_choices(HubKind::Albums);
        assert_eq!(choices.genres, ["Indie", "R&B/Soul", "Rock"]);
        assert_eq!(
            (choices.decades, choices.has_ratings),
            (vec![2010, 2000], true)
        );
        assert_eq!(catalog.filter_choices(HubKind::Videos).decades, [2000]);
    }

    #[test]
    fn suggestions_go_by_taste_and_know_a_song_from_any_source() {
        let mut items = library();
        items.pop();
        let catalog = HubCatalog::new(items, &[]);
        let seed = SongTraits {
            title: "Seed".into(),
            artist: "Ana".into(),
            genre: String::new(),
            year: 0,
            liking: Liking::Usual,
        };
        let titles = |exclude: &[&str], taste: &str, only_favourites| {
            let exclude: Vec<String> = exclude.iter().map(|e| (*e).to_owned()).collect();
            let taste: Taste = serde_json::from_str(taste).expect("taste");
            let picks = catalog.similar(&seed, &exclude, &taste, only_favourites, 9, 1);
            picks
                .into_iter()
                .map(|e| e.title.clone())
                .collect::<Vec<_>>()
        };
        assert_eq!(titles(&[], "{}", false).len(), 4);
        assert_eq!(titles(&["alpha|ana"], "{}", false).len(), 3);
        let never = titles(&[], r#"{ "never": ["alpha|ana"] }"#, false);
        assert!(never.len() == 3 && !never.contains(&"Alpha".to_owned()));
        // Delta is a favourite too, but nothing like the song.
        let loved = r#"{ "favourites": ["bravo|ana", "delta|"] }"#;
        assert_eq!(titles(&[], loved, true), ["Bravo"]);
        assert_eq!(titles(&[], loved, false)[0], "Bravo");
    }
    #[test]
    fn a_song_in_several_places_is_listed_once_with_all_of_them() {
        let streamed = |path: &str, title: &str, album: &str| LibrarySong {
            path: path.into(),
            title: title.into(),
            album: album.into(),
            artist: "Ana".into(),
            genre: "Pop".into(),
            year: 1999,
            track_number: 1,
            duration_ms: 61_000,
            added_ms: 100,
            artwork_url: Some(format!("https://a.example/{path}")),
        };
        let apple = [
            streamed("a:1", "Alpha", "Album One"),
            streamed("a:2", "Echo", "Echo - Single"),
        ];
        let spotify = [
            streamed("s:1", "Alpha", "Album One"),
            streamed("s:2", "Echo", "Echo"),
            streamed("s:3", "Foxtrot", "Album One"),
        ];
        let lists = [
            (Provider::Spotify, &spotify[..]),
            (Provider::AppleMusic, &apple[..]),
        ];
        let catalog = HubCatalog::fused(library(), &lists, &[]);
        let songs = catalog.entries(HubKind::Songs);
        let titles: Vec<&str> = songs.iter().map(|s| s.title.as_str()).collect();
        assert_eq!(
            titles,
            ["Alpha", "Bravo", "c.mp3", "Delta", "Echo", "Foxtrot"]
        );
        assert_eq!(songs[0].paths, ["C:\\m\\a.mp3"]);
        assert_eq!(songs[0].elsewhere, ["s:1", "a:1"]);
        assert_eq!(songs[0].genre, "Pop");
        assert_eq!(
            (&songs[4].paths[0][..], &songs[4].elsewhere[0][..]),
            ("s:2", "a:2")
        );

        let albums = catalog.entries(HubKind::Albums);
        assert_eq!(albums.len(), 3);
        assert_eq!(albums[0].track_count, 3);
        // Spotify's Foxtrot tells of Spotify already.
        assert_eq!(albums[0].elsewhere, ["a:1"]);
        assert_eq!(
            (albums[2].title.as_str(), albums[2].track_count),
            ("Echo", 1)
        );
        let found = catalog
            .find_album(&["a:1".into()], "", "")
            .expect("the album");
        assert_eq!(found.title, "Album One");

        let from = |source, filter| {
            let scope = HubScope {
                source: Some(source),
                filter,
                ..HubScope::default()
            };
            let songs = catalog.scoped(HubKind::Songs, &scope);
            songs
                .into_iter()
                .map(|s| s.paths[0].clone())
                .collect::<Vec<_>>()
        };
        assert_eq!(from(HubSource::AppleMusic, None), ["a:1", "a:2"]);
        assert_eq!(from(HubSource::Streaming, None), ["s:1", "s:2", "s:3"]);
        // A favourite is one whichever copy was marked.
        let among = HubFilter {
            among: Some(vec!["C:\\m\\a.mp3".into()]),
            ..HubFilter::default()
        };
        assert_eq!(from(HubSource::Spotify, Some(among)), ["s:1"]);
        let recent = HubFilter {
            added_since_ms: Some(50),
            ..HubFilter::default()
        };
        let scope = HubScope {
            filter: Some(recent),
            ..HubScope::default()
        };
        let recent = catalog.scoped(HubKind::Songs, &scope);
        assert_eq!(recent[0].paths, ["C:\\m\\a.mp3"]);

        // Hiding one hides the song.
        let catalog = HubCatalog::fused(library(), &lists, &["S:1".into()]);
        assert_eq!(catalog.entries(HubKind::Songs)[0].title, "Bravo");
    }
}
