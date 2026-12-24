//! What the online lyrics services are asked, and what their answers hold: Unison
//! (<https://docs.betterlyrics.org/unison>), lrcmux (<https://api.lrcmux.dev>) and LRCLIB
//! (<https://lrclib.net>).

use serde::{Deserialize, Serialize};

use super::{format, needs_spacing, parse_lrc, parse_lyricsfile, parse_ttml, runs_together};
use super::{Credit, LyricLine, LyricWord};
use crate::error::CoreResult;
use crate::streaming::node::{parse, Node};
use crate::text::{encode_component, filled, is_blank, same_ignoring_case};

#[derive(Debug, Clone, Copy, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Service {
    Unison,
    Lrcmux,
    Lrclib,
}

/// Lyrics a service has.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Found {
    pub lines: Vec<LyricLine>,
    /// The lines as LRC, which files and other players can hold; empty for Unison, whose lyrics
    /// are not for copying into files.
    pub synced_text: String,
    pub credit: Credit,
}

fn url(place: &str, parameters: &[(&str, &str)]) -> String {
    let mut url = place.to_owned();
    let mut before = '?';
    for (name, value) in parameters {
        if !is_blank(value) {
            url.push(before);
            url.push_str(name);
            url.push('=');
            url.push_str(&encode_component(value));
            before = '&';
        }
    }
    url
}

/// The length as the services take it. It picks the closest match, and is left out when it is not
/// known.
fn length(seconds: u32) -> String {
    if (1..=3_600).contains(&seconds) {
        seconds.to_string()
    } else {
        String::new()
    }
}

pub(crate) fn unison_url(title: &str, artist: &str, album: &str) -> String {
    url(
        "https://unison.betterlyrics.org/lyrics",
        &[("song", title), ("artist", artist), ("album", album)],
    )
}

pub(crate) fn lrcmux_url(title: &str, artist: &str, album: &str, seconds: u32) -> String {
    url(
        "https://api.lrcmux.dev/get",
        &[
            ("title", title),
            ("artist", artist),
            ("album", album),
            ("duration", &length(seconds)),
            ("format", "json"),
        ],
    )
}

pub(crate) fn lrclib_url(title: &str, artist: &str, album: &str, seconds: u32) -> String {
    url(
        "https://lrclib.net/api/get",
        &[
            ("track_name", title),
            ("artist_name", artist),
            ("album_name", album),
            ("duration", &length(seconds)),
        ],
    )
}

/// What Unison answered, before its words are told apart.
#[derive(Debug)]
pub(crate) struct UnisonAnswer {
    lyrics: String,
    is_ttml: bool,
    credit: Credit,
}

impl UnisonAnswer {
    pub fn read(body: &[u8]) -> CoreResult<Option<Self>> {
        let root = parse(body)?;
        let root = Node::of(&root);
        let data = root.object("data");
        let Some(lyrics) = data.filled("lyrics").filter(|_| root.is_true("success")) else {
            return Ok(None);
        };
        let is_ttml = match data.text("format") {
            "ttml" => true,
            "lrc" => false,
            _ => return Ok(None),
        };
        let submitter = data.object("submitter");
        Ok(Some(Self {
            lyrics: lyrics.to_owned(),
            is_ttml,
            credit: Credit {
                source: "Unison",
                submitter: submitter.text("displayName").to_owned(),
                submitter_key_id: submitter.text("keyId").to_owned(),
                video_id: data.text("videoId").to_owned(),
                ..Credit::default()
            },
        }))
    }

    /// Whether plain lyrics with spaces are needed to tell its words apart.
    pub fn needs_spacing(&self) -> bool {
        self.is_ttml && needs_spacing(&self.lyrics)
    }

    /// The lyrics; `None` when they cannot be read, or their words still run together, so that the
    /// next service is used instead.
    pub fn finish(self, plain: &str) -> Option<Found> {
        let lines = if self.is_ttml {
            let spaced: Vec<&str> = plain.lines().collect();
            parse_ttml(&self.lyrics, &spaced)
        } else {
            parse_lrc(&self.lyrics)
        };
        let is_usable = !lines.is_empty() && !(self.is_ttml && runs_together(&lines));
        is_usable.then_some(Found {
            lines,
            synced_text: String::new(),
            credit: self.credit,
        })
    }
}

pub(crate) fn read_lrcmux(body: &[u8]) -> CoreResult<Option<Found>> {
    let root = parse(body)?;
    let root = Node::of(&root);
    let meta = root.object("meta");
    if meta.is_true("instrumental") || same_ignoring_case(meta.text("level"), "none") {
        return Ok(None);
    }
    let start = |node: Node<'_>| node.number("start").map(|ms| (ms as i64).max(0));
    let mut lines: Vec<LyricLine> = root
        .list("lines")
        .filter_map(|line| {
            Some(LyricLine {
                time_ms: start(line)?,
                text: line.filled("text")?.to_owned(),
                has_timestamp: true,
                words: line
                    .list("words")
                    .filter(|word| !word.text("text").is_empty())
                    .filter_map(|word| {
                        Some(LyricWord {
                            time_ms: start(word)?,
                            text: word.text("text").to_owned(),
                        })
                    })
                    .collect(),
            })
        })
        .collect();
    lines.sort_by_key(|line| line.time_ms);
    let source = meta.object("source");
    Ok((!lines.is_empty()).then(|| Found {
        synced_text: format(&lines),
        lines,
        credit: Credit {
            source: "lrcmux",
            source_name: source.text("name").to_owned(),
            source_url: source.text("url").to_owned(),
            ..Credit::default()
        },
    }))
}

pub(crate) fn read_lrclib(body: &[u8]) -> CoreResult<Option<Found>> {
    let root = parse(body)?;
    let root = Node::of(&root);
    if root.is_true("instrumental") {
        return Ok(None);
    }
    let synced = root.text("syncedLyrics");
    let mut lines = Vec::new();
    if root.is_true("hasWordSync") {
        lines = parse_lyricsfile(root.text("lyricsfile"));
        if lines.iter().all(|line| line.words.is_empty()) {
            lines.clear();
        }
    }
    if lines.is_empty() {
        lines = parse_lrc(synced);
    }
    Ok((!lines.is_empty()).then(|| Found {
        lines,
        synced_text: filled(synced).unwrap_or_default().to_owned(),
        credit: Credit {
            source: "LRCLIB",
            source_url: "https://lrclib.net".to_owned(),
            ..Credit::default()
        },
    }))
}

/// LRCLIB's lyrics without times, which keep the spaces between words.
pub(crate) fn read_lrclib_plain(body: &[u8]) -> CoreResult<String> {
    let root = parse(body)?;
    Ok(Node::of(&root).text("plainLyrics").to_owned())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn what_is_not_known_is_not_asked_with() {
        assert_eq!(
            lrclib_url("A & B", "Me", " ", 0),
            "https://lrclib.net/api/get?track_name=A%20%26%20B&artist_name=Me"
        );
        assert!(lrcmux_url("A", "B", "C", 200).ends_with("&album=C&duration=200&format=json"));
        assert!(!lrcmux_url("A", "B", "C", 9_000).contains("duration"));
    }

    #[test]
    fn lrcmux_lines_and_words_are_read() {
        let body = br#"{"meta":{"level":"word","source":{"name":"NetEase","url":"u"}},"lines":[
            {"start":2000,"text":"Two"},{"start":-5,"text":"One two","words":[{"start":0,"text":"One "},{"text":"x"},{"start":50,"text":"two"}]},
            {"start":3,"text":" "},{"text":"no time"}]}"#;
        let found = read_lrcmux(body).expect("json").expect("lyrics");
        assert_eq!(found.lines.len(), 2);
        assert_eq!(found.lines[0].words.len(), 2);
        assert_eq!(found.synced_text, "[00:00.00]One two\n[00:02.00]Two");
        assert_eq!(found.credit.source_name, "NetEase");
        for none in [
            &br#"{"meta":{"instrumental":true},"lines":[{"start":1,"text":"a"}]}"#[..],
            br#"{"meta":{"level":"None"},"lines":[{"start":1,"text":"a"}]}"#,
            b"{}",
        ] {
            assert_eq!(read_lrcmux(none).expect("json"), None);
        }
        assert!(read_lrcmux(b"<html>").is_err());
    }

    #[test]
    fn lrclib_prefers_the_words() {
        let body = serde_json::json!({
            "syncedLyrics": "[00:01.00]One two", "hasWordSync": true, "plainLyrics": "One two",
            "lyricsfile": "lines:\n- text: One two\n  start_ms: 1000\n  words:\n    - text: 'One '\n      start_ms: 1000\n"
        })
        .to_string();
        let found = read_lrclib(body.as_bytes()).expect("json").expect("lyrics");
        assert_eq!(found.lines[0].words[0].text, "One ");
        assert_eq!(found.synced_text, "[00:01.00]One two");
        assert_eq!(read_lrclib_plain(body.as_bytes()).expect("json"), "One two");

        let lines = br#"{"syncedLyrics":"[00:01.00]One","hasWordSync":true,"lyricsfile":"lines:"}"#;
        let found = read_lrclib(lines).expect("json").expect("lyrics");
        assert!(found.lines[0].words.is_empty());
        let instrumental = br#"{"syncedLyrics":"[00:01.00]One","instrumental":true}"#;
        assert_eq!(read_lrclib(instrumental).expect("json"), None);
        assert_eq!(read_lrclib(b"{\"syncedLyrics\":null}").expect("json"), None);
    }
}
