//! What plays an item: a service's own player, an upload on YouTube, or the address of a stream.

use std::path::Path;
use std::sync::Arc;
use std::time::{Duration, Instant};

use serde::Serialize;

use super::catalog::SearchCategory;
use super::net::{Request, Response};
use super::{now_ms, Client, KnownSong, Problem, Resolution, TrackDetails};
use crate::files;
use crate::media::source::{is, kinds_of};
use crate::playback::gathering::AT_ONCE;
use crate::playback::opening::is_collection_link;
use crate::playback::upcoming::tries;
use crate::streaming::apple::link::{self, Link, LinkKind};
use crate::streaming::apple::matcher;
use crate::streaming::cache::TrackKey;
use crate::streaming::links::{is_apple_music_url, try_parse_spotify_url, SpotifyLinkKind};
use crate::streaming::model::{Item, Provider, Track};
use crate::streaming::resolve::{self, ResponseKind, StreamPlan};
use crate::streaming::video_match;
use crate::streaming::youtube::{self, Album, Entry, VideoInfo};
use crate::streaming::yt_dlp::{Urgency, USER_AGENT};
use crate::streaming::{smooth, spotify};
use crate::tasks::{at_once, lock};
use crate::text::{filled, is_blank, lower};

const VIDEO_HITS: usize = 5;
/// How long a stream's address is used without asking for it again.
const STREAM_LIFETIME: Duration = Duration::from_secs(10 * 60);
const MOST_MANIFEST_BYTES: usize = 2 * 1024 * 1024;
const MOST_CHECKED_BYTES: usize = 512 * 1024;
const MOST_PAGE_BYTES: usize = 1024 * 1024;

/// The sound behind a YouTube link, and the browser name its address was signed for.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct DirectStream {
    pub url: String,
    pub user_agent: Option<String>,
    /// In Unix seconds.
    #[serde(skip)]
    usable_until: i64,
}

/// Why a stream cannot be opened. The shell has the words for each.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase", tag = "kind", content = "status")]
pub enum StreamFailure {
    /// The server answered with this HTTP status.
    Refused(u16),
    Unreachable,
    Protected,
    ProtectedSmoothStreaming,
}

/// What to open for a stream's address.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct OpenedStream {
    pub media_url: String,
    /// The page the media was found on, which its server may want to be named.
    pub referer_url: Option<String>,
    pub failure: Option<StreamFailure>,
}

impl OpenedStream {
    fn of(url: impl Into<String>) -> Self {
        Self {
            media_url: url.into(),
            referer_url: None,
            failure: None,
        }
    }

    fn failed(url: &str, failure: StreamFailure) -> Self {
        Self {
            failure: Some(failure),
            ..Self::of(url)
        }
    }
}

/// What a stream is called, for one that has no file to say.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct StreamInfo {
    pub title: String,
    pub artist: String,
    pub album: String,
    pub artwork_url: Option<String>,
}

/// The listener's copy of yt-dlp, as the player engine needs to know it.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct YtDlpInfo<'a> {
    pub is_installed: bool,
    pub cache_folder: Option<&'a Path>,
    pub user_agent: &'static str,
}

fn key_of(track: &Track) -> String {
    format!(
        "{}\n{}\n{}\n{}",
        track.title,
        track.artist,
        track.album,
        track.duration / 1000
    )
}

fn saved_key(track: &Track) -> TrackKey<'_> {
    TrackKey {
        title: &track.title,
        artist: &track.artist,
        album: &track.album,
        duration_secs: track.duration / 1000,
    }
}

fn is_album(url: &str) -> bool {
    match Link::parse(url) {
        Some(link) => link.kind == LinkKind::Album,
        None => try_parse_spotify_url(url).is_some_and(|(kind, _)| kind == SpotifyLinkKind::Album),
    }
}

/// A song of a list that plays, and what plays it.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Placed {
    pub place: usize,
    pub path: String,
}

/// Why something was left out: the service said so, or else there is nothing to play a video from.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct LeftOut {
    pub link: String,
    pub problem: Option<Problem>,
}

/// Items to add to the queue, with the links among them replaced by the songs behind them.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Expanded {
    pub paths: Vec<String>,
    /// The last thing worth telling the listener.
    pub left_out: Option<LeftOut>,
}

/// The service a song is from, and the path that plays it there. `None` for anything else, as a
/// station or an episode, which only its own service has.
fn own_path(track: &Track) -> Option<(Provider, String)> {
    if let Some(id) = track.spotify_id.as_deref() {
        let path = spotify::is_id(id).then(|| spotify::playable_uri(id))??;
        return Some((Provider::Spotify, path));
    }
    let id = track.apple_music_id.as_deref();
    let id = id.filter(|id| link::is_song_id(id))?;
    Some((Provider::AppleMusic, link::queue_path(id)?))
}

fn preview_of(track: &Track) -> Option<String> {
    track
        .preview_url
        .as_deref()
        .and_then(filled)
        .map(str::to_owned)
}

impl Client {
    /// What a link of either service plays. An album's songs do not change, unlike a playlist's, so
    /// they are read once a session.
    pub async fn collection(self: &Arc<Self>, url: &str) -> Resolution {
        if !is_album(url) {
            return self.read_collection(url).await;
        }
        // What a service gives depends on who is signed in.
        let key = format!("{:?}\n{url}", self.signed_in_providers());
        let (client, wanted) = (Arc::clone(self), url.to_owned());
        let album = self
            .collections
            .get(key.clone(), || async move {
                Ok(Some(Arc::new(client.read_collection(&wanted).await)))
            })
            .await
            .ok()
            .flatten();
        let album = album.map_or_else(
            || Resolution::failed(Problem::NoTracks),
            Arc::unwrap_or_clone,
        );
        if album.problem.is_some() {
            self.collections.remove(&key);
        }
        album
    }

    async fn read_collection(self: &Arc<Self>, url: &str) -> Resolution {
        if is_apple_music_url(url) {
            self.resolve_apple(url).await
        } else {
            self.resolve_spotify(url).await
        }
    }

    /// A path that plays a song or video in full where that can be had, or else its preview clip;
    /// `None` when nothing does. A song in the listener's own library plays from there, and a video
    /// from its official upload: no service's song player shows one. A song plays in its service's
    /// own player for a signed-in listener, unless Spotify has said that it cannot here, or on the
    /// service they want to stream with when that has it.
    /// Anything else plays from its upload on YouTube Music.
    pub async fn playable(self: &Arc<Self>, track: Track) -> Option<String> {
        if track.library_path.is_some() {
            return track.library_path;
        }
        if track.is_video {
            return self.find_video(&track).await.or_else(|| preview_of(&track));
        }
        if let Some(path) = self.on_wanted_service(&track).await {
            return Some(path);
        }
        if let Some(path) = track.spotify_id.as_deref().and_then(spotify::playable_uri) {
            if self.spotify_plays() && self.has_signed_in(Provider::Spotify) {
                lock(&self.service_tracks).insert(path.clone(), track);
                return Some(path);
            }
        }
        self.playable_beyond_spotify(track).await
    }

    /// The path of the same recording on the service the listener wants to stream with. `None` when
    /// that is the song's own, does not have it or cannot be asked.
    async fn on_wanted_service(self: &Arc<Self>, track: &Track) -> Option<String> {
        let wanted = (*lock(&self.first_service))?;
        let (provider, own) = own_path(track).filter(|(provider, _)| *provider != wanted)?;
        if wanted == Provider::Spotify && !self.spotify_plays() {
            return None;
        }
        let session = self.usable(wanted)?;
        let (client, song) = (Arc::clone(self), track.clone());
        let found = self.on_other_service.get(own.clone(), || async move {
            let term = matcher::search_term(&song.title, &song.artist);
            let songs = client.search_page(&session, &term, SearchCategory::Songs, 0);
            let songs = songs
                .await?
                .map(|results| results.songs)
                .unwrap_or_default();
            let songs: Vec<Track> = songs.iter().map(Item::to_track).collect();
            let same = matcher::find_recording(&song, songs.iter());
            Ok(same.and_then(own_path).map(|(_, path)| path))
        });
        let path = found.await.unwrap_or_else(|error| {
            let (from, to) = (provider.name(), wanted.name());
            self.net.log(format!(
                "A song of {from} was not looked for on {to}: {error}"
            ));
            None
        })?;
        lock(&self.service_tracks).insert(path.clone(), track.clone());
        lock(&self.own_paths).insert(path.clone(), own);
        Some(path)
    }

    /// Notes what a song is called, for the path that plays it.
    pub(super) fn note_track(&self, track: &Track, path: &str) {
        // The library knows its own songs already.
        if track.library_path.is_some() {
            return;
        }
        let details = TrackDetails {
            title: track.title.clone(),
            artist: track.artist.clone(),
            album: track.album.clone(),
            artwork_url: track.artwork_url.clone(),
            is_video_preview: track.is_video && preview_of(track).as_deref() == Some(path),
            duration: track.duration,
        };
        self.set_track_details(path, details);
    }

    async fn playable_and_noted(self: &Arc<Self>, track: Track) -> Option<String> {
        let path = self.playable(track.clone()).await?;
        self.note_track(&track, &path);
        Some(path)
    }

    /// The song of a list to start with: the one asked for, or else the first that plays.
    pub async fn first_playable(
        self: &Arc<Self>,
        tracks: Vec<Track>,
        asked: usize,
    ) -> Option<Placed> {
        for place in tries(asked, tracks.len()) {
            if let Some(path) = self.playable_and_noted(tracks[place].clone()).await {
                return Some(Placed { place, path });
            }
        }
        None
    }

    /// What plays each of `tracks`; `None` for one that nothing does. They are looked up a few at a
    /// time.
    pub async fn playables(self: &Arc<Self>, tracks: Vec<Track>) -> Vec<Option<String>> {
        let songs = tracks.into_iter();
        at_once(AT_ONCE, songs.map(|track| self.playable_and_noted(track))).await
    }

    /// Replaces the links to albums, playlists and songs of a service among `paths` by what plays
    /// the songs behind them.
    pub async fn expand(self: &Arc<Self>, paths: Vec<String>) -> Expanded {
        let mut all = Expanded::default();
        for path in paths {
            if !is_collection_link(&path) {
                all.paths.push(path);
                continue;
            }
            let found = self.collection(&path).await;
            if found.problem.is_some() {
                all.left_out = Some(LeftOut {
                    link: path,
                    problem: found.problem,
                });
                continue;
            }
            let videos: Vec<bool> = found.tracks.iter().map(|track| track.is_video).collect();
            let songs = self.playables(found.tracks).await;
            // A song that nothing plays is left out of its album, but a video was asked for by
            // itself.
            let is_missing =
                |(song, is_video): (&Option<String>, &bool)| song.is_none() && *is_video;
            if songs.iter().zip(&videos).any(is_missing) {
                all.left_out = Some(LeftOut {
                    link: path,
                    problem: None,
                });
            }
            all.paths.extend(songs.into_iter().flatten());
        }
        all
    }

    /// Another path for a song that its service's own player could not play. `known` is what the
    /// player knows it by, for a queue from an earlier session.
    pub async fn fallback(
        self: &Arc<Self>,
        path: &str,
        known: Option<KnownSong>,
    ) -> Option<String> {
        let track = lock(&self.service_tracks).get(path).cloned();
        let track = track.or_else(|| {
            known
                .filter(|song| !is_blank(&song.title))
                .map(|song| Track {
                    title: song.title,
                    artist: song.artist,
                    album: song.album,
                    ..Track::default()
                })
        })?;
        // One that was to play on the other service still has its own, which is tried once.
        let own = lock(&self.own_paths).remove(path);
        if let Some(own) = own {
            let provider = own_path(&track).map(|(provider, _)| provider);
            let plays = provider != Some(Provider::Spotify) || self.spotify_plays();
            if plays && provider.is_some_and(|provider| self.has_signed_in(provider)) {
                lock(&self.service_tracks).insert(own.clone(), track);
                return Some(own);
            }
        }
        if link::song_id_of(path).is_some() {
            self.playable_beyond_services(&track).await
        } else {
            self.playable_beyond_spotify(track).await
        }
    }

    async fn playable_beyond_spotify(self: &Arc<Self>, track: Track) -> Option<String> {
        let path = track.apple_music_id.as_deref().and_then(link::queue_path);
        match path {
            Some(path) if self.session(Provider::AppleMusic).is_some() => {
                lock(&self.service_tracks).insert(path.clone(), track);
                Some(path)
            }
            _ => self.playable_beyond_services(&track).await,
        }
    }

    async fn playable_beyond_services(self: &Arc<Self>, track: &Track) -> Option<String> {
        self.find_song(track).await.or_else(|| preview_of(track))
    }

    // YouTube, through yt-dlp.

    pub fn yt_dlp_info(&self) -> YtDlpInfo<'_> {
        YtDlpInfo {
            is_installed: self.yt_dlp.program().is_some(),
            cache_folder: self.yt_dlp.cache(),
            user_agent: USER_AGENT,
        }
    }

    async fn run(&self, args: &[&str], urgency: Urgency) -> Option<String> {
        self.yt_dlp
            .ask(args, urgency)
            .await
            .unwrap_or_else(|reason| {
                self.net.log(reason);
                None
            })
    }

    async fn list(&self, args: &[&str], urgency: Urgency) -> Vec<Entry> {
        let all = [&["--flat-playlist", "--dump-json"], args].concat();
        let output = self.run(&all, urgency).await;
        output.map_or_else(Vec::new, |output| youtube::parse_entries(&output))
    }

    /// The official upload of a song, as a YouTube Music link.
    async fn find_song(self: &Arc<Self>, track: &Track) -> Option<String> {
        self.yt_dlp.program()?;
        let (client, wanted) = (Arc::clone(self), track.clone());
        let found = self.song_uploads.get(key_of(track), || async move {
            Ok(client.look_for_song(wanted).await)
        });
        found.await.ok().flatten()
    }

    async fn look_for_song(self: &Arc<Self>, track: Track) -> Option<String> {
        let now = now_ms() / 1000;
        // One that was matched in an earlier session starts without a search.
        let saved = self
            .matches(|matches| Ok(matches.get(saved_key(&track), now).map(str::to_owned)))
            .flatten();
        if let Some(id) = saved {
            let url = youtube::song_url(&id);
            lock(&self.remembered).insert(url.clone(), track);
            return Some(url);
        }
        let search = format!("ytsearch3:{} - {}", track.artist, track.title);
        let hits = youtube::videos(self.list(&[&search], Urgency::Background).await);
        let id = match youtube::pick_song(&track, &hits) {
            Some(id) => id,
            // The official album is a slower way to it.
            None => self.find_on_album(&track).await?,
        };
        self.matches(|matches| matches.put(saved_key(&track), &id, now));
        Some(youtube::song_url(&id))
    }

    async fn find_on_album(self: &Arc<Self>, track: &Track) -> Option<String> {
        if is_blank(&track.album) {
            return None;
        }
        let query = format!("{} {}", track.artist, track.album);
        let client = Arc::clone(self);
        let albums = self
            .album_uploads
            .get(lower(&query), || async move {
                Ok(client.look_for_albums(&query).await.map(Arc::new))
            })
            .await
            .ok()
            .flatten()?;
        youtube::find_on_albums(track, &albums)
    }

    /// `None` when the search itself gave nothing, so that it is tried again.
    async fn look_for_albums(&self, query: &str) -> Option<Vec<Album>> {
        let page = youtube::music_search_url(query);
        let hits = self
            .list(&["--playlist-end", "5", &page], Urgency::Background)
            .await;
        if hits.is_empty() {
            return None;
        }
        let albums = hits
            .iter()
            .filter(|hit| hit.url.contains("/browse/MPRE"))
            .take(3)
            .map(|hit| async {
                youtube::album_of(self.list(&[&hit.url], Urgency::Background).await)
            });
        Some(at_once(3, albums).await.into_iter().flatten().collect())
    }

    /// The official upload of a music video, as a link that plays it as video. It is kept only for
    /// the session: the saved matches are of songs.
    async fn find_video(self: &Arc<Self>, video: &Track) -> Option<String> {
        self.yt_dlp.program()?;
        let (client, wanted) = (Arc::clone(self), video.clone());
        let found = self.video_uploads.get(key_of(video), || async move {
            Ok(client.look_for_video(&wanted).await)
        });
        found.await.ok().flatten().flatten()
    }

    /// `None` when the search could not run, which says nothing about the video; `Some(None)` when
    /// no hit is confidently it.
    async fn look_for_video(&self, video: &Track) -> Option<Option<String>> {
        let query = video_match::search_query(&video.title, &video.artist);
        let search = format!("ytsearch{VIDEO_HITS}:{query}");
        // Somebody waits for the video they just picked.
        let hits = self.list(&[&search], Urgency::Now).await;
        if hits.is_empty() {
            return None;
        }
        let hits = youtube::videos(hits);
        let candidates: Vec<_> = hits
            .iter()
            .map(|hit| video_match::Candidate {
                title: hit.title.clone().unwrap_or_default(),
                duration: hit.duration,
                channel: hit.channel.clone(),
            })
            .collect();
        let best = video_match::pick_best(&candidates, &video.title, &video.artist, video.duration);
        Some(
            best.and_then(|index| hits[index].id.as_deref())
                .map(youtube::video_url),
        )
    }

    /// The stream behind a YouTube link when it is here already.
    pub fn ready_stream(&self, watch_url: &str) -> Option<DirectStream> {
        let known = self.direct_streams.known(watch_url)?;
        if known.usable_until > now_ms() / 1000 {
            return Some(known);
        }
        self.direct_streams.remove(watch_url);
        None
    }

    /// Forgets a stream that did not play.
    pub fn forget_stream(&self, watch_url: &str) {
        self.direct_streams.remove(watch_url);
    }

    /// The stream behind a YouTube link, so that the engine can open it at once.
    pub async fn direct_stream(
        self: &Arc<Self>,
        watch_url: &str,
        is_urgent: bool,
    ) -> Option<DirectStream> {
        if is_blank(watch_url) {
            return None;
        }
        self.yt_dlp.program()?;
        if let Some(ready) = self.ready_stream(watch_url) {
            return Some(ready);
        }
        let (client, wanted) = (Arc::clone(self), watch_url.to_owned());
        let urgency = if is_urgent {
            Urgency::Now
        } else {
            Urgency::Background
        };
        let found = self
            .direct_streams
            .get(watch_url.to_owned(), || async move {
                Ok(client.extract_stream(&wanted, urgency).await)
            });
        found.await.ok().flatten()
    }

    async fn extract_stream(&self, watch_url: &str, urgency: Urgency) -> Option<DirectStream> {
        let args = [
            "--no-playlist",
            "-f",
            "bestaudio/best",
            "--print",
            youtube::STREAM,
            watch_url,
        ];
        let output = self.run(&args, urgency).await;
        let Some((url, user_agent)) = output.and_then(|text| youtube::parse_stream(&text)) else {
            // A saved match that plays no more is forgotten, so that the next play searches again.
            let track = lock(&self.remembered).remove(watch_url);
            if let Some(track) = track {
                self.song_uploads.remove(&key_of(&track));
                self.matches(|matches| matches.remove(saved_key(&track)));
            }
            return None;
        };
        Some(DirectStream {
            usable_until: resolve::url_usable_until(&url, now_ms() / 1000),
            url,
            user_agent,
        })
    }

    /// What a YouTube link is called. Apple Music knows songs best; YouTube fills in the rest.
    pub async fn stream_info(self: &Arc<Self>, url: &str) -> Option<StreamInfo> {
        if !youtube::is_youtube(url) {
            return None;
        }
        let (client, wanted) = (Arc::clone(self), url.to_owned());
        let found = self.stream_infos.get(url.to_owned(), || async move {
            Ok(client.read_stream_info(&wanted).await)
        });
        found.await.ok().flatten()
    }

    async fn read_stream_info(self: &Arc<Self>, url: &str) -> Option<StreamInfo> {
        // The embed is a small request, answered long before yt-dlp has started.
        let embed = Request::get(youtube::embed_url(url)).at_most(64 * 1024);
        let embed = self.net.public(embed).await;
        if let Some(info) = embed.and_then(|json| youtube::parse_embed(&json)) {
            if let Some(song) = self.find_track(&info.title, &info.artist).await {
                return Some(named(song, info.picture));
            }
            if !is_blank(&info.artist) {
                return Some(as_info(info));
            }
        }
        let args = ["--skip-download", "--print", youtube::DETAILS, url];
        let output = self.run(&args, Urgency::Background).await?;
        let info = youtube::parse_details(&output)?;
        match self.find_track(&info.title, &info.artist).await {
            Some(song) => Some(named(song, info.picture)),
            None => Some(as_info(info)),
        }
    }

    // Any other stream.

    /// Looks up what a stream will need, so that it starts at once when its turn comes. Anything else
    /// needs nothing.
    pub async fn prepare_stream(self: &Arc<Self>, url: &str) {
        let kinds = kinds_of(url);
        if kinds & is::YOUTUBE_MUSIC != 0 {
            self.direct_stream(url, false).await;
        } else if kinds & is::STREAM != 0 {
            self.open_stream(url).await;
        }
    }

    /// Finds out what to open for a stream's address: a page's media, or a manifest in a form that
    /// plays.
    pub async fn open_stream(self: &Arc<Self>, url: &str) -> OpenedStream {
        if let Some((opened, until)) = self.opened_streams.known(url) {
            if until > Instant::now() && opened.failure.is_none() {
                return opened;
            }
            self.opened_streams.remove(url);
        }
        let (client, wanted) = (Arc::clone(self), url.to_owned());
        let opened = self.opened_streams.get(url.to_owned(), || async move {
            let opened = client.look_at_stream(&wanted).await;
            Ok(Some((opened, Instant::now() + STREAM_LIFETIME)))
        });
        let opened = opened.await.ok().flatten();
        opened.map_or_else(|| OpenedStream::of(url), |(opened, _)| opened)
    }

    async fn look_at_stream(&self, url: &str) -> OpenedStream {
        match resolve::plan(url) {
            StreamPlan::Passthrough | StreamPlan::DirectMedia => OpenedStream::of(url),
            StreamPlan::Manifest => {
                let request = Request::get(url).at_most(MOST_CHECKED_BYTES);
                let response = self.net.send(&request).await;
                match failure_of(&response) {
                    Some(failure) => OpenedStream::failed(url, failure),
                    None if resolve::has_proprietary_drm(&text_of(&response)) => {
                        OpenedStream::failed(url, StreamFailure::Protected)
                    }
                    None => OpenedStream::of(url),
                }
            }
            StreamPlan::SmoothManifest => {
                let request = Request::get(url).at_most(MOST_MANIFEST_BYTES);
                let response = self.net.send(&request).await;
                match failure_of(&response) {
                    Some(failure) => OpenedStream::failed(url, failure),
                    None => self.open_xml(url, &response),
                }
            }
            StreamPlan::Inspect => {
                let mut request = Request::get(url).at_most(MOST_MANIFEST_BYTES);
                request.only_types = ["xml", "sstr", "html"].map(str::to_owned).to_vec();
                let response = self.net.send(&request).await;
                if let Some(failure) = failure_of(&response) {
                    return OpenedStream::failed(url, failure);
                }
                match resolve::response_kind(&response.media_type) {
                    ResponseKind::Xml => self.open_xml(url, &response),
                    ResponseKind::Html => {
                        let page = address_of(url, &response);
                        let html = &response.body[..response.body.len().min(MOST_PAGE_BYTES)];
                        let html = String::from_utf8_lossy(html);
                        match resolve::extract_media_url(&html, page) {
                            Some(media_url) => OpenedStream {
                                media_url,
                                referer_url: Some(page.to_owned()),
                                failure: None,
                            },
                            // The engine's own yt-dlp may know the page.
                            None => OpenedStream::of(url),
                        }
                    }
                    ResponseKind::Media => OpenedStream::of(address_of(url, &response)),
                }
            }
        }
    }

    fn open_xml(&self, url: &str, response: &Response) -> OpenedStream {
        let address = address_of(url, response);
        let xml = text_of(response);
        if !smooth::is_manifest(&xml) {
            return OpenedStream::of(address);
        }
        if smooth::is_protected(&xml) {
            return OpenedStream::failed(url, StreamFailure::ProtectedSmoothStreaming);
        }
        let file = std::env::temp_dir()
            .join("RiseMediaPlayer")
            .join(format!("ism_{}.mpd", files::name_for(address)));
        let written = smooth::to_dash(&xml, address)
            .map_err(|error| error.to_string())
            .and_then(|dash| {
                files::write_whole(&file, dash.as_bytes()).map_err(|error| error.to_string())
            });
        match written {
            Ok(()) => OpenedStream::of(file.to_string_lossy()),
            Err(error) => {
                self.net
                    .log(format!("A manifest could not be converted: {error}"));
                OpenedStream::of(url)
            }
        }
    }
}

fn text_of(response: &Response) -> std::borrow::Cow<'_, str> {
    String::from_utf8_lossy(&response.body)
}

fn address_of<'a>(asked: &'a str, response: &'a Response) -> &'a str {
    filled(&response.url).unwrap_or(asked)
}

fn failure_of(response: &Response) -> Option<StreamFailure> {
    match response.status {
        0 => Some(StreamFailure::Unreachable),
        _ if response.is_ok() => None,
        status => Some(StreamFailure::Refused(status)),
    }
}

fn named(song: Track, picture: Option<String>) -> StreamInfo {
    StreamInfo {
        title: song.title,
        artist: song.artist,
        album: song.album,
        artwork_url: song.artwork_url.or(picture),
    }
}

fn as_info(info: VideoInfo) -> StreamInfo {
    StreamInfo {
        title: info.title,
        artist: info.artist,
        album: info.album,
        artwork_url: info.picture,
    }
}
