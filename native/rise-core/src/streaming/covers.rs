//! Covers for songs whose streaming service gave none that lasts. Apple Music gives a song the
//! listener uploaded, or one that has left the catalogue, either no cover at all or a link that
//! stops working after a day.

use std::collections::{BTreeMap, HashMap};

use serde::Deserialize;
use url::Url;

use super::albums;
use crate::text::{contains_ignoring_case, is_blank, lower};

/// What is needed of a library song or a search result to find its cover.
#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct CoverSource {
    /// The album's title.
    pub album: String,
    pub artist: String,
    pub artwork_url: Option<String>,
}

impl CoverSource {
    fn lasting(&self) -> Option<&str> {
        self.artwork_url.as_deref().filter(|url| lasts(url))
    }
}

/// Whether a cover's address will still work tomorrow.
pub fn lasts(url: &str) -> bool {
    Url::parse(url).is_ok_and(|url| {
        !url.host_str()
            .is_some_and(|host| host.ends_with("blobstore.apple.com"))
            && !contains_ignoring_case(url.query().unwrap_or(""), "X-Amz-")
    })
}

/// The same cover in the smallest size its service has that fills `pixels`. `None` when that is the
/// one given, or when nothing is known of the sizes there are.
pub fn of_size(url: &str, pixels: u32) -> Option<String> {
    let parsed = Url::parse(url).ok()?;
    let host = parsed.host_str()?;
    let (folder, name) = url.rsplit_once('/')?;
    let sized = if host.ends_with(".scdn.co") {
        SPOTIFY_SIZES.iter().find_map(|sizes| {
            let image = sizes.iter().find_map(|(_, size)| name.strip_prefix(size))?;
            let (_, size) = sizes
                .iter()
                .find(|(width, _)| *width >= pixels)
                .or(sizes.last())?;
            Some(format!("{size}{image}"))
        })
    } else if host.ends_with(".mzstatic.com") {
        // Such as `600x600bb.jpg`. A wide picture keeps its shape.
        let (width, rest) = name.split_once('x')?;
        let digits = rest.bytes().take_while(u8::is_ascii_digit).count();
        let (height, format) = rest.split_at(digits);
        let (width, height) = (width.parse::<u32>().ok()?, height.parse::<u32>().ok()?);
        let fitting = APPLE_SIZES.iter().copied().find(|size| *size >= pixels)?;
        (width == height && fitting < width).then(|| format!("{fitting}x{fitting}{format}"))
    } else {
        None
    }?;
    (sized != name).then(|| format!("{folder}/{sized}"))
}

/// How the names of Spotify's pictures begin in each size: those of albums, and of artists.
const SPOTIFY_SIZES: [[(u32, &str); 3]; 2] = [
    [
        (64, "ab67616d00004851"),
        (300, "ab67616d00001e02"),
        (640, "ab67616d0000b273"),
    ],
    [
        (160, "ab6761610000f178"),
        (320, "ab67616100005174"),
        (640, "ab6761610000e5eb"),
    ],
];
/// Apple makes any size. A few are enough, so that a picture is fetched once for all that are close.
const APPLE_SIZES: [u32; 4] = [64, 160, 300, 640];

/// One text for an album, the same however its songs write it.
pub fn album_key(title: &str, artist: &str) -> String {
    let main = albums::artist_names(artist).first().copied().unwrap_or("");
    format!("{}\n{}", lower(title.trim()), lower(main))
}

/// A lasting cover for each album that has one, by [`album_key`].
pub fn covers_by_album(songs: &[CoverSource]) -> BTreeMap<String, String> {
    let mut covers = BTreeMap::new();
    for song in songs {
        if let Some(cover) = song.lasting().filter(|_| !is_blank(&song.album)) {
            covers
                .entry(album_key(&song.album, &song.artist))
                .or_insert_with(|| cover.to_owned());
        }
    }
    covers
}

/// The cover each song should have in place of one that is missing or will stop working: another
/// song's of the album, or one of `known`. `None` leaves the song as it is. A song without an album
/// name keeps what it has, since it could be from anywhere.
pub fn fill(songs: &[CoverSource], known: &HashMap<String, String>) -> Vec<Option<String>> {
    let covers = covers_by_album(songs);
    songs
        .iter()
        .map(|song| {
            if song.lasting().is_some() || is_blank(&song.album) {
                return None;
            }
            let album = album_key(&song.album, &song.artist);
            covers.get(&album).or_else(|| known.get(&album)).cloned()
        })
        .collect()
}

/// The place of one song of each album that has no lasting cover, preferring one with a link that
/// works for now.
pub fn albums_without_covers(songs: &[CoverSource]) -> Vec<usize> {
    let mut found: Vec<Option<usize>> = Vec::new();
    let mut places: HashMap<String, usize> = HashMap::new();
    for (index, song) in songs.iter().enumerate() {
        if is_blank(&song.album) {
            continue;
        }
        let place = *places
            .entry(album_key(&song.album, &song.artist))
            .or_insert_with(|| {
                found.push(Some(index));
                found.len() - 1
            });
        let has_link = |song: &CoverSource| {
            song.artwork_url
                .as_deref()
                .is_some_and(|url| !is_blank(url))
        };
        if song.lasting().is_some() {
            found[place] = None;
        } else if found[place].is_some_and(|chosen| !has_link(&songs[chosen])) && has_link(song) {
            found[place] = Some(index);
        }
    }
    found.into_iter().flatten().collect()
}

/// The cover of an album among a search's results: the album itself, or else another edition of it
/// by the same artist, whose cover is the same or close to it.
pub fn cover_among(results: &[CoverSource], title: &str, artist: &str) -> Option<String> {
    if is_blank(artist) {
        return None;
    }
    let find = |matches: &dyn Fn(&CoverSource) -> bool| {
        results
            .iter()
            .filter(|item| matches(item))
            .find_map(CoverSource::lasting)
            .map(str::to_owned)
    };
    find(&|item| albums::is_album(title, artist, &item.album, &item.artist)).or_else(|| {
        find(&|item| {
            albums::is_same_album(title, &item.album)
                && albums::share_an_artist(artist, &item.artist)
        })
    })
}
