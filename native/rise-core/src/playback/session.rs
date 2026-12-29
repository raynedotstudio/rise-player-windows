//! The rules a player applies around the queue: what happens when a track ends, which track to
//! preload, when a position is worth resuming, and how the recently played list changes.
//!
//! Everything here is a pure decision. Shells carry the decision out on their engine and keep
//! the stored data wherever their platform keeps settings.

use std::collections::HashMap;

use serde::{Deserialize, Serialize};

use super::{PlaybackQueue, RepeatMode};
use crate::library::{song_id, ArtistNames};
use crate::media::source;
use crate::streaming::apple::link::station_id_of;

/// What the player does when the current track finishes on its own.
#[repr(u8)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum TrackEndAction {
    /// Open the current track again from the start.
    ReplayCurrent = 0,
    /// Step to the next track and open it.
    Advance = 1,
    /// Leave the finished track loaded and stop.
    Stop = 2,
}

/// Decides what follows a finished track. Repeat-one replays; otherwise the queue moves on while
/// it can, and repeat-all replays a track that has nothing to move on to.
pub fn track_end_action(
    queue: &PlaybackQueue,
    repeat: RepeatMode,
    shuffling: bool,
) -> TrackEndAction {
    match repeat {
        RepeatMode::One => TrackEndAction::ReplayCurrent,
        _ if queue.can_step_next(repeat == RepeatMode::All, shuffling) => TrackEndAction::Advance,
        RepeatMode::All if !queue.is_empty() => TrackEndAction::ReplayCurrent,
        _ => TrackEndAction::Stop,
    }
}

/// Whether nothing follows the current track, so that Smart queue may add songs. A station never
/// runs out: it picks its own next song.
pub fn runs_out(queue: &PlaybackQueue, repeat: RepeatMode, shuffling: bool) -> bool {
    repeat == RepeatMode::Off
        && queue
            .current()
            .is_some_and(|path| station_id_of(path).is_none())
        && queue.next_index(false, shuffling).is_none()
}

/// The track worth preloading for a gapless change, or `None` when the next track is unknown or
/// the current one repeats.
pub fn preload_index(queue: &PlaybackQueue, repeat: RepeatMode, shuffling: bool) -> Option<usize> {
    if repeat == RepeatMode::One {
        return None;
    }
    queue.next_index(repeat == RepeatMode::All, shuffling)
}

/// Positions closer than this to the start are not worth resuming.
pub const RESUME_MIN_MS: i64 = 10_000;
/// Positions closer than this to the end count as finished.
pub const RESUME_END_MARGIN_MS: i64 = 30_000;
/// A stored position is only rewritten once playback has moved at least this far from it.
pub const RESUME_SAVE_STEP_MS: i64 = 5_000;

/// What to do with a file's stored resume position after a playback tick.
#[repr(u8)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ResumeUpdate {
    /// The stored value is close enough; write nothing.
    Keep = 0,
    /// Store the new position.
    Store = 1,
    /// Forget the file: playback is near the start or has reached the end.
    Clear = 2,
}

/// Decides how a playback tick changes a file's stored resume position. `previous` is the value
/// stored now, if any.
pub fn resume_update(position_ms: i64, duration_ms: i64, previous: Option<i64>) -> ResumeUpdate {
    if position_ms < RESUME_MIN_MS || position_ms > duration_ms - RESUME_END_MARGIN_MS {
        return if previous.is_some() {
            ResumeUpdate::Clear
        } else {
            ResumeUpdate::Keep
        };
    }
    match previous {
        Some(stored) if (stored - position_ms).abs() < RESUME_SAVE_STEP_MS => ResumeUpdate::Keep,
        _ => ResumeUpdate::Store,
    }
}

/// How a freshly opened file returns to where it was left.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ResumeStart {
    /// Start from the beginning.
    FromStart,
    /// Seek there as soon as the file reports itself seekable.
    Seek(i64),
    /// Offer the position to the user.
    Offer(i64),
}

/// Decides how a file starts. Streams and discs have no stable position, so they never resume.
pub fn resume_start(stored: Option<i64>, auto_resume: bool, resumable: bool) -> ResumeStart {
    match stored {
        Some(ms) if resumable && ms >= RESUME_MIN_MS => {
            if auto_resume {
                ResumeStart::Seek(ms)
            } else {
                ResumeStart::Offer(ms)
            }
        }
        _ => ResumeStart::FromStart,
    }
}

/// The most entries the recently played list can be asked to keep.
pub const RECENT_MAX_ITEMS: usize = 48;

/// One entry in the recently played list.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct RecentItem {
    pub path: String,
    pub title: String,
    #[serde(default)]
    pub artist: String,
    #[serde(default)]
    pub album: String,
    #[serde(default)]
    pub is_video: bool,
    /// Where the picture of something online is. A file has its own.
    #[serde(default)]
    pub artwork_url: Option<String>,
}

/// Something in the recently played list, as it is shown.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct RecentEntry {
    #[serde(flatten)]
    pub item: RecentItem,
    /// The paths of the same song in the other places it was played from.
    #[serde(skip_serializing_if = "Vec::is_empty")]
    pub elsewhere: Vec<String>,
}

/// The recently played list, newest first, stored as one line of tab-separated fields per entry.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct RecentList(Vec<RecentItem>);

impl RecentList {
    /// Reads the stored form. Lines that do not parse are dropped rather than failing the list.
    pub fn parse(raw: &str) -> Self {
        Self(
            raw.split('\n')
                .filter_map(parse_recent)
                .take(RECENT_MAX_ITEMS)
                .collect(),
        )
    }

    /// The stored form, or an empty string for an empty list.
    pub fn format(&self) -> String {
        self.0
            .iter()
            .map(format_recent)
            .collect::<Vec<_>>()
            .join("\n")
    }

    pub fn items(&self) -> &[RecentItem] {
        &self.0
    }

    /// The list with every song in it once, wherever it was played from, and the oldest entries past
    /// `most` left out.
    pub fn entries(&self, most: usize) -> Vec<RecentEntry> {
        let names = ArtistNames::learn(self.0.iter().map(|item| item.artist.as_str()));
        let mut known: HashMap<(String, String), usize> = HashMap::new();
        let mut entries: Vec<RecentEntry> = Vec::new();
        for item in &self.0 {
            let song = Some(item).filter(|item| !item.is_video);
            let song = song.and_then(|item| song_id(&item.title, &item.artist, &names));
            if let Some(&at) = song.as_ref().and_then(|song| known.get(song)) {
                entries[at].elsewhere.push(item.path.clone());
                continue;
            }
            if let Some(song) = song {
                known.insert(song, entries.len());
            }
            entries.push(RecentEntry {
                item: item.clone(),
                elsewhere: Vec::new(),
            });
        }
        entries.truncate(most);
        entries
    }

    /// Puts `item` first, dropping any older entry for the same path and anything past `most`.
    /// A blank title falls back to the file name.
    pub fn record(&mut self, mut item: RecentItem, most: usize) {
        if item.path.trim().is_empty() {
            return;
        }
        if item.title.trim().is_empty() {
            item.title = if source::kinds_of(&item.path) & source::is::ONLINE == 0 {
                file_stem(&item.path).to_owned()
            } else {
                source::display_name(&item.path)
            };
        }
        self.remove(&item.path);
        self.0.insert(0, item);
        self.shorten(most);
    }

    /// Drops the oldest entries past `most`.
    pub fn shorten(&mut self, most: usize) {
        self.0.truncate(most.min(RECENT_MAX_ITEMS));
    }

    /// Takes on the new details of something already in the list, which stays where it is.
    pub fn update(&mut self, item: RecentItem) -> bool {
        let known = self.0.iter_mut().find(|e| same_path(&e.path, &item.path));
        known.map(|entry| *entry = item).is_some()
    }

    /// Removes the song at `path`, wherever it was played from.
    pub fn remove_song(&mut self, path: &str) -> bool {
        let is_it = |entry: &RecentEntry| {
            let mut paths = entry.elsewhere.iter().chain([&entry.item.path]);
            paths.any(|known| same_path(known, path))
        };
        let Some(entry) = self.entries(RECENT_MAX_ITEMS).into_iter().find(is_it) else {
            return false;
        };
        for path in entry.elsewhere.iter().chain([&entry.item.path]) {
            self.remove(path);
        }
        true
    }

    /// Removes the entry for `path`. Paths compare without regard to case, as Windows does.
    pub fn remove(&mut self, path: &str) -> bool {
        let before = self.0.len();
        self.0.retain(|entry| !same_path(&entry.path, path));
        self.0.len() != before
    }
}

fn same_path(a: &str, b: &str) -> bool {
    a.len() == b.len()
        && a.chars()
            .zip(b.chars())
            .all(|(x, y)| x.to_lowercase().eq(y.to_lowercase()))
}

fn file_stem(path: &str) -> &str {
    let name = path.rsplit(['/', '\\']).next().unwrap_or(path);
    match name.rfind('.') {
        Some(dot) if dot > 0 => &name[..dot],
        _ => name,
    }
}

fn format_recent(item: &RecentItem) -> String {
    let mut fields = vec![
        escape(&item.path),
        escape(&item.title),
        escape(&item.artist),
        escape(&item.album),
        if item.is_video { "1" } else { "0" }.to_owned(),
    ];
    fields.extend(item.artwork_url.as_deref().map(escape));
    fields.join("\t")
}

fn parse_recent(line: &str) -> Option<RecentItem> {
    if line.is_empty() {
        return None;
    }
    let fields: Vec<&str> = line.split('\t').collect();
    // Entries saved before album was added have four fields. Older ones have the path of a picture
    // in the sixth, which is ignored.
    let (album, video) = match fields.len() {
        4 => (None, fields[3]),
        5 | 6 => (Some(fields[3]), fields[4]),
        _ => return None,
    };
    Some(RecentItem {
        path: unescape(fields[0]),
        title: unescape(fields[1]),
        artist: unescape(fields[2]),
        album: album.map(unescape).unwrap_or_default(),
        is_video: video == "1",
        artwork_url: fields
            .get(5)
            .map(|url| unescape(url))
            .filter(|url| url.starts_with("http")),
    })
}

// Tabs and newlines would break the record format, so they are stored as escape sequences.
fn escape(value: &str) -> String {
    let mut out = String::with_capacity(value.len());
    for c in value.chars() {
        match c {
            '\\' => out.push_str("\\\\"),
            '\t' => out.push_str("\\t"),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            c => out.push(c),
        }
    }
    out
}

fn unescape(value: &str) -> String {
    let mut out = String::with_capacity(value.len());
    let mut chars = value.chars();
    while let Some(c) = chars.next() {
        if c != '\\' {
            out.push(c);
            continue;
        }
        match chars.next() {
            Some('t') => out.push('\t'),
            Some('n') => out.push('\n'),
            Some('r') => out.push('\r'),
            Some(other) => out.push(other),
            None => out.push('\\'),
        }
    }
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    fn queue(len: usize, index: usize) -> PlaybackQueue {
        let mut queue = PlaybackQueue::new(7);
        queue.replace((0..len).map(|i| format!("{i}.mp3")).collect(), index);
        queue
    }

    #[test]
    fn a_queue_runs_out_at_its_last_song() {
        let queue_of = |paths: &[&str], index| {
            let mut queue = PlaybackQueue::new(1);
            queue.replace(paths.iter().map(|&p| p.to_owned()).collect(), index);
            queue
        };
        let last = queue_of(&["a", "b"], 1);
        assert!(runs_out(&last, RepeatMode::Off, false));
        assert!(!runs_out(&last, RepeatMode::All, false));
        assert!(!runs_out(&queue_of(&["a", "b"], 0), RepeatMode::Off, false));
        let station = queue_of(&["applemusic://station/ra.1"], 0);
        assert!(!runs_out(&station, RepeatMode::Off, false));
        assert!(!runs_out(&PlaybackQueue::new(1), RepeatMode::Off, false));
    }

    #[test]
    fn a_finished_track_replays_advances_or_stops() {
        let last = queue(3, 2);
        assert_eq!(
            track_end_action(&last, RepeatMode::One, false),
            TrackEndAction::ReplayCurrent
        );
        assert_eq!(
            track_end_action(&last, RepeatMode::Off, false),
            TrackEndAction::Stop
        );
        assert_eq!(
            track_end_action(&last, RepeatMode::All, false),
            TrackEndAction::Advance
        );
        assert_eq!(
            track_end_action(&queue(3, 0), RepeatMode::Off, false),
            TrackEndAction::Advance
        );

        let single = queue(1, 0);
        assert_eq!(
            track_end_action(&single, RepeatMode::All, false),
            TrackEndAction::ReplayCurrent
        );
        assert_eq!(
            track_end_action(&single, RepeatMode::Off, false),
            TrackEndAction::Stop
        );
        let empty = PlaybackQueue::new(1);
        assert_eq!(
            track_end_action(&empty, RepeatMode::All, false),
            TrackEndAction::Stop
        );
    }

    #[test]
    fn repeat_one_preloads_nothing() {
        let q = queue(3, 0);
        assert_eq!(preload_index(&q, RepeatMode::One, false), None);
        assert_eq!(preload_index(&q, RepeatMode::Off, false), Some(1));
        assert_eq!(preload_index(&queue(3, 2), RepeatMode::All, false), Some(0));
        assert_eq!(preload_index(&queue(3, 2), RepeatMode::Off, false), None);
    }

    #[test]
    fn resume_positions_skip_the_edges_and_small_moves() {
        let hour = 3_600_000;
        assert_eq!(resume_update(5_000, hour, None), ResumeUpdate::Keep);
        assert_eq!(
            resume_update(5_000, hour, Some(60_000)),
            ResumeUpdate::Clear
        );
        assert_eq!(
            resume_update(hour - 10_000, hour, Some(60_000)),
            ResumeUpdate::Clear
        );
        assert_eq!(resume_update(60_000, hour, None), ResumeUpdate::Store);
        assert_eq!(
            resume_update(63_000, hour, Some(60_000)),
            ResumeUpdate::Keep
        );
        assert_eq!(
            resume_update(65_000, hour, Some(60_000)),
            ResumeUpdate::Store
        );
        // A file too short to have a resumable middle never stores anything.
        assert_eq!(resume_update(20_000, 35_000, None), ResumeUpdate::Keep);
    }

    #[test]
    fn opening_offers_or_seeks_only_resumable_positions() {
        assert_eq!(
            resume_start(Some(60_000), false, true),
            ResumeStart::Offer(60_000)
        );
        assert_eq!(
            resume_start(Some(60_000), true, true),
            ResumeStart::Seek(60_000)
        );
        assert_eq!(
            resume_start(Some(60_000), true, false),
            ResumeStart::FromStart
        );
        assert_eq!(
            resume_start(Some(9_999), false, true),
            ResumeStart::FromStart
        );
        assert_eq!(resume_start(None, true, true), ResumeStart::FromStart);
    }

    fn item(path: &str, title: &str) -> RecentItem {
        RecentItem {
            path: path.into(),
            title: title.into(),
            artist: "A\tB".into(),
            album: "C\\D".into(),
            is_video: false,
            artwork_url: None,
        }
    }

    #[test]
    fn an_edited_entry_keeps_its_place() {
        let mut list = RecentList::default();
        list.record(item("a.mp3", "A"), 12);
        list.record(item("b.mp3", "B"), 12);
        assert!(list.update(item("A.mp3", "New")));
        assert!(!list.update(item("c.mp3", "C")));
        let titles: Vec<_> = list.items().iter().map(|e| e.title.as_str()).collect();
        assert_eq!(titles, ["B", "New"]);
    }

    #[test]
    fn a_song_from_several_places_is_shown_once() {
        let song = |path: &str, title: &str, artist: &str| RecentItem {
            artist: artist.into(),
            ..item(path, title)
        };
        let mut list = RecentList::default();
        for played in [
            song("spotify:track:1", "Mama", "Jonas Blue, William Singe"),
            song("C:\\other.mp3", "Mama", "Spice Girls"),
            song("C:\\mama.mp3", "Mama (feat. William Singe)", "Jonas Blue"),
            song("C:\\nameless.mp3", "Mama", ""),
        ] {
            list.record(played, 12);
        }
        let shown = |list: &RecentList| -> Vec<(String, usize)> {
            let entries = list.entries(12).into_iter();
            entries.map(|e| (e.item.path, e.elsewhere.len())).collect()
        };
        let others = [
            ("C:\\nameless.mp3".to_owned(), 0),
            ("C:\\other.mp3".to_owned(), 0),
        ];
        let both = ("C:\\mama.mp3".to_owned(), 1);
        assert_eq!(shown(&list), [others[0].clone(), both, others[1].clone()]);
        assert!(list.remove_song("SPOTIFY:track:1"));
        assert_eq!(shown(&list), others);
        assert!(!list.remove_song("C:\\mama.mp3"));
    }

    #[test]
    fn recording_moves_an_entry_to_the_front_once() {
        let mut list = RecentList::default();
        for i in 0..15 {
            list.record(item(&format!("C:\\{i}.mp3"), "t"), 12);
        }
        assert_eq!(list.items().len(), 12);
        list.record(item("c:\\10.MP3", ""), 12);
        assert_eq!(list.items()[0].title, "10");
        assert_eq!(
            list.items()
                .iter()
                .filter(|e| e.path.eq_ignore_ascii_case("c:\\10.mp3"))
                .count(),
            1
        );
        assert!(list.remove("C:\\14.mp3"));
        assert!(!list.remove("C:\\14.mp3"));
    }

    #[test]
    fn the_stored_form_round_trips_and_reads_older_entries() {
        let mut list = RecentList::default();
        list.record(item("C:\\a\nb.mkv", "Line\r\nBreak"), 12);
        let streamed = RecentItem {
            artwork_url: Some("https://example.com/a.jpg".into()),
            ..item("applemusic://song/1", "")
        };
        list.record(streamed, 12);
        assert_eq!(list.items()[0].title, "Apple Music");
        let raw = list.format();
        assert_eq!(raw.lines().count(), 2);
        assert_eq!(RecentList::parse(&raw), list);

        let old = "C:\\x.mp3\tX\tArtist\t1\nC:\\y.mp3\tY\tArtist\tAlbum\t0\tart.png\nbroken";
        let parsed = RecentList::parse(old);
        assert_eq!(parsed.items().len(), 2);
        assert!(parsed.items()[0].is_video);
        assert_eq!(parsed.items()[0].album, "");
        assert_eq!(parsed.items()[1].album, "Album");
        assert_eq!(parsed.items()[1].artwork_url, None);
        assert_eq!(RecentList::parse(""), RecentList::default());
    }
}
