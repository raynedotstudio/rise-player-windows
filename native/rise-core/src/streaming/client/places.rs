//! Where a song, album or artist leads: the album and artist pages it opens, and the links that are
//! shared of it.

use std::collections::HashSet;
use std::path::Path;
use std::sync::{Arc, Mutex};

use serde::{Deserialize, Serialize};

use super::{Client, TrackDetails};
use crate::library::hub::fold_case;
use crate::library::{HubCatalog, HubEntry, HubKind, HubScope};
use crate::media::source::{is, kinds_of, public_link};
use crate::playback::taste::NamedSong;
use crate::playlists::service::PlaylistSong;
use crate::streaming::albums::{base_title, is_same_album, prefer_fullest_editions};
use crate::streaming::deezer::{self, DeezerKind};
use crate::streaming::item_ref::{self, RefKind};
use crate::streaming::links::{is_apple_music_url, try_parse_spotify_url};
use crate::streaming::model::{ArtistRef, CatalogAlbum, Origin, Provider};
use crate::tasks::{aside, lock};
use crate::text::{encode_component, is_blank};

/// How long opening a page waits for a service before going by the names the item has.
const ORIGIN_PATIENCE_MS: u64 = 6000;

/// Why there is nothing to open.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum Miss {
    /// The library has none of that name, and the item is not from a streaming service.
    NotInLibrary,
    /// The item's service did not say: offline, signed out of it, or too slow to answer.
    NoServiceAnswer,
}

/// The album page to open: the library's, or else the service's.
#[derive(Debug, Clone, Default, PartialEq, Serialize)]
pub struct AlbumPlace {
    pub library: Option<HubEntry>,
    pub service: Option<CatalogAlbum>,
    pub miss: Option<Miss>,
}

/// The artist page to open: by name, and with the service's own artist when the item is from one,
/// as several artists can have one name.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
pub struct ArtistPlace {
    pub name: Option<String>,
    pub service: Option<ArtistRef>,
    pub miss: Option<Miss>,
}

/// Other albums by the artist of one.
#[derive(Debug, Clone, Default, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct MoreAlbums {
    pub library: Vec<HubEntry>,
    /// Those that are not in the library, the newest first. Only for who is signed in to a service.
    pub service: Vec<CatalogAlbum>,
    pub is_signed_in: bool,
}

const MOST_ALBUMS: usize = 24;

/// Whose link is shared.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum LinkService {
    AppleMusic,
    Spotify,
    YouTubeMusic,
    Deezer,
}

/// The library as it can be asked, or none while it cannot be read.
pub type SharedCatalog = Option<Arc<Mutex<HubCatalog>>>;

impl Client {
    /// The album of a song. The library's comes first, when it has the song or an album of that name.
    pub async fn album_place(
        self: &Arc<Self>,
        library: SharedCatalog,
        mut paths: Vec<String>,
        title: &str,
        artist: &str,
        is_online: bool,
    ) -> AlbumPlace {
        let find = |songs: &[String], title: &str, artist: &str| {
            let library = library.as_deref().map(lock)?;
            library.find_album(songs, title, artist).cloned()
        };
        let link = paths.first().cloned().unwrap_or_default();
        let item = item_ref::parse(&link);
        let is_song = item.as_ref().is_some_and(|i| i.kind == RefKind::Song);
        // The fused library has a service's song by its queue path, whichever link this one carries.
        paths.extend(item.and_then(|item| item.queue_path()));
        if let Some(album) = find(&paths, title, artist) {
            return AlbumPlace {
                library: Some(album),
                ..AlbumPlace::default()
            };
        }
        let miss = |why| AlbumPlace {
            miss: Some(why),
            ..AlbumPlace::default()
        };
        if !is_song {
            return miss(Miss::NotInLibrary);
        }
        let origin = self.origin_soon(&link, is_online).await;
        let Some(album) = origin.and_then(|origin| origin.album) else {
            return miss(Miss::NoServiceAnswer);
        };
        // The service names the album exactly, which a row or card may not have done.
        match find(&[], &album.title, &album.artist) {
            Some(own) => AlbumPlace {
                library: Some(own),
                ..AlbumPlace::default()
            },
            None => AlbumPlace {
                service: Some(album),
                ..AlbumPlace::default()
            },
        }
    }

    /// The artist of a song or album, or the one that a link to an artist called `title` is of.
    pub async fn artist_place(
        self: &Arc<Self>,
        library: SharedCatalog,
        paths: &[String],
        title: &str,
        artist: &str,
        is_online: bool,
    ) -> ArtistPlace {
        let link = paths.first().map_or("", String::as_str);
        let item = item_ref::parse(link);
        if let Some(item) = item.as_ref().filter(|i| i.kind == RefKind::Artist) {
            return ArtistPlace {
                name: Some(title.to_owned()),
                service: Some(ArtistRef {
                    provider: item.provider,
                    id: item.id.clone(),
                    name: title.to_owned(),
                }),
                miss: None,
            };
        }
        // A page is for one artist, so a song by several opens the first one credited.
        let (name, is_known) = {
            let library = library.as_deref().map(lock);
            let lead = library
                .as_ref()
                .filter(|_| !paths.is_empty())
                .and_then(|library| library.lead_artist(paths, artist));
            let name = lead.unwrap_or_else(|| artist.to_owned());
            let is_known = library.is_some_and(|library| library.has_artist(&name));
            (Some(name).filter(|name| !is_blank(name)), is_known)
        };
        let by_name = |why| ArtistPlace {
            miss: name.is_none().then_some(why),
            name: name.clone(),
            service: None,
        };
        if item.is_none() || (name.is_some() && is_known) {
            return by_name(Miss::NotInLibrary);
        }
        // An item can have several artists as one name; its service knows the main one.
        let origin = self.origin_soon(link, is_online).await;
        match origin.and_then(|origin| origin.artist) {
            Some(artist) => ArtistPlace {
                name: Some(artist.name.clone()),
                service: Some(artist),
                miss: None,
            },
            None => by_name(Miss::NoServiceAnswer),
        }
    }

    /// Other albums by the artist of an album. No edition of the album itself is among them, and none
    /// of the service's that the library has some edition of. `url` is the album's own page on Apple
    /// Music, which tells artists of one name apart.
    pub async fn more_albums(
        self: &Arc<Self>,
        library: SharedCatalog,
        title: &str,
        artist: &str,
        url: Option<&str>,
    ) -> MoreAlbums {
        let providers = [Provider::Spotify, Provider::AppleMusic];
        let is_signed_in = providers.into_iter().any(|p| self.session(p).is_some());
        let mut found = Vec::new();
        if is_signed_in {
            found = match self.artist_albums(artist, url).await {
                Some(albums) => albums,
                None => self.public_artist_albums(artist).await.unwrap_or_default(),
            };
        }
        let (mut own, credited) = library.map_or_else(Default::default, |library| {
            let library = lock(&library);
            let scope = HubScope {
                artist: Some(artist.to_owned()),
                ..HubScope::default()
            };
            let all = library.scoped(HubKind::Albums, &HubScope::default());
            (all, library.scoped(HubKind::Albums, &scope))
        });
        let mut known: HashSet<String> = credited.iter().map(|a| base_title(&a.title)).collect();
        known.insert(base_title(title));
        let mut service = prefer_fullest_editions(found);
        service.retain(|album| !known.contains(&base_title(&album.title)));
        service.sort_by_key(|album| std::cmp::Reverse(album.year));
        service.truncate(MOST_ALBUMS);
        let artist = fold_case(artist);
        own.retain(|a| fold_case(&a.artist) == artist && !is_same_album(&a.title, title));
        own.truncate(MOST_ALBUMS);
        MoreAlbums {
            library: own,
            service,
            is_signed_in,
        }
    }

    /// A row for each item of a playlist. The library has the details of its own songs; those of a
    /// streamed one are as they were noted, and those of any other file are read from it.
    pub async fn playlist_rows(
        self: &Arc<Self>,
        library: SharedCatalog,
        paths: Vec<String>,
    ) -> Vec<HubEntry> {
        let client = Arc::clone(self);
        let rows = aside(move || {
            let mut rows = match library {
                Some(library) => lock(&library).rows_for_paths(&paths),
                None => paths.iter().map(|path| HubEntry::of_file(path)).collect(),
            };
            for (row, path) in rows.iter_mut().zip(&paths) {
                // A row without a date is not in the library.
                if row.modified_ms == 0 {
                    client.describe(row, path);
                }
            }
            rows
        });
        rows.await.unwrap_or_default()
    }

    fn describe(&self, row: &mut HubEntry, path: &str) {
        let kinds = kinds_of(path);
        if kinds & is::ONLINE != 0 {
            if let Some(noted) = self.track_details(path) {
                row.title = noted.title;
                row.artist = noted.artist;
                row.album = noted.album;
                row.artwork_url = noted.artwork_url;
                row.duration_ms = noted.duration;
                row.file_name = String::new();
                row.in_library = false;
            }
        } else if kinds & is::DISC == 0 {
            let read = self.read_song(path);
            row.title = read.title;
            row.artist = read.artist;
            row.album = read.album;
            row.duration_ms = read.duration;
        }
    }

    /// What songs are called, for Smart queue: as the library has them, or else as they were noted.
    pub fn names_of(&self, library: SharedCatalog, paths: Vec<String>) -> Vec<NamedSong> {
        let rows = library.map(|library| lock(&library).rows_for_paths(&paths));
        let mut rows = rows.unwrap_or_default().into_iter();
        let name = |path: String| {
            // A row without a date is not in the library.
            let row = rows.next().filter(|row| row.modified_ms != 0);
            let (title, artist) = if let Some(row) = row {
                (row.title, row.artist)
            } else if let Some(noted) = self.track_details(&path) {
                (noted.title, noted.artist)
            } else {
                let name = Path::new(&path).file_stem().unwrap_or_default();
                (name.to_string_lossy().into_owned(), String::new())
            };
            NamedSong {
                path,
                title,
                artist,
            }
        };
        paths.into_iter().map(name).collect()
    }

    /// Notes what the streamed songs of playlists are called. Those that are not in the library are
    /// known only by what was kept when they were added.
    pub fn note_songs(&self, songs: Vec<PlaylistSong>) {
        for song in songs {
            let is_online = kinds_of(&song.path) & is::ONLINE != 0;
            if song.title.is_empty() || !is_online || self.track_details(&song.path).is_some() {
                continue;
            }
            let details = TrackDetails {
                title: song.title,
                artist: song.artist,
                album: song.album,
                artwork_url: song.artwork_url,
                is_video_preview: false,
                duration: song.duration_ms,
            };
            self.set_track_details(&song.path, details);
        }
    }

    async fn origin_soon(self: &Arc<Self>, link: &str, is_online: bool) -> Option<Origin> {
        if !is_online {
            return None;
        }
        let origin = self.origin(link, self.known_song(link));
        self.net.within(ORIGIN_PATIENCE_MS, origin).await.flatten()
    }

    /// A link to share of an item, which is at `path`: its own page on the service, or else a search
    /// for it there.
    pub async fn share_link(
        self: &Arc<Self>,
        service: LinkService,
        kind: HubKind,
        title: &str,
        artist: &str,
        path: Option<&str>,
    ) -> String {
        // An item of Apple Music or Spotify is its own link there.
        let own = path.and_then(public_link).filter(|link| match service {
            LinkService::AppleMusic => is_apple_music_url(link),
            LinkService::Spotify => try_parse_spotify_url(link).is_some(),
            _ => false,
        });
        if let Some(own) = own {
            return own;
        }
        let words = match kind {
            HubKind::Albums | HubKind::Songs => format!("{title} {artist}"),
            HubKind::Artists | HubKind::Videos => title.to_owned(),
        };
        let words = words.trim();
        let query = encode_component(words);
        match service {
            LinkService::AppleMusic => {
                let page = match kind {
                    HubKind::Albums => self.album_url(title, artist).await,
                    HubKind::Artists => self.artist_url(title).await,
                    HubKind::Songs | HubKind::Videos => None,
                };
                page.unwrap_or_else(|| format!("https://music.apple.com/us/search?term={query}"))
            }
            LinkService::Spotify => format!("https://open.spotify.com/search/{query}"),
            LinkService::YouTubeMusic => format!("https://music.youtube.com/search?q={query}"),
            LinkService::Deezer => {
                let kind = match kind {
                    HubKind::Albums => DeezerKind::Album,
                    HubKind::Artists => DeezerKind::Artist,
                    HubKind::Songs | HubKind::Videos => DeezerKind::Track,
                };
                let page = self.deezer_page(kind, title, artist).await;
                page.unwrap_or_else(|| deezer::search_page(words))
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use serde_json::json;

    use super::super::tests::{run, Stage};
    use super::*;
    use crate::library::IndexedItem;

    fn library() -> SharedCatalog {
        let item = IndexedItem {
            path: r"C:\Music\One.flac".into(),
            name: "One.flac".into(),
            title: Some("One".into()),
            album: Some("Record".into()),
            artist: Some("Band".into()),
            modified_ms: 1,
            created_ms: 1,
            extension: ".flac".into(),
            size_bytes: 1,
            genre: None,
            year: 0,
            duration_ms: 1000,
            rating: None,
            track_number: 1,
            is_video: false,
        };
        Some(Arc::new(Mutex::new(HubCatalog::new(vec![item], &[]))))
    }

    #[test]
    fn an_album_of_the_library_comes_first() {
        let stage = Stage::new();
        let link = "https://music.apple.com/us/album/record/5".to_owned();
        let found = run!(stage, |client| client.album_place(
            library(),
            vec![link],
            "Record",
            "Band",
            true
        ));
        assert_eq!(
            found.library.map(|album| album.title),
            Some("Record".into())
        );
        assert_eq!(stage.asked(""), 0);
    }

    #[test]
    fn what_no_one_has_says_why() {
        let stage = Stage::new();
        let miss = |path: &str, is_online| {
            let paths = vec![path.to_owned()];
            let found = run!(stage, |client| client
                .album_place(None, paths, "Other", "Band", is_online));
            found.miss
        };
        assert_eq!(miss("a.mp3", true), Some(Miss::NotInLibrary));
        let song = "applemusic://song/1";
        assert_eq!(miss(song, false), Some(Miss::NoServiceAnswer));
        assert_eq!(miss(song, true), Some(Miss::NoServiceAnswer));
    }

    #[test]
    fn a_link_to_an_artist_is_that_artist() {
        let stage = Stage::new();
        let paths = vec!["https://music.apple.com/us/artist/band/7".to_owned()];
        let found = run!(stage, |client| client
            .artist_place(None, &paths, "Band", "", true));
        assert_eq!(found.service.map(|artist| artist.id), Some("7".into()));
        let paths = vec!["a.mp3".to_owned()];
        let found = run!(stage, |client| client.artist_place(
            library(),
            &paths,
            "Song",
            " ",
            true
        ));
        assert_eq!((found.name, found.miss), (None, Some(Miss::NotInLibrary)));
    }

    #[test]
    fn an_item_is_its_own_link_on_its_own_service() {
        let stage = Stage::new();
        let link = |service, path: Option<&'static str>| {
            run!(stage, |client| client.share_link(
                service,
                HubKind::Songs,
                "A & B",
                "Band",
                path
            ))
        };
        let own = link(LinkService::AppleMusic, Some("applemusic://song/1"));
        assert!(own.starts_with("https://music.apple.com/") && own.contains('1'));
        assert_eq!(
            link(LinkService::Spotify, Some("applemusic://song/1")),
            "https://open.spotify.com/search/A%20%26%20B%20Band"
        );
        assert_eq!(
            link(LinkService::Deezer, None),
            "https://www.deezer.com/search/A%20%26%20B%20Band"
        );
    }

    #[test]
    fn a_playlist_has_a_row_for_every_item() {
        let stage = Stage::new();
        let song = "applemusic://song/1";
        stage.client.note_songs(vec![PlaylistSong {
            path: song.into(),
            title: "Noted".into(),
            artist: "Sky".into(),
            duration_ms: 9,
            ..PlaylistSong::default()
        }]);
        let paths = ["/x/Two.mp3", song, r"C:\Music\One.flac"]
            .map(str::to_owned)
            .to_vec();
        let (first, second) = (paths.clone(), paths.clone());
        let rows = run!(stage, |client| client.playlist_rows(library(), first));
        assert_eq!((rows[1].title.as_str(), rows[1].duration_ms), ("Noted", 9));
        assert!(!rows[1].in_library && rows[1].file_name.is_empty());
        assert_eq!((rows[2].title.as_str(), rows[2].in_library), ("One", true));
        assert!(!rows[0].title.is_empty());
        // Without a library each still has one.
        let rows = run!(stage, |client| client.playlist_rows(None, second));
        let own: Vec<_> = rows.into_iter().flat_map(|row| row.paths).collect();
        assert_eq!(own, paths);
    }

    #[test]
    fn other_albums_leave_out_editions_of_this_one() {
        let stage = Stage::new();
        let more = |title: &'static str| {
            run!(stage, |client| client.more_albums(
                library(),
                title,
                "band",
                None
            ))
        };
        let other = more("Another");
        assert_eq!(other.library.len(), 1);
        assert!(other.service.is_empty() && !other.is_signed_in);
        assert!(more("Record (Deluxe Edition)").library.is_empty());
        assert_eq!(stage.asked(""), 0, "nothing is asked without a service");
    }

    #[test]
    fn songs_are_called_as_the_library_has_them() {
        let stage = Stage::new();
        let song = |title: &str| PlaylistSong {
            path: "applemusic://song/1".into(),
            title: title.into(),
            ..PlaylistSong::default()
        };
        stage.client.note_songs(vec![song("Noted"), song("Later")]);
        let paths = [r"c:\music\one.flac", "applemusic://song/1", "/x/Two.mp3"];
        let names = stage
            .client
            .names_of(library(), paths.map(str::to_owned).to_vec());
        let titles: Vec<_> = names.iter().map(|song| song.title.as_str()).collect();
        assert_eq!(titles, ["One", "Noted", "Two"]);
        assert_eq!(
            serde_json::to_value(&names[0]).unwrap()["artist"],
            json!("Band")
        );
    }
}
