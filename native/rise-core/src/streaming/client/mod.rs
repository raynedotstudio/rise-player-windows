//! Asking the streaming services: what is signed in, and every request made for it. The shell makes
//! the requests themselves (see [`Shell`]); what to ask, in what order, and what the answers mean
//! is here, the same on every platform.

mod apple;
mod artwork;
mod catalog;
mod connect;
mod details;
mod devices;
mod direct;
#[cfg(test)]
mod direct_tests;
mod entry_songs;
mod extensions;
mod fused;
#[cfg(test)]
mod fused_tests;
mod home;
mod library;
mod lyrics;
mod net;
mod pages;
mod places;
mod playback;
#[cfg(test)]
mod playing_tests;
mod recommend;
mod saved_library;
mod sessions;
mod sign_in;
mod smart_queue;
mod soloist;
mod soloist_key;
#[cfg(test)]
mod soloist_tests;
mod song_details;
mod spotify;
#[cfg(test)]
mod tests;
mod updates;
mod visualisers;
mod web_player;
#[cfg(test)]
mod web_player_tests;

use std::collections::{HashMap, HashSet};
use std::path::PathBuf;
use std::sync::{Arc, Mutex, OnceLock};
use std::time::{Instant, SystemTime, UNIX_EPOCH};

use serde::{Deserialize, Serialize};

pub use artwork::{Hero, NoStill, OnAlbum, StillReader};
pub use catalog::{AlbumSongs, ArtistStart, SearchCategory};
pub use connect::{ChannelOrder, SpotifyDevice};
pub use details::TrackDetails;
pub use direct::{DirectEvent, DirectOrder, DirectSong};
pub use entry_songs::{Entry, EntrySongs, NoSongs};
pub use extensions::Offered;
pub use fused::{FusedSongs, LibraryStatus};
pub use home::{is_fresh, services_to_show, ConcertsPage, Feed, HomeTitles, Notice, Tab};
pub use library::{CoverAnswer, LikedSongs};
pub use lyrics::LyricsQuestion;
pub use net::{Priority, Request, Response, Shell};
pub use pages::Picture;
pub use places::{AlbumPlace, ArtistPlace, LinkService, Miss, SharedCatalog};
pub use playback::{
    DirectStream, Expanded, LeftOut, OpenedStream, Placed, StreamFailure, StreamInfo, YtDlpInfo,
};
pub use recommend::Seed;
pub use sessions::Session;
pub use sign_in::{SignInLook, SignInPage, SignInStage, SignInStep};
pub use soloist::{SoloistOrder, SoloistProblem, SoloistStatus};
pub use soloist_key::{KeyPage, KeyStage, KeyStep, TermsBlock, TermsPart};
pub use song_details::{OpeningDetails, SongDetails};
pub use updates::Release;
pub use web_player::{NowPlaying, Order, PlayerEvent, PlayerOpened, PlayerProblem, PlayerSettings};

use super::apple::api::CatalogAlbumDetails;
use super::apple::page::Page;
use super::cache::ResolutionCache;
use super::model::{ArtistCatalog, CatalogAlbum, Item, Origin, Provider, SearchResults, Track};
use super::search_page::SearchPage;
use super::youtube::Album;
use super::yt_dlp::YtDlp;
use crate::cd_metadata::LookupRelease;
use crate::error::{CoreError, CoreResult};
use crate::extensions::store::Listing;
use crate::media::known_tags::KnownTags;
use crate::playlists::service::PlaylistSong;
use crate::tasks::{lock, Found, Lookups, Shared, Slots};

/// Why a question was not answered.
#[derive(Debug, Clone, PartialEq, Eq, thiserror::Error)]
pub enum Failure {
    /// The service no longer accepts the sign-in.
    #[error("{0}")]
    SignedOut(String),
    /// The service answered with something that cannot be read.
    #[error("{0}")]
    Unreadable(String),
}

impl From<CoreError> for Failure {
    fn from(error: CoreError) -> Self {
        Self::Unreadable(error.to_string())
    }
}

type Answer<T> = Found<T, Failure>;

/// Why a link gave nothing to play. The shell has the words for each.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum Problem {
    /// Not a link this service has.
    NotSupported,
    /// Playlists, mixes and library items need a sign-in.
    SignIn,
    SignInForStation,
    SignInForVideo,
    SessionExpired,
    NoTracks,
    StationUnavailable,
    VideoNotFound,
}

/// What a link plays.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
pub struct Resolution {
    pub tracks: Vec<Track>,
    /// Set when there are no tracks.
    pub problem: Option<Problem>,
}

impl Resolution {
    fn of(tracks: Vec<Track>) -> Self {
        Self {
            tracks,
            problem: None,
        }
    }

    fn failed(problem: Problem) -> Self {
        Self {
            tracks: Vec::new(),
            problem: Some(problem),
        }
    }
}

/// What the shell knows a song in a list by, when the service itself has nothing to say about it.
#[derive(Debug, Clone, PartialEq, Eq, Deserialize)]
pub struct KnownSong {
    pub title: String,
    pub artist: String,
    pub album: String,
}

/// An artist's page while the rest of it is being read.
#[derive(Debug, Clone)]
struct ArtistEntry {
    start: ArtistCatalog,
    /// `None` when the start is all there is.
    whole: Option<Arc<Shared<Option<ArtistCatalog>>>>,
}

type Cache<T> = Lookups<T, Failure>;

/// Asks the streaming services, and remembers for the session what they said.
#[derive(Debug)]
pub struct Client {
    net: net::Net,
    sessions: sessions::Sessions,
    queries: spotify::Queries,

    itunes_items: Cache<Arc<Vec<Track>>>,
    itunes_songs: Cache<Option<Track>>,
    itunes_albums: Cache<Arc<Vec<Track>>>,
    catalog_albums: Cache<Arc<CatalogAlbumDetails>>,
    catalog_songs: Cache<String>,
    album_videos: Cache<Arc<Vec<Item>>>,
    /// Every video listed so far, so that playing one asks nothing more about it.
    videos: Mutex<HashMap<String, Item>>,
    origins: Cache<Origin>,
    canvases: Cache<Option<String>>,
    searches: Cache<Arc<SearchResults>>,
    further: Cache<Arc<Vec<SearchResults>>>,
    artists: Cache<Arc<ArtistEntry>>,
    collections: Cache<Arc<Resolution>>,

    pages: Cache<Arc<Page>>,
    pictures: Cache<PathBuf>,
    small_covers: Cache<PathBuf>,
    shrinking: Slots,
    public_albums: Cache<Vec<CatalogAlbum>>,
    artwork_streams: Cache<String>,
    /// `None` for a video that has none.
    stills: Cache<Option<PathBuf>>,
    making_stills: Slots,
    /// The songs behind the links of menus so far, so that one can offer to take back what was said.
    entry_songs: Mutex<HashMap<String, Vec<PlaylistSong>>>,

    yt_dlp: YtDlp,
    song_uploads: Cache<String>,
    /// `None` for a video that is not on YouTube, so that it goes straight to its preview.
    video_uploads: Cache<Option<String>>,
    album_uploads: Cache<Arc<Vec<Album>>>,
    direct_streams: Cache<DirectStream>,
    opened_streams: Cache<(OpenedStream, Instant)>,
    stream_infos: Cache<StreamInfo>,
    /// The songs whose YouTube links came from the saved matches, by link.
    remembered: Mutex<HashMap<String, Track>>,
    /// The songs Smart queue has given, by title and artist, so that it never gives one twice.
    suggested: Mutex<HashSet<String>>,
    /// The song behind each path a service's own player was given.
    service_tracks: Mutex<HashMap<String, Track>>,
    saved_matches: OnceLock<Option<Mutex<ResolutionCache>>>,

    /// The packages of the catalogue that were read, by where they are.
    offered: Mutex<HashMap<String, Listing>>,
    discs: Cache<LookupRelease>,
    song_credits: lyrics::KnownCredits,
    /// Counts the times each service's library was read or forgotten, so that a read that was stopped is not
    /// saved. It is held while the file is used.
    library_reads: Mutex<[u64; 2]>,
    fused: Mutex<fused::Fused>,
    /// What the songs from elsewhere are called, by path.
    track_details: Mutex<HashMap<String, TrackDetails>>,
    track_covers: Cache<Arc<Vec<u8>>>,
    known_tags: KnownTags,
    /// The number of the next page, and those that are open.
    search_pages: Mutex<(u64, HashMap<u64, SearchPage>)>,
    apple_player: web_player::Player,
    spotify_player: web_player::Player,
    soloist: soloist::Soloist,
    direct: direct::Direct,
    signing_in: Mutex<sign_in::SignIn>,
    first_service: Mutex<Option<Provider>>,
    /// The songs of one service on the other, by the path on their own.
    on_other_service: Cache<String>,
    /// The paths on their own service of the songs that play on the other.
    own_paths: Mutex<HashMap<String, String>>,
    folder: PathBuf,
    cache_folder: PathBuf,
}

impl Client {
    /// Waits, for work of the shell's own that goes on until it is cancelled.
    pub async fn pause(&self, ms: u64) {
        self.net.pause(ms).await;
    }

    /// `folder` is where the sign-ins and the library are kept, and `cache_folder` what can be found
    /// again.
    pub fn new(folder: PathBuf, cache_folder: PathBuf, shell: Box<dyn Shell>) -> Arc<Self> {
        let yt_dlp = YtDlp::new(cache_folder.join("yt-dlp"));
        Self::with_yt_dlp(folder, cache_folder, shell, yt_dlp)
    }

    fn with_yt_dlp(
        folder: PathBuf,
        cache_folder: PathBuf,
        shell: Box<dyn Shell>,
        yt_dlp: YtDlp,
    ) -> Arc<Self> {
        Arc::new(Self {
            net: net::Net::new(shell),
            sessions: sessions::Sessions::new(folder.clone()),
            queries: spotify::Queries::default(),
            itunes_items: Lookups::new(256),
            itunes_songs: Lookups::new(2048),
            itunes_albums: Lookups::new(256),
            catalog_albums: Lookups::new(256),
            catalog_songs: Lookups::new(2048),
            album_videos: Lookups::new(256),
            videos: Mutex::default(),
            origins: Lookups::new(256),
            canvases: Lookups::new(256),
            searches: Lookups::new(64),
            further: Lookups::new(64),
            artists: Lookups::new(64),
            collections: Lookups::new(64),
            pages: Lookups::new(512),
            pictures: Lookups::new(2048),
            small_covers: Lookups::new(1024),
            // Opening a large picture takes much memory for a moment.
            shrinking: Slots::new(2),
            public_albums: Lookups::new(64),
            artwork_streams: Lookups::new(128),
            stills: Lookups::new(4096),
            making_stills: Slots::new(3),
            entry_songs: Mutex::default(),
            yt_dlp,
            // A long playlist looks for every one of its songs, so there is room for several.
            song_uploads: Lookups::new(4096),
            video_uploads: Lookups::new(256),
            album_uploads: Lookups::new(256),
            direct_streams: Lookups::new(1024),
            opened_streams: Lookups::new(256),
            stream_infos: Lookups::new(4096),
            remembered: Mutex::default(),
            suggested: Mutex::default(),
            service_tracks: Mutex::default(),
            saved_matches: OnceLock::new(),
            offered: Mutex::default(),
            discs: Lookups::new(64),
            song_credits: lyrics::KnownCredits::default(),
            library_reads: Mutex::default(),
            fused: Mutex::default(),
            track_details: Mutex::default(),
            track_covers: Lookups::new(24),
            known_tags: KnownTags::default(),
            search_pages: Mutex::default(),
            apple_player: web_player::Player::new(Provider::AppleMusic),
            spotify_player: web_player::Player::new(Provider::Spotify),
            soloist: soloist::Soloist::default(),
            direct: direct::Direct::default(),
            signing_in: Mutex::default(),
            first_service: Mutex::default(),
            // A long playlist looks for every one of its songs.
            on_other_service: Lookups::new(4096),
            own_paths: Mutex::default(),
            folder,
            cache_folder,
        })
    }

    /// Uses the matches saved in earlier sessions; `None` when they cannot be, which only means that
    /// songs are looked for again.
    fn matches<T>(
        &self,
        use_them: impl FnOnce(&mut ResolutionCache) -> CoreResult<T>,
    ) -> Option<T> {
        let matches = self.saved_matches.get_or_init(|| {
            ResolutionCache::open(&self.cache_folder.join("streaming-matches.json"))
                .map(Mutex::new)
                .map_err(|error| {
                    self.net
                        .log(format!("The saved matches cannot be used: {error}"));
                })
                .ok()
        });
        use_them(&mut lock(matches.as_ref()?))
            .map_err(|error| self.net.log(format!("The saved matches failed: {error}")))
            .ok()
    }

    /// Hands over what [`Shell::send`] or [`Shell::wait`] was asked for.
    pub fn answer(&self, id: u64, response: Response) {
        self.net.answer(id, response);
    }

    /// The session of a service; `None` when nobody is signed in, or it has run out.
    pub fn session(&self, provider: Provider) -> Option<Session> {
        self.sessions.load(provider, self.shell())
    }

    /// Whether somebody signed in, even if the token has run out since and has to be renewed.
    pub fn has_signed_in(&self, provider: Provider) -> bool {
        self.sessions.has_signed_in(provider, self.shell())
    }

    /// The services that are signed in to, with the one the listener wants first.
    pub fn signed_in_providers(&self) -> Vec<Provider> {
        let mut providers = self.sessions.providers(self.shell());
        let first = *lock(&self.first_service);
        providers.sort_by_key(|provider| Some(*provider) != first);
        providers
    }

    /// The first of the services that are signed in to.
    pub fn signed_in_provider(&self) -> Option<Provider> {
        self.signed_in_providers().first().copied()
    }

    /// Says which service to stream with: it comes first where several have the same thing, or only
    /// one can be shown, and it plays the songs of the others that it has too. With `None` every song
    /// plays on its own service.
    pub fn put_first(&self, provider: Option<Provider>) {
        let before = std::mem::replace(&mut *lock(&self.first_service), provider);
        if before != provider && self.signed_in_providers().len() > 1 {
            self.shell().library_changed();
        }
    }

    pub fn sign_in(self: &Arc<Self>, session: Session) {
        let provider = session.provider;
        self.sessions.save(session, self.shell());
        self.library_follows(provider);
        self.player_follows(provider);
    }

    /// Replaces a session with a fresher one of the same listener.
    pub fn renew(&self, session: Session) {
        self.sessions.renew(session, self.shell());
    }

    pub fn sign_out(self: &Arc<Self>, provider: Provider) {
        if provider == Provider::Spotify {
            self.forget_soloist();
        }
        if self.sessions.clear(provider, self.shell()) {
            self.library_follows(provider);
        }
    }

    fn shell(&self) -> &dyn Shell {
        self.net.shell.as_ref()
    }

    /// A session requests can be made with.
    fn usable(&self, provider: Provider) -> Option<Session> {
        self.session(provider).filter(Session::is_usable)
    }
}

fn now_ms() -> i64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map_or(0, |time| {
            i64::try_from(time.as_millis()).unwrap_or(i64::MAX)
        })
}

/// A seed that differs each time; nothing here needs better randomness.
fn random_seed() -> u64 {
    use std::hash::{BuildHasher, Hasher};
    let mut hasher = std::hash::RandomState::new().build_hasher();
    hasher.write_u64(Instant::now().elapsed().as_nanos() as u64);
    hasher.finish()
}

/// Whether two texts name the same thing, ignoring case and surrounding spaces.
fn is_same_name(a: &str, b: &str) -> bool {
    crate::text::same_ignoring_case(a.trim(), b.trim())
}
