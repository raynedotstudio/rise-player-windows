//! Picks the official upload of a music video among YouTube search hits. It is stricter than a song
//! match about what it accepts (a lyric video, a live take or a cover is the wrong video) and
//! looser about length, since an upload often runs a little longer than the service's own cut.

use std::collections::HashSet;
use std::sync::LazyLock;

use regex::Regex;
use serde::Deserialize;

use super::albums::artist_names;
use crate::text::{pattern, words};

// What counts towards a hit being the official video. No single sign is enough: an upload on the
// artist's own channel needs the video wording or the right length as well; one from anywhere else
// needs both.
const OFFICIAL_WORDING: i32 = 30;
const VIDEO_WORDING: i32 = 15;
const ARTIST_CHANNEL: i32 = 30;
const ARTIST_IN_TITLE: i32 = 15;
const CLOSE_LENGTH: i32 = 30;
const NEAR_LENGTH: i32 = 10;
const CONFIDENT: i32 = 60;

const CLOSE_LENGTH_MS: i64 = 20_000;
const NEAR_LENGTH_MS: i64 = 60_000;

/// A hit titled with one of these is another kind of upload, unless the video wanted is titled that
/// way too.
const OTHER_UPLOADS: &[&str] = &[
    "lyric",
    "lyrics",
    "audio",
    "live",
    "cover",
    "karaoke",
    "instrumental",
    "reaction",
    "remix",
    "teaser",
    "trailer",
    "shorts",
    "visualizer",
    "visualiser",
    "acoustic",
    "rehearsal",
    "concert",
    "parody",
    "tutorial",
    "slowed",
    "sped",
    "nightcore",
    "fanmade",
    "choreography",
    "practice",
    "behind",
    "making",
    "loop",
    "hour",
];

/// What an artist's official channel adds to the artist's name: "TaylorSwiftVEVO", "Queen Official".
const CHANNEL_SUFFIXES: &[&str] = &["vevo", "official", "music", "tv", "band"];
const CHANNEL_PREFIXES: &[&str] = &["official", "the"];

/// A YouTube search hit. `channel` is empty when the search did not say.
#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Candidate {
    pub title: String,
    pub duration: i64,
    pub channel: String,
}

/// The search that finds a video's official upload.
pub fn search_query(title: &str, artist: &str) -> String {
    format!("{} {} official video", artist.trim(), song_title(title))
        .trim_start()
        .to_owned()
}

/// The place of the hit that is confidently the official video: better no match, and the service's
/// preview clip, than the wrong video. `duration` is the video's length on its service, or 0.
/// Among equally good hits the search's own order decides.
pub fn pick_best(
    candidates: &[Candidate],
    title: &str,
    artist: &str,
    duration: i64,
) -> Option<usize> {
    let wanted = Wanted {
        title: words(&song_title(title), &[]),
        // "Live Forever" and "Audioslave" are never a reason to turn a hit down.
        own_words: words(title, &[])
            .into_iter()
            .chain(words(artist, &[]))
            .collect(),
        // A credit such as "A & B" is matched whole and by each artist in it.
        artists: artist_names(artist)
            .into_iter()
            .chain([artist])
            .map(|name| words(name, &[]))
            .filter(|name| !name.is_empty())
            .collect(),
        duration,
    };
    if wanted.title.is_empty() {
        return None;
    }
    let mut best = None;
    let mut best_score = CONFIDENT - 1;
    for (index, candidate) in candidates.iter().enumerate() {
        if let Some(score) = wanted.score(candidate).filter(|score| *score > best_score) {
            best_score = score;
            best = Some(index);
        }
    }
    best
}

struct Wanted {
    title: Vec<String>,
    own_words: HashSet<String>,
    artists: Vec<Vec<String>>,
    duration: i64,
}

impl Wanted {
    fn score(&self, candidate: &Candidate) -> Option<i32> {
        let title = words(&candidate.title, &[]);
        let has = |word: &str| title.iter().any(|own| own == word);
        if !contains_phrase(&title, &self.title)
            || title.iter().any(|word| {
                OTHER_UPLOADS.contains(&word.as_str()) && !self.own_words.contains(word)
            })
        {
            return None;
        }

        // Another artist's song of the same name is the commonest wrong hit, so the artist must
        // show somewhere.
        let channel = words(&candidate.channel, &[]).concat();
        let on_artist_channel = self
            .artists
            .iter()
            .any(|name| is_channel_of(&channel, &name.concat()));
        let names_artist = self
            .artists
            .iter()
            .any(|name| contains_phrase(&title, name));
        if !self.artists.is_empty() && !on_artist_channel && !names_artist {
            return None;
        }

        let mut score = 0;
        if on_artist_channel {
            score += ARTIST_CHANNEL;
        }
        if names_artist {
            score += ARTIST_IN_TITLE;
        }
        if self.duration > 0 && candidate.duration > 0 {
            // A clip of the video, or an hour-long loop of it, is not the video.
            if candidate.duration < self.duration / 2 || candidate.duration > self.duration * 2 {
                return None;
            }
            let difference = (candidate.duration - self.duration).abs();
            if difference <= CLOSE_LENGTH_MS {
                score += CLOSE_LENGTH;
            } else if difference <= NEAR_LENGTH_MS {
                score += NEAR_LENGTH;
            }
        }
        score += match (has("video") || has("mv"), has("official")) {
            (true, true) => OFFICIAL_WORDING,
            (true, false) | (false, true) => VIDEO_WORDING,
            (false, false) => 0,
        };
        Some(score)
    }
}

/// The song's name alone: "Song (feat. Someone) [Remastered]" gives "Song". A title that is all
/// brackets is kept whole.
fn song_title(title: &str) -> String {
    static BRACKETED: LazyLock<Regex> = LazyLock::new(|| pattern(r"\([^)]*\)|\[[^\]]*\]"));
    let bare = BRACKETED
        .replace_all(title, " ")
        .split_whitespace()
        .collect::<Vec<_>>()
        .join(" ");
    if bare.is_empty() {
        title.trim().to_owned()
    } else {
        bare
    }
}

fn contains_phrase(words: &[String], phrase: &[String]) -> bool {
    words
        .windows(phrase.len().max(1))
        .any(|window| window == phrase)
}

// Both names are letters and digits run together, so "TaylorSwiftVEVO" is "Taylor Swift" plus a
// known suffix.
fn is_channel_of(channel: &str, artist: &str) -> bool {
    !channel.is_empty()
        && (channel == artist
            || channel
                .strip_prefix(artist)
                .is_some_and(|rest| CHANNEL_SUFFIXES.contains(&rest))
            || channel
                .strip_suffix(artist)
                .is_some_and(|rest| CHANNEL_PREFIXES.contains(&rest)))
}
