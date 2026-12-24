//! Who made a song, by MusicBrainz (<https://musicbrainz.org>), the open music database: its
//! performers and producers are on the recording, and its writers on the work it performs.

use std::sync::LazyLock;

use regex::Regex;

use super::credits::{Credits, Section};
use crate::error::CoreResult;
use crate::streaming::node::{parse, Node};
use crate::text::{contains_ignoring_case, encode_component, match_key, pattern};

const API: &str = "https://musicbrainz.org/ws/2/recording";

/// The song to look up.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct Song {
    pub title: String,
    pub artist: String,
    pub album: String,
    /// 0 when it is not known.
    pub seconds: u32,
}

pub(crate) fn search_url(song: &Song) -> String {
    format!(
        "{API}?query={}&fmt=json&limit=20",
        encode_component(&search_text(song))
    )
}

pub(crate) fn recording_url(id: &str) -> String {
    format!(
        "{API}/{}?fmt=json&inc=artist-credits+artist-rels+work-rels+work-level-rels",
        encode_component(id)
    )
}

fn search_text(song: &Song) -> String {
    format!(
        "recording:\"{}\" AND artist:\"{}\"",
        escape(&plain_title(&song.title)),
        escape(lead_artist(&song.artist))
    )
}

fn escape(text: &str) -> String {
    text.replace('\\', "\\\\").replace('"', "\\\"")
}

/// The recordings a search found that are this song, likeliest first.
pub(crate) fn pick_recordings(search: &[u8], song: &Song) -> CoreResult<Vec<String>> {
    let root = parse(search)?;
    let title = match_key(&plain_title(&song.title));
    let album = match_key(&plain_title(&song.album));
    let is_version = VERSION_WORDS.is_match(&song.title);
    let mut picks: Vec<(f64, &str)> = Vec::new();
    for recording in Node::of(&root).list("recordings") {
        let (id, name) = (recording.text("id"), recording.text("title"));
        if id.is_empty() || match_key(&plain_title(name)) != title {
            continue;
        }
        let mut score = f64::from(recording.int("score")) / 5.0;
        // A live take or a remix has its own credits, so it only counts when that is what is
        // playing.
        let note = recording.text("disambiguation");
        if (VERSION_WORDS.is_match(name) || VERSION_WORDS.is_match(note)) != is_version {
            score -= 60.0;
        }
        let length = recording.millis("length");
        if song.seconds > 0 && length > 0 {
            let apart = (length as f64 / 1_000.0 - f64::from(song.seconds)).abs();
            score += match apart {
                _ if apart <= 4.0 => 30.0,
                _ if apart <= 12.0 => 5.0,
                _ => -30.0,
            };
        }
        // The edition on the most releases is the one people work on.
        score += (recording.list("releases").count() * 2).min(20) as f64;
        let is_on_album =
            |release: Node<'_>| match_key(&plain_title(release.text("title"))) == album;
        if !album.is_empty() && recording.list("releases").any(is_on_album) {
            score += 15.0;
        }
        picks.push((score, id));
    }
    picks.sort_by(|a, b| b.0.total_cmp(&a.0));
    Ok(picks.into_iter().map(|(_, id)| id.to_owned()).collect())
}

/// Everyone a recording and the work it performs credit.
pub(crate) fn read_recording(recording: &[u8]) -> CoreResult<Credits> {
    let root = parse(recording)?;
    let recording = Node::of(&root);
    let mut credits = Credits::default();
    credits.from_music_brainz = true;
    for artist in recording.list("artist-credit") {
        credits.add(Section::Performers, artist.text("name"), "Performer");
    }
    for relation in recording.list("relations") {
        add_person(&mut credits, relation);
        for part in relation.object("work").list("relations") {
            add_person(&mut credits, part);
        }
    }
    Ok(credits)
}

fn add_person(credits: &mut Credits, relation: Node<'_>) {
    use Section::{Performers, Production, Writers};
    let Some(artist) = relation.object("artist").present() else {
        return;
    };
    // The name as printed on the record, when that is not the one they are known by.
    let name = relation
        .filled("target-credit")
        .unwrap_or(artist.text("name"));
    let attributes = relation.list("attributes").filter_map(Node::as_text);
    let attributes: Vec<&str> = attributes.filter(|a| !a.is_empty()).collect();
    let (section, role) = match relation.text("type") {
        "writer" => (Writers, "Songwriter"),
        "composer" => (Writers, "Composer"),
        "lyricist" => (Writers, "Lyricist"),
        "arranger" | "instrument arranger" | "vocal arranger" | "orchestrator" => {
            (Writers, "Arranger")
        }
        "vocal" => {
            let is_backing = |a: &&str| contains_ignoring_case(a, "background");
            if attributes.iter().any(is_backing) {
                (Performers, "BackgroundVocals")
            } else {
                (Performers, "Vocals")
            }
        }
        "instrument" => {
            // Attributes name the instruments, among words that only describe the part.
            let described = ["guest", "additional", "solo"];
            let mut instruments = attributes
                .iter()
                .filter(|a| !described.contains(a))
                .peekable();
            if instruments.peek().is_none() {
                credits.add(Performers, name, "Performer");
            }
            for instrument in instruments {
                // "drums (drum set)": the part in brackets only tells instruments in MusicBrainz's
                // own list apart.
                let instrument = instrument.split(" (").next().unwrap_or(instrument);
                let mut letters = instrument.chars();
                if let Some(first) = letters.next() {
                    let role = first.to_uppercase().chain(letters).collect::<String>();
                    credits.add(Performers, name, &role);
                }
            }
            return;
        }
        "performer" | "performing orchestra" => (Performers, "Performer"),
        "conductor" => (Performers, "Conductor"),
        "producer" if attributes.contains(&"executive") => (Production, "ExecutiveProducer"),
        "producer" if attributes.contains(&"co") => (Production, "CoProducer"),
        "producer" => (Production, "Producer"),
        "programming" => (Production, "Programmer"),
        "remixer" => (Production, "Remixer"),
        "mix" => (Production, "Mixing"),
        "mastering" => (Production, "Mastering"),
        "recording" => (Production, "Recording"),
        "engineer" | "audio" | "sound" | "editor" => (Production, "Engineer"),
        _ => return,
    };
    credits.add(section, name, role);
}

static ASIDE: LazyLock<Regex> = LazyLock::new(|| {
    pattern(
        r"(?i)\s*[(\[][^)\]]*[)\]]|\s+(?:feat\.?|ft\.?|featuring)\s.*$|\s+-\s+(?:remaster|single|radio|\d{4}).*$",
    )
});

/// Only what never sits inside a band's name; an artist search matches part of a longer credit
/// anyway.
static BETWEEN_ARTISTS: LazyLock<Regex> =
    LazyLock::new(|| pattern(r"(?i)\s*;\s*|,\s+|\s+(?:feat\.?|ft\.?|featuring|x|vs\.?)\s+"));

static THE: LazyLock<Regex> = LazyLock::new(|| pattern(r"(?i)^the\b"));

static VERSION_WORDS: LazyLock<Regex> = LazyLock::new(|| {
    pattern(
        r"(?i)\b(?:live|remix|mix|instrumental|karaoke|a ?cappella|acoustic|demo|cover|sped up|slowed)\b",
    )
});

/// A title without its asides. Guests are named in it by some places and as artists by others.
fn plain_title(title: &str) -> String {
    let plain = ASIDE.replace_all(title, "");
    let plain = plain.trim();
    if plain.is_empty() {
        title.trim()
    } else {
        plain
    }
    .to_owned()
}

fn lead_artist(artist: &str) -> &str {
    let mut joins = BETWEEN_ARTISTS.find_iter(artist);
    // "Tyler, The Creator" is one name.
    let join =
        joins.find(|join| !(join.as_str().starts_with(',') && THE.is_match(&artist[join.end()..])));
    let lead = join.map_or(artist, |join| &artist[..join.start()]).trim();
    if lead.is_empty() {
        artist.trim()
    } else {
        lead
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn song(title: &str, artist: &str, album: &str, seconds: u32) -> Song {
        Song {
            title: title.into(),
            artist: artist.into(),
            album: album.into(),
            seconds,
        }
    }

    #[test]
    fn the_song_comes_before_other_versions() {
        let search = r#"{"recordings":[
          {"id":"mix","score":100,"title":"Rockabye","length":104000,"disambiguation":"part of a DJ-mix","releases":[{"title":"Grandmix"}]},
          {"id":"other","score":94,"title":"Rockabye Baby","length":248000,"releases":[{"title":"x"}]},
          {"id":"radio","score":75,"title":"Rockabye (feat. Sean Paul & Anne-Marie) [Radio Edit]","length":192776,"releases":[{"title":"x"}]},
          {"id":"song","score":74,"title":"Rockabye","length":252000,"releases":[{"title":"What Is Love?"},{"title":"Hits"},{"title":"More"}]}
        ]}"#;
        let wanted = song("Rockabye", "Clean Bandit", "What Is Love?", 251);
        let ids = pick_recordings(search.as_bytes(), &wanted).expect("search");
        assert_eq!(ids, ["song", "radio", "mix"]);
        let busy = pick_recordings(br#"{"error":"busy"}"#, &wanted).expect("answer");
        assert!(busy.is_empty());
    }

    #[test]
    fn people_are_grouped_by_what_they_did() {
        let recording = r#"{"artist-credit":[{"name":"Clean Bandit","joinphrase":" & "},{"name":"Anne‐Marie"}],
         "relations":[
          {"type":"producer","attributes":[],"target-credit":"","artist":{"name":"Steve Mac"}},
          {"type":"mix","attributes":[],"artist":{"name":"Phil Tan"}},
          {"type":"instrument","attributes":["piano (grand)","guest"],"artist":{"name":"Steve Mac"}},
          {"type":"vocal","attributes":["lead vocals"],"artist":{"name":"Anne-Marie"}},
          {"type":"phonographic copyright","attributes":[],"label":{"name":"A label"}},
          {"type":"performance","work":{"title":"Rockabye","relations":[
            {"type":"writer","attributes":[],"artist":{"name":"Ina Wroldsen"}},
            {"type":"writer","attributes":[],"artist":{"name":"Steve Mac"}},
            {"type":"composer","attributes":[],"target-credit":"S. Mac","artist":{"name":"Steve Mac"}}]}}]}"#;
        let people = read_recording(recording.as_bytes())
            .expect("recording")
            .people();
        let names = |people: &[super::super::credits::Person]| {
            people.iter().map(|p| p.name.clone()).collect::<Vec<_>>()
        };
        assert_eq!(
            names(&people.performers),
            ["Clean Bandit", "Anne‐Marie", "Steve Mac"]
        );
        assert_eq!(people.performers[1].roles, ["Performer", "Vocals"]);
        assert_eq!(people.performers[2].roles, ["Piano"]);
        assert_eq!(
            names(&people.writers),
            ["Ina Wroldsen", "Steve Mac", "S. Mac"]
        );
        assert_eq!(people.production[1].roles, ["Mixing"]);
        assert!(people.from_music_brainz);
    }

    #[test]
    fn the_lead_artist_and_the_plain_title_are_searched_for() {
        let text = |title, artist| search_text(&song(title, artist, "", 0));
        assert_eq!(
            text(
                "Rockabye (feat. Sean Paul)",
                "Clean Bandit, Sean Paul & Anne-Marie"
            ),
            r#"recording:"Rockabye" AND artist:"Clean Bandit""#
        );
        assert_eq!(
            text("Say \"Hi\"", "Tyler, The Creator"),
            r#"recording:"Say \"Hi\"" AND artist:"Tyler, The Creator""#
        );
        assert_eq!(
            text(
                "Believe - 2011 Remaster",
                "Tyler, The Creator feat. Someone"
            ),
            r#"recording:"Believe" AND artist:"Tyler, The Creator""#
        );
    }
}
