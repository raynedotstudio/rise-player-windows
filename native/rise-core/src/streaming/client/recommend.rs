//! Songs a service recommends after a song, for Smart queue: Spotify's own autoplay radio for the
//! track, or, from Apple Music, the top songs of the artists Apple lists as similar.

use std::collections::HashSet;
use std::sync::Arc;

use serde::Deserialize;

use super::apple::storefront_of;
use super::net::Request;
use super::spotify::as_web_player;
use super::{random_seed, Client, Failure};
use crate::playback::queue::XorShift64Star;
use crate::streaming::apple::api;
use crate::streaming::apple::link::{is_numeric, song_id_of};
use crate::streaming::model::{Provider, Track};
use crate::streaming::spotify::{id_of, search, TRACK_PREFIX};
use crate::tasks::at_once;
use crate::text::{is_blank, match_key};

const RADIO: &str = "https://spclient.wg.spotify.com/radio-apollo/v3";
const SIMILAR_ARTISTS: usize = 4;
const SONGS_PER_ARTIST: usize = 5;
/// A few extra, as some turn out to be songs that are queued already from another source.
const SPARE: usize = 3;

/// The song to follow.
#[derive(Debug, Clone, Deserialize)]
pub struct Seed {
    pub path: String,
    pub title: String,
    pub artist: String,
}

/// The same song from any source has the same key.
fn song_key(track: &Track) -> String {
    format!("{}|{}", match_key(&track.title), match_key(&track.artist))
}

fn shuffle<T>(items: &mut [T], random: &mut XorShift64Star) {
    for last in (1..items.len()).rev() {
        items.swap(last, random.below(last + 1));
    }
}

impl Client {
    /// Up to `count` songs to play after `seed`. The service it comes from is asked first, then the
    /// other. `exclude` holds the paths, and the title and artist keys, of songs not to give.
    /// Spotify is only asked while its songs can play here.
    pub async fn recommend(
        self: &Arc<Self>,
        seed: &Seed,
        exclude: &HashSet<String>,
        count: usize,
    ) -> Vec<Track> {
        let mut services = [Provider::Spotify, Provider::AppleMusic];
        let is_apple = seed.path.to_ascii_lowercase().starts_with("applemusic://");
        if is_apple {
            services.reverse();
        }
        for provider in services {
            if provider == Provider::Spotify && !self.spotify_plays() {
                continue;
            }
            let found = match provider {
                Provider::Spotify => Ok(self.spotify_radio(seed, exclude, count).await),
                Provider::AppleMusic => self.similar_artists_songs(seed, count).await,
            };
            let tracks = match found {
                Ok(tracks) => tracks,
                Err(error) => {
                    self.net.log(format!(
                        "Smart queue: {provider:?} couldn't recommend songs: {error}"
                    ));
                    continue;
                }
            };
            let mut known = HashSet::new();
            let mut fresh: Vec<Track> = tracks
                .into_iter()
                .filter(|track| {
                    let key = song_key(track);
                    !exclude.contains(&key) && known.insert(key)
                })
                .collect();
            fresh.truncate(count);
            if !fresh.is_empty() {
                self.net.log(format!(
                    "Smart queue: {} songs recommended by {provider:?}.",
                    fresh.len()
                ));
                return fresh;
            }
        }
        Vec::new()
    }

    /// What Spotify plays by itself once a queue ends: its radio for the track.
    async fn spotify_radio(
        self: &Arc<Self>,
        seed: &Seed,
        exclude: &HashSet<String>,
        count: usize,
    ) -> Vec<Track> {
        let Some(session) = self.usable(Provider::Spotify) else {
            return Vec::new();
        };
        let id = match id_of(&seed.path, TRACK_PREFIX) {
            Some(id) => Some(id.to_owned()),
            None if is_blank(&seed.title) => None,
            None => {
                let term = format!("{} {}", seed.title, seed.artist);
                self.spotify_search(&session, term.trim(), 10, 0)
                    .await
                    .and_then(|json| search::find_track_id(&json, &seed.title, &seed.artist))
            }
        };
        let Some(id) = id else { return Vec::new() };
        let uri = format!("{TRACK_PREFIX}{id}");
        for url in [
            format!("{RADIO}/stations/{uri}?autoplay=true&count=20"),
            format!("{RADIO}/tracks/{uri}?autoplay=true&count=20&isVideo=false"),
        ] {
            let request = as_web_player(Request::get(url), &session);
            let answer = match self.net.authorized(&session, request).await {
                Ok(Some(answer)) => answer,
                Ok(None) => continue,
                Err(error) => {
                    self.net.log(format!("Smart queue: {error}"));
                    return Vec::new();
                }
            };
            let ids = search::recommended_track_ids(&String::from_utf8_lossy(&answer), Some(&id));
            let ids = ids
                .into_iter()
                .filter(|id| !exclude.contains(&format!("{TRACK_PREFIX}{id}")))
                .take(count + SPARE);
            let songs = ids.map(|id| async move {
                let url = format!("https://open.spotify.com/track/{id}");
                let mut track = self.resolve_spotify(&url).await.tracks.into_iter().next()?;
                track.spotify_id = Some(id);
                Some(track)
            });
            let songs = at_once(usize::MAX, songs).await;
            return songs.into_iter().flatten().collect();
        }
        Vec::new()
    }

    async fn similar_artists_songs(
        self: &Arc<Self>,
        seed: &Seed,
        count: usize,
    ) -> Result<Vec<Track>, Failure> {
        let Some(session) = self.usable(Provider::AppleMusic) else {
            return Ok(Vec::new());
        };
        let storefront = storefront_of(Some(&session), None);
        let id = match song_id_of(&seed.path) {
            Some(id) => Some(id.to_owned()),
            None => {
                let track = self.find_track(&seed.title, &seed.artist).await;
                track.and_then(|track| track.apple_music_id)
            }
        };
        // A library song has no artist or similar artists to read.
        let Some(id) = id.filter(|id| is_numeric(id)) else {
            return Ok(Vec::new());
        };
        let path = format!("catalog/{storefront}/songs/{id}?include=artists");
        let song = self.apple(&session, &path).await?;
        let Some(artist) = song.and_then(|json| api::parse_artist_id(&json)) else {
            return Ok(Vec::new());
        };
        let path = format!(
            "catalog/{storefront}/artists/{artist}/view/similar-artists?limit={}",
            SIMILAR_ARTISTS * 2
        );
        let similar = self.apple(&session, &path).await?;
        let mut artists = similar.map_or_else(Vec::new, |json| api::parse_resource_ids(&json));
        let mut random = XorShift64Star::new(random_seed());
        shuffle(&mut artists, &mut random);
        artists.truncate(SIMILAR_ARTISTS);
        // Its own artist's songs come after the others' in each round.
        artists.push(artist);

        let (session, storefront) = (&session, &storefront);
        let requests = artists.iter().map(|artist| async move {
            let path = format!(
                "catalog/{storefront}/artists/{artist}/view/top-songs?limit={SONGS_PER_ARTIST}"
            );
            self.apple(session, &path).await
        });
        let mut songs = Vec::new();
        for answer in at_once(usize::MAX, requests).await {
            let mut tracks = answer?.map_or_else(Vec::new, |json| api::parse_tracks(&json).tracks);
            shuffle(&mut tracks, &mut random);
            songs.push(tracks);
        }
        // One song from each similar artist in turn, with one more from the song's own artist, so
        // the queue drifts gently rather than staying on one artist.
        let own = songs.len() - 1;
        let mut picks: Vec<Track> = Vec::new();
        for round in 0..SONGS_PER_ARTIST {
            if picks.len() >= count + SPARE {
                break;
            }
            for (artist, tracks) in songs.iter().enumerate() {
                if artist != own || round == 0 {
                    picks.extend(tracks.get(round).cloned());
                }
            }
        }
        picks.retain(|track| track.apple_music_id.as_deref() != Some(id.as_str()));
        Ok(picks)
    }
}
