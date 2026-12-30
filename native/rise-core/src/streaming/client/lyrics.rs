//! Lyrics and song credits from the services that have them for anybody, signed in or not.

use std::collections::HashMap;
use std::sync::Mutex;
use std::time::Instant;

use serde::Deserialize;

use super::net::Request;
use super::Client;
use crate::error::CoreResult;
use crate::lyrics::credits::{Credits, People, Section};
use crate::lyrics::musicbrainz::{self, Song};
use crate::lyrics::services::{self, Found, Service, UnisonAnswer};
use crate::lyrics::settings::Settings;
use crate::lyrics::{file, Sheet};
use crate::tasks::{first_with_answer, lock, Asked, Slots};
use crate::text::{case_key, is_blank};

/// These services ask to be told who is asking.
const USER_AGENT: &str =
    "RiseMediaPlayer/1.0 (https://github.com/raynedotstudio/Rise-Media-Player)";
const PATIENCE_MS: u64 = 8_000;
const MOST_BYTES: usize = 8 * 1024 * 1024;
const TRIES: u32 = 3;
/// How long to leave Unison, which answers 503 while it is still matching a song.
const UNISON_PAUSE_MS: u64 = 2_000;
/// MusicBrainz asks for no more than one request a second.
const MUSIC_BRAINZ_PACE_MS: u64 = 1_100;
/// The same song is there many times, once for each edition, and often only one of them has credits.
const MOST_RECORDINGS: usize = 3;

/// The song whose lyrics or credits are wanted.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct LyricsQuestion {
    /// The song's file, or where it is streamed from.
    pub path: String,
    pub title: String,
    pub artist: String,
    pub album: String,
    /// The song's length. 0 when it is not known, and then it is read from the file.
    pub seconds: u32,
}

impl LyricsQuestion {
    fn is_answerable(&self) -> bool {
        !is_blank(&self.title) && !is_blank(&self.artist)
    }

    fn with_length(mut self) -> Self {
        if self.seconds == 0 {
            self.seconds = file::seconds(&self.path);
        }
        self
    }
}

/// The credits found this session, and the pace of asking for more.
#[derive(Debug)]
pub(super) struct KnownCredits {
    songs: Mutex<HashMap<String, Credits>>,
    turn: Slots,
    last_asked: Mutex<Option<Instant>>,
}

impl Default for KnownCredits {
    fn default() -> Self {
        Self {
            songs: Mutex::default(),
            turn: Slots::new(1),
            last_asked: Mutex::default(),
        }
    }
}

fn request(url: String) -> Request {
    let mut request = Request::get(url)
        .header("User-Agent", USER_AGENT)
        .at_most(MOST_BYTES);
    request.timeout_ms = Some(PATIENCE_MS);
    request.is_extra = true;
    request
}

impl Client {
    /// A song's lyrics from the best of these services that has them. All are asked at the same
    /// time, so that nobody waits for one after another.
    pub async fn online_lyrics(&self, song: LyricsQuestion, services: &[Service]) -> Option<Sheet> {
        let song = &song.with_length();
        // Word by word, by people who listened, comes first.
        let order = [Service::Unison, Service::Lrcmux, Service::Lrclib];
        let asked = order.into_iter().filter(|s| services.contains(s));
        let work = asked
            .map(|service| Box::pin(self.lyrics_from(service, song)) as Asked<'_, Option<Found>>);
        let found = first_with_answer(work.collect()).await?;
        let mut sheet = Sheet::of(&found.lines);
        sheet.credit = found.credit;
        sheet.synced_text = found.synced_text;
        Some(sheet)
    }

    /// A song's lyrics from the services the listener wants asked. Those with times are also written
    /// into its file, if that is wanted, which nobody waits for.
    pub async fn find_lyrics(&self, song: LyricsQuestion, settings: Settings) -> Option<Sheet> {
        let path = song.path.clone();
        let sheet = self.online_lyrics(song, &settings.services()).await?;
        if settings.embed && !sheet.synced_text.is_empty() {
            let lrc = sheet.synced_text.clone();
            // They are shown all the same when the file cannot be written.
            std::thread::spawn(move || file::embed(&path, &lrc));
        }
        Some(sheet)
    }

    /// The lyrics one service has.
    pub async fn lyrics_from(&self, service: Service, song: &LyricsQuestion) -> Option<Found> {
        if !song.is_answerable() {
            return None;
        }
        let LyricsQuestion {
            title,
            artist,
            album,
            seconds,
            ..
        } = song;
        match service {
            Service::Unison => self.unison(song).await,
            Service::Lrcmux => {
                let url = services::lrcmux_url(title, artist, album, *seconds);
                let body = self.net.public(request(url)).await?;
                self.readable("lrcmux", services::read_lrcmux(&body))?
            }
            Service::Lrclib => {
                let body = self.lrclib(song).await?;
                self.readable("LRCLIB", services::read_lrclib(&body))?
            }
        }
    }

    async fn lrclib(&self, song: &LyricsQuestion) -> Option<Vec<u8>> {
        let url = services::lrclib_url(&song.title, &song.artist, &song.album, song.seconds);
        self.net.public(request(url)).await
    }

    async fn unison(&self, song: &LyricsQuestion) -> Option<Found> {
        let url = services::unison_url(&song.title, &song.artist, &song.album);
        let request = request(url);
        let mut tries = 0;
        let body = loop {
            tries += 1;
            let response = self.net.send(&request).await;
            match response.status {
                _ if response.is_ok() => break response.body,
                503 if tries < TRIES => self.net.pause(UNISON_PAUSE_MS).await,
                _ => return None,
            }
        };
        let answer = self.readable("Unison", UnisonAnswer::read(&body))??;
        let mut plain = String::new();
        if answer.needs_spacing() {
            if let Some(body) = self.lrclib(song).await {
                plain = self
                    .readable("LRCLIB", services::read_lrclib_plain(&body))
                    .unwrap_or_default();
            }
        }
        answer.finish(&plain)
    }

    /// Who made a song: by its file's tags, and by MusicBrainz when `online` is set.
    pub async fn song_credits(&self, song: LyricsQuestion, online: bool) -> People {
        let (mut credits, seconds) = file::credits(&song.path);
        if online && song.is_answerable() {
            credits = credits.with(self.music_brainz_credits(song, seconds).await);
        }
        credits.people()
    }

    async fn music_brainz_credits(&self, song: LyricsQuestion, seconds: u32) -> Credits {
        let key = case_key(&format!("{}\n{}", song.title, song.artist));
        if let Some(known) = lock(&self.song_credits.songs).get(&key) {
            return known.clone();
        }
        let song = Song {
            title: song.title,
            artist: song.artist,
            album: song.album,
            seconds: if song.seconds > 0 {
                song.seconds
            } else {
                seconds
            },
        };
        let found = self.look_up_credits(&song).await.unwrap_or_default();
        if !found.is_empty() {
            lock(&self.song_credits.songs).insert(key, found.clone());
        }
        found
    }

    async fn look_up_credits(&self, song: &Song) -> Option<Credits> {
        let search = self.music_brainz(musicbrainz::search_url(song)).await?;
        let recordings = musicbrainz::pick_recordings(&search, song);
        let mut best = Credits::default();
        let recordings = self.readable("MusicBrainz", recordings)?;
        for id in recordings.iter().take(MOST_RECORDINGS) {
            let Some(body) = self.music_brainz(musicbrainz::recording_url(id)).await else {
                continue;
            };
            let credits = self.readable("MusicBrainz", musicbrainz::read_recording(&body));
            let Some(credits) = credits else { continue };
            let has_writers = credits.has(Section::Writers);
            if best.is_empty() || has_writers {
                best = credits;
            }
            if has_writers {
                break;
            }
        }
        Some(best)
    }

    /// One request at a time, spaced out. The server answers 503 when it is busy, which passes.
    async fn music_brainz(&self, url: String) -> Option<Vec<u8>> {
        let _turn = self.song_credits.turn.take().await;
        let request = request(url);
        for attempt in 1..=TRIES {
            let last = *lock(&self.song_credits.last_asked);
            let since = last.map_or(u64::MAX, |last| last.elapsed().as_millis() as u64);
            let wait = (MUSIC_BRAINZ_PACE_MS * u64::from(attempt)).saturating_sub(since);
            if wait > 0 {
                self.net.pause(wait).await;
            }
            *lock(&self.song_credits.last_asked) = Some(Instant::now());
            let response = self.net.send(&request).await;
            match response.status {
                _ if response.is_ok() => return Some(response.body),
                429 | 503 => {}
                _ => return None,
            }
        }
        None
    }

    /// What was read; an answer that makes no sense counts as none, so that the next service is
    /// still used.
    pub(super) fn readable<T>(&self, service: &str, read: CoreResult<T>) -> Option<T> {
        read.map_err(|error| self.net.log(format!("{service}: {error}")))
            .ok()
    }
}

#[cfg(test)]
mod tests {
    use super::super::tests::{run, Stage};
    use super::*;
    use serde_json::json;
    use std::sync::Arc;

    const ALL: [Service; 3] = [Service::Lrclib, Service::Lrcmux, Service::Unison];

    fn song() -> LyricsQuestion {
        LyricsQuestion {
            title: "Song".into(),
            artist: "Band".into(),
            ..LyricsQuestion::default()
        }
    }

    fn unison(line: &str) -> String {
        let ttml =
            format!("<tt xmlns=\"http://www.w3.org/ns/ttml\"><p begin=\"1\">{line}</p></tt>");
        json!({ "success": true, "data": { "format": "ttml", "lyrics": ttml, "videoId": "v",
            "submitter": { "displayName": "Someone", "keyId": "k" } } })
        .to_string()
    }

    #[test]
    fn the_best_service_that_has_lyrics_is_used() {
        let stage = Stage::new();
        stage.reply("lrclib", 200, r#"{"syncedLyrics":"[00:01.00]From LRCLIB"}"#);
        let sheet = run!(stage, |c| c.online_lyrics(song(), &ALL)).expect("lyrics");
        assert_eq!(
            (&*sheet.text, sheet.credit.source),
            ("From LRCLIB", "LRCLIB")
        );
        assert_eq!(sheet.synced_text, "[00:01.00]From LRCLIB");

        // An answer that makes no sense is passed over.
        stage.reply("lrcmux", 200, "<html>");
        let sheet = run!(stage, |c| c.online_lyrics(song(), &ALL)).expect("lyrics");
        assert_eq!(sheet.credit.source, "LRCLIB");
        assert!(stage.log().contains("lrcmux"));

        stage.reply(
            "lrcmux",
            200,
            r#"{"lines":[{"start":1000,"text":"From lrcmux"}]}"#,
        );
        stage.reply(
            "unison",
            200,
            unison("<span begin=\"1\">From</span> <span begin=\"2\">Unison</span>"),
        );
        let sheet = run!(stage, |c| c.online_lyrics(song(), &ALL)).expect("lyrics");
        assert_eq!(sheet.text, "From Unison");
        assert_eq!(sheet.credit.submitter, "Someone");
        assert!(sheet.synced_text.is_empty());

        let only = [Service::Lrcmux];
        let sheet = run!(stage, |c| c.online_lyrics(song(), &only)).expect("lyrics");
        assert_eq!(sheet.text, "From lrcmux");
        assert_eq!(run!(stage, |c| c.online_lyrics(song(), &[])), None);
    }

    #[test]
    fn nothing_is_asked_without_a_title_and_an_artist() {
        let stage = Stage::new();
        let nameless = LyricsQuestion {
            artist: " ".into(),
            ..song()
        };
        assert_eq!(run!(stage, |c| c.online_lyrics(nameless, &ALL)), None);
        assert_eq!(stage.asked("http"), 0);
    }

    #[test]
    fn unison_is_given_time_and_the_spaces_it_lacks() {
        let stage = Stage::new();
        stage.reply("unison", 503, "");
        assert_eq!(
            run!(stage, |c| c.online_lyrics(song(), &[Service::Unison])),
            None
        );
        assert_eq!(stage.asked("unison"), 3);

        let joined =
            "<span begin=\"1\">so</span><span begin=\"2\">far</span><span begin=\"3\">off</span>";
        stage.reply("unison", 200, unison(joined));
        assert_eq!(
            run!(stage, |c| c.online_lyrics(song(), &[Service::Unison])),
            None
        );
        stage.reply("lrclib", 200, r#"{"plainLyrics":"So far off\nLater"}"#);
        let sheet = run!(stage, |c| c.online_lyrics(song(), &[Service::Unison])).expect("lyrics");
        assert_eq!(sheet.text, "So far off");
        assert!(sheet.rows[0].words.iter().all(|word| word.ends_word));
    }

    #[test]
    fn credits_are_looked_for_until_somebody_wrote_the_song() {
        let stage = Stage::new();
        let recordings: Vec<_> = (0..5)
            .map(|id| json!({ "id": format!("id{id}"), "title": "Song", "score": 100 - id }))
            .collect();
        stage.reply("recording?query", 200, json!({ "recordings": recordings }));
        stage.reply(
            "/id0",
            200,
            json!({ "artist-credit": [{ "name": "Band" }] }),
        );
        stage.reply(
            "/id1",
            200,
            json!({ "relations": [{ "type": "writer", "artist": { "name": "Ann" } }] }),
        );
        let people = run!(stage, |c| c.song_credits(song(), true));
        assert_eq!(people.writers[0].name, "Ann");
        assert!(people.from_music_brainz);
        assert_eq!(stage.asked("/id2"), 0);

        // It is remembered.
        assert_eq!(run!(stage, |c| c.song_credits(song(), true)), people);
        assert_eq!(stage.asked("musicbrainz"), 3);
        assert_eq!(
            run!(stage, |c| c.song_credits(song(), false)),
            People::default()
        );
    }

    #[test]
    fn a_busy_music_brainz_is_tried_again() {
        let stage = Stage::new();
        stage.reply("musicbrainz", 503, "");
        assert_eq!(
            run!(stage, |c| c.song_credits(song(), true)),
            People::default()
        );
        assert_eq!(stage.asked("musicbrainz"), 3);
    }
}
