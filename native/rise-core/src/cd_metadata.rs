//! Reads the MusicBrainz disc ID lookup, and picks the release and medium that match the disc.

use serde::{Deserialize, Serialize};

use crate::cd::CdTextInfo;
use crate::error::CoreResult;
use crate::files::name_for;
use crate::streaming::node::{parse, Node};
use crate::text::{filled, same_ignoring_case, year_of};

#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct LookupTrack {
    pub title: String,
    pub artist: String,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct LookupRelease {
    pub release_id: String,
    pub title: String,
    pub artist: String,
    pub genre: String,
    pub year: u32,
    pub tracks: Vec<LookupTrack>,
    /// It has a front cover, which can be asked for by its id.
    pub has_front_art: bool,
}

/// What to call a disc and its tracks.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct DiscNames {
    pub title: String,
    pub artist: String,
    pub tracks: Vec<LookupTrack>,
}

/// Names a disc with these track numbers: by the text on the disc itself, then the release it was
/// looked up as. `unknown` has the shell's own words for a disc nobody knows.
pub fn name_disc(
    numbers: &[i32],
    text: &CdTextInfo,
    release: Option<&LookupRelease>,
    unknown: DiscNames,
) -> DiscNames {
    let or = |first: &str, second: Option<&str>, last: String| {
        let named = [Some(first), second].into_iter().flatten();
        let mut named = named.filter(|name| !name.trim().is_empty());
        named.next().map_or(last, str::to_owned)
    };
    let title = or(
        &text.title,
        release.map(|r| r.title.as_str()),
        unknown.title,
    );
    let artist = or(
        &text.artist,
        release.map(|r| r.artist.as_str()),
        unknown.artist,
    );
    let listed = release
        .map(|release| release.tracks.as_slice())
        .filter(|tracks| tracks.len() == numbers.len())
        .unwrap_or_default();
    let mut words = unknown.tracks.into_iter();
    let name = |(index, number): (usize, &i32)| {
        let on_disc = text
            .tracks
            .iter()
            .find(|track| track.track_number == *number);
        let listed = listed.get(index);
        LookupTrack {
            title: or(
                on_disc.map_or("", |t| t.title.as_str()),
                listed.map(|t| t.title.as_str()),
                words.next().unwrap_or_default().title,
            ),
            artist: or(
                on_disc.map_or("", |t| t.artist.as_str()),
                listed.map(|t| t.artist.as_str()),
                artist.clone(),
            ),
        }
    };
    let tracks = numbers.iter().enumerate().map(name).collect();
    DiscNames {
        title,
        artist,
        tracks,
    }
}

/// A name for what is kept of a disc. Without an id it goes by the drive and the album.
pub fn key_of_disc(disc_id: &str, device: &str, album: &str) -> String {
    if disc_id.is_empty() {
        name_for(&format!("{device}|{album}"))[..16].to_owned()
    } else {
        disc_id.to_owned()
    }
}

/// The release that fits the disc best: one that lists this very disc, then an official one, then
/// one with a cover.
pub fn parse_disc_lookup(
    json: &[u8],
    disc_id: &str,
    track_count: usize,
) -> CoreResult<Option<LookupRelease>> {
    let root = parse(json)?;
    let mut best: Option<(i32, LookupRelease)> = None;
    for release in Node::of(&root).list("releases") {
        let artist = artist_credit(release);
        let Some((tracks, is_this_disc)) = tracks_of_disc(release, disc_id, track_count, &artist)
        else {
            continue;
        };
        let has_front_art = release.object("cover-art-archive").is_true("front");
        let score = if is_this_disc { 4 } else { 0 }
            + if same_ignoring_case(release.text("status"), "Official") {
                2
            } else {
                0
            }
            + i32::from(has_front_art);
        if best.as_ref().is_some_and(|(highest, _)| score <= *highest) {
            continue;
        }
        let group = release.object("release-group");
        let year = match year_of(release.text("date")) {
            0 => year_of(group.text("first-release-date")),
            year => year,
        };
        best = Some((
            score,
            LookupRelease {
                release_id: release.text("id").to_owned(),
                title: release
                    .filled("title")
                    .or_else(|| group.filled("title"))
                    .unwrap_or("")
                    .to_owned(),
                artist,
                genre: main_genre(release)
                    .or_else(|| main_genre(group))
                    .unwrap_or("")
                    .to_owned(),
                year,
                tracks,
                has_front_art: has_front_art && !release.text("id").is_empty(),
            },
        ));
    }
    Ok(best.map(|(_, release)| release))
}

/// The tracks of the release's medium that is the disc, and whether it lists the disc itself or
/// only has as many tracks.
fn tracks_of_disc(
    release: Node<'_>,
    disc_id: &str,
    track_count: usize,
    artist: &str,
) -> Option<(Vec<LookupTrack>, bool)> {
    let mut listed: Option<Vec<LookupTrack>> = None;
    let mut alike = None;
    for medium in release.list("media") {
        let is_listed = medium.list("discs").any(|disc| disc.text("id") == disc_id);
        if !is_listed && usize::try_from(medium.int("track-count")) != Ok(track_count) {
            continue;
        }
        let tracks = read_tracks(medium, artist);
        let is_whole = tracks.len() == track_count;
        if tracks.is_empty() {
            continue;
        }
        if is_listed {
            listed.get_or_insert(tracks);
            if is_whole {
                break;
            }
        } else if is_whole && alike.is_none() {
            alike = Some(tracks);
        }
    }
    listed
        .map(|tracks| (tracks, true))
        .or_else(|| alike.map(|tracks| (tracks, false)))
}

fn read_tracks(medium: Node<'_>, release_artist: &str) -> Vec<LookupTrack> {
    let mut tracks: Vec<Node<'_>> = medium
        .list("tracks")
        .filter(|track| track.is_object())
        .collect();
    tracks.sort_by_key(|track| track.int("position"));
    tracks
        .into_iter()
        .map(|track| {
            let recording = track.object("recording");
            let title = match track.text("title") {
                "" => recording.text("title"),
                title => title,
            };
            let artist = [artist_credit(track), artist_credit(recording)]
                .into_iter()
                .find(|artist| !artist.is_empty())
                .unwrap_or_else(|| release_artist.to_owned());
            LookupTrack {
                title: title.to_owned(),
                artist,
            }
        })
        .collect()
}

fn artist_credit(element: Node<'_>) -> String {
    let mut credit = String::new();
    for part in element.list("artist-credit") {
        credit.push_str(match part.text("name") {
            "" => part.object("artist").text("name"),
            name => name,
        });
        credit.push_str(part.text("joinphrase"));
    }
    credit.trim().to_owned()
}

/// The genre most people gave it; the first of equals.
fn main_genre(element: Node<'_>) -> Option<&str> {
    let mut best: Option<(&str, i32)> = None;
    for genre in element.list("genres") {
        let count = genre.int("count");
        if let Some(name) = filled(genre.text("name")) {
            if best.map_or(true, |(_, highest)| count > highest) {
                best = Some((name, count));
            }
        }
    }
    best.map(|(name, _)| name)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_disc_itself_is_believed_first() {
        let track = |title: &str, artist: &str| LookupTrack {
            title: title.into(),
            artist: artist.into(),
        };
        let unknown = || DiscNames {
            title: "Audio CD".into(),
            artist: "Unknown".into(),
            tracks: vec![track("Track 1", ""), track("Track 2", "")],
        };
        let nothing = name_disc(&[1, 2], &CdTextInfo::default(), None, unknown());
        assert_eq!(nothing.title, "Audio CD");
        assert_eq!(nothing.tracks[1], track("Track 2", "Unknown"));

        let text = CdTextInfo {
            artist: "On Disc".into(),
            tracks: vec![crate::cd::CdTextTrack {
                track_number: 2,
                title: "Second".into(),
                artist: String::new(),
            }],
            ..CdTextInfo::default()
        };
        let mut release = LookupRelease {
            release_id: "1".into(),
            title: "Album".into(),
            artist: "Online".into(),
            genre: String::new(),
            year: 0,
            tracks: vec![track("One", "Guest"), track("Two", "")],
            has_front_art: false,
        };
        let named = name_disc(&[1, 2], &text, Some(&release), unknown());
        assert_eq!(
            (named.title.as_str(), named.artist.as_str()),
            ("Album", "On Disc")
        );
        assert_eq!(
            named.tracks,
            [track("One", "Guest"), track("Second", "On Disc")]
        );
        // A release with other tracks says nothing about these.
        release.tracks.pop();
        let named = name_disc(&[1, 2], &text, Some(&release), unknown());
        assert_eq!(named.tracks[0].title, "Track 1");
    }

    #[test]
    fn a_lookup_takes_the_medium_that_is_the_disc() {
        let json = r#"{
  "releases": [{
    "id": "release-1",
    "title": "Test Album",
    "date": "1999-05-01",
    "status": "Official",
    "artist-credit": [{ "name": "Test Artist", "joinphrase": "" }],
    "release-group": { "genres": [{ "name": "Rock", "count": 5 }] },
    "cover-art-archive": { "front": true },
    "media": [
      { "track-count": 2, "discs": [{ "id": "other" }], "tracks": [
        { "position": 1, "title": "Wrong" }, { "position": 2, "title": "Wrong 2" } ] },
      { "track-count": 2, "discs": [{ "id": "target" }], "tracks": [
        { "position": 2, "title": "Second", "artist-credit": [{ "name": "Guest", "joinphrase": "" }] },
        { "position": 1, "title": "First" } ] }
    ]
  }]
}"#;
        let release = parse_disc_lookup(json.as_bytes(), "target", 2)
            .expect("readable")
            .expect("a release");
        assert_eq!(
            [&release.title, &release.artist, &release.genre],
            ["Test Album", "Test Artist", "Rock"]
        );
        assert_eq!(release.year, 1999);
        assert!(release.has_front_art);
        let tracks: Vec<_> = release
            .tracks
            .iter()
            .map(|track| (track.title.as_str(), track.artist.as_str()))
            .collect();
        assert_eq!(tracks, [("First", "Test Artist"), ("Second", "Guest")]);

        for none in [r#"{"releases":[]}"#, r#"{"id":"target"}"#] {
            let lookup = parse_disc_lookup(none.as_bytes(), "target", 2);
            assert_eq!(lookup.expect("readable"), None);
        }
    }
}
