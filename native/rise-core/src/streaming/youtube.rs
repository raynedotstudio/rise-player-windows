//! YouTube's addresses, and reading what yt-dlp and YouTube say about a video.

use serde_json::Value;
use url::Url;

use super::matching::{
    album_match_key, is_same_album, normalize_youtube_track, score_youtube_candidate,
};
use super::model::Track;
use crate::text::encode_component;

/// Something yt-dlp listed: a search hit, or a song of an album. Lengths are milliseconds, and 0
/// when not known.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub(crate) struct Entry {
    pub id: Option<String>,
    pub title: Option<String>,
    pub url: String,
    /// The list it is on, which for an album is "Album - " and its name.
    pub playlist: Option<String>,
    pub duration: i64,
    pub channel: String,
}

/// An official album on YouTube Music.
#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct Album {
    pub name: String,
    pub songs: Vec<Entry>,
}

/// What a video is called and who by, as far as its page tells.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub(crate) struct VideoInfo {
    pub title: String,
    pub artist: String,
    pub album: String,
    pub picture: Option<String>,
}

/// The search page whose results are music uploads, not general videos.
pub(crate) fn music_search_url(query: &str) -> String {
    format!(
        "https://music.youtube.com/search?q={}",
        encode_component(query)
    )
}

/// The page that plays an upload as a song.
pub(crate) fn song_url(id: &str) -> String {
    format!("https://music.youtube.com/watch?v={id}")
}

/// The page that plays an upload as video.
pub(crate) fn video_url(id: &str) -> String {
    format!("https://www.youtube.com/watch?v={id}")
}

pub(crate) fn is_youtube(url: &str) -> bool {
    Url::parse(url).is_ok_and(|url| {
        url.host_str()
            .is_some_and(|host| host == "youtu.be" || host.ends_with("youtube.com"))
    })
}

/// The description of a video YouTube gives to pages that embed it.
pub(crate) fn embed_url(url: &str) -> String {
    format!(
        "https://www.youtube.com/oembed?url={}&format=json",
        encode_component(url)
    )
}

pub(crate) fn parse_embed(json: &[u8]) -> Option<VideoInfo> {
    let root: Value = serde_json::from_slice(json).ok()?;
    let text = |name: &str| root.get(name).and_then(Value::as_str);
    let (title, artist) = normalize_youtube_track(
        text("title").unwrap_or(""),
        text("author_name").unwrap_or(""),
    );
    (!title.is_empty()).then(|| VideoInfo {
        title,
        artist,
        album: String::new(),
        picture: text("thumbnail_url").map(str::to_owned),
    })
}

/// Reads yt-dlp's list, one JSON object to a line.
pub(crate) fn parse_entries(output: &str) -> Vec<Entry> {
    output
        .lines()
        .filter_map(|line| serde_json::from_str::<Value>(line.trim()).ok())
        .map(|entry| {
            let text = |name: &str| entry.get(name).and_then(Value::as_str).map(str::to_owned);
            Entry {
                id: text("id"),
                title: text("title"),
                url: text("url").unwrap_or_default(),
                playlist: text("playlist_title"),
                // A live stream or premiere has none.
                duration: entry
                    .get("duration")
                    .and_then(Value::as_f64)
                    .map_or(0, |seconds| (seconds * 1000.0) as i64),
                channel: text("channel")
                    .or_else(|| text("uploader"))
                    .unwrap_or_default(),
            }
        })
        .collect()
}

/// The hits that are videos: channels and playlists have longer ids.
pub(crate) fn videos(entries: Vec<Entry>) -> Vec<Entry> {
    entries
        .into_iter()
        .filter(|entry| entry.title.is_some() && entry.id.as_ref().is_some_and(|id| id.len() == 11))
        .collect()
}

/// The hit that is most likely the studio recording of a song.
pub(crate) fn pick_song(track: &Track, hits: &[Entry]) -> Option<String> {
    let mut best = None;
    let mut best_score = i32::MIN;
    for hit in hits {
        let title = hit.title.as_deref().unwrap_or("");
        let score = score_youtube_candidate(&track.title, track.duration, title, hit.duration);
        if score > best_score {
            best_score = score;
            best.clone_from(&hit.id);
        }
    }
    best
}

/// Reads a list as an album; `None` when it is some other list.
pub(crate) fn album_of(entries: Vec<Entry>) -> Option<Album> {
    let name = entries
        .iter()
        .find_map(|entry| entry.playlist.as_deref())?
        .strip_prefix("Album - ")?
        .to_owned();
    let songs = entries
        .into_iter()
        .filter(|entry| entry.id.is_some() && entry.title.is_some())
        .collect();
    Some(Album { name, songs })
}

/// The upload of a song on one of these albums.
pub(crate) fn find_on_albums(track: &Track, albums: &[Album]) -> Option<String> {
    let wanted = album_match_key(&track.title);
    albums
        .iter()
        .filter(|album| is_same_album(&track.album, &album.name))
        .flat_map(|album| &album.songs)
        .find(|song| {
            song.title
                .as_deref()
                .is_some_and(|title| album_match_key(title) == wanted)
        })
        .and_then(|song| song.id.clone())
}

/// yt-dlp prints this text for something it does not know.
fn known(value: &str) -> &str {
    match value {
        "NA" | "None" => "",
        _ => value,
    }
}

/// What to have yt-dlp print of a video, for [`parse_details`].
pub(crate) const DETAILS: &str = "%(title)s\t%(artist,uploader,channel)s\t%(album)s\t%(thumbnail)s";

pub(crate) fn parse_details(output: &str) -> Option<VideoInfo> {
    let line = output
        .lines()
        .map(str::trim)
        .find(|line| !line.is_empty())?;
    let mut parts = line.splitn(4, '\t');
    let mut next = || parts.next();
    let (title, artist, album, picture) = (next()?, next()?, next()?, next()?);
    (!title.trim().is_empty()).then(|| VideoInfo {
        title: title.to_owned(),
        artist: known(artist).to_owned(),
        album: known(album).to_owned(),
        picture: Some(known(picture).to_owned()).filter(|url| !url.is_empty()),
    })
}

/// What to have yt-dlp print of a video, for [`parse_stream`].
pub(crate) const STREAM: &str = "%(url)s\t%(http_headers.User-Agent|)s";

/// The address of a video's sound, and the browser name it was signed for.
pub(crate) fn parse_stream(output: &str) -> Option<(String, Option<String>)> {
    let line = output
        .lines()
        .map(str::trim)
        .find(|line| !line.is_empty())?;
    let (url, agent) = line.split_once('\t').unwrap_or((line, ""));
    Url::parse(url).ok()?;
    let agent = known(agent.trim());
    Some((
        url.to_owned(),
        (!agent.is_empty()).then(|| agent.to_owned()),
    ))
}

#[cfg(test)]
mod tests {
    use super::*;

    const SEARCH: &str = concat!(
        r#"{"id":"AAAAAAAAAAA","title":"Song (Live)","duration":200,"channel":"Band"}"#,
        "\n",
        r#"{"id":"BBBBBBBBBBB","title":"Song","duration":201.5,"uploader":"Band"}"#,
        "\nnot json\n",
        r#"{"id":"UCxxxxxxxxxxxxxxxxxxxxxx","title":"Song","duration":null,"url":"https://x"}"#
    );

    fn track() -> Track {
        Track {
            title: "Song".into(),
            artist: "Band".into(),
            album: "Record (Deluxe)".into(),
            duration: 200_000,
            ..Track::default()
        }
    }

    #[test]
    fn the_studio_recording_is_picked_among_the_hits() {
        let entries = parse_entries(SEARCH);
        assert_eq!(entries.len(), 3);
        assert_eq!(entries[1].duration, 201_500);
        assert_eq!(entries[1].channel, "Band");
        let hits = videos(entries);
        assert_eq!(hits.len(), 2);
        assert_eq!(pick_song(&track(), &hits).as_deref(), Some("BBBBBBBBBBB"));
        assert_eq!(pick_song(&track(), &hits[..1]), None);
    }

    #[test]
    fn a_song_is_found_on_its_album() {
        let list = r#"{"id":"CCCCCCCCCCC","title":"SONG!","playlist_title":"Album - Record"}"#;
        let album = album_of(parse_entries(list)).expect("an album");
        assert_eq!(album.name, "Record");
        assert_eq!(
            find_on_albums(&track(), &[album]).as_deref(),
            Some("CCCCCCCCCCC")
        );
        let other = r#"{"id":"CCCCCCCCCCC","title":"Song","playlist_title":"My mix"}"#;
        assert_eq!(album_of(parse_entries(other)), None);
    }

    #[test]
    fn what_yt_dlp_prints_is_read() {
        assert_eq!(
            parse_stream("https://a.googlevideo.com/x?expire=1\tAgent 1\n"),
            Some((
                "https://a.googlevideo.com/x?expire=1".into(),
                Some("Agent 1".into())
            ))
        );
        assert_eq!(
            parse_stream("https://a/x\tNA").map(|(_, agent)| agent),
            Some(None)
        );
        assert_eq!(parse_stream("NA\t"), None);
        let details = parse_details("Song\tBand\tNA\thttps://p\n").expect("details");
        assert_eq!(
            (details.artist.as_str(), details.album.as_str()),
            ("Band", "")
        );
        assert_eq!(parse_details("Song\tBand"), None);
    }

    #[test]
    fn an_embed_names_the_song_and_artist() {
        let info = parse_embed(
            br#"{"title":"Daft Punk - One More Time (Official Video)","author_name":"Daft Punk"}"#,
        );
        let info = info.expect("info");
        assert_eq!(
            (info.title.as_str(), info.artist.as_str()),
            ("One More Time", "Daft Punk")
        );
        assert_eq!(parse_embed(b"{}"), None);
        assert!(is_youtube("https://youtu.be/x") && !is_youtube("https://example.com"));
    }
}
