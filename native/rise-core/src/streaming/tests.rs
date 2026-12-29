//! Finding a song, its video and its cover among what a search lists, and picking streams.

use std::collections::HashMap;

use super::catalog::{
    parse_apple_music_tracks, parse_spotify_embed_html, parse_spotify_entity_json,
};
use super::covers::{self, CoverSource};
use super::deezer::{self, DeezerKind};
use super::links::{is_apple_music_url, try_get_apple_music_lookup_id};
use super::matching::{is_same_album, normalize_youtube_track, score_youtube_candidate};
use super::quality::{format_selector, pick_artwork_variant, screen_height_limit};
use super::video_match::{pick_best, search_query, Candidate};

// Links and the songs they list.

#[test]
fn a_lookup_id_is_the_songs_before_its_albums() {
    for (url, id) in [
        (
            "https://music.apple.com/us/album/alone-again/1499378108?i=1499378115",
            Some("1499378115"),
        ),
        (
            "https://music.apple.com/us/album/alone-again/1499378108",
            Some("1499378108"),
        ),
        (
            "https://music.apple.com/us/artist/rick-astley/82465",
            Some("82465"),
        ),
        (
            "https://music.apple.com/us/album/alone-again/1499378108?i=abc",
            Some("1499378108"),
        ),
        ("https://music.apple.com/us/browse", None),
    ] {
        assert_eq!(try_get_apple_music_lookup_id(url), id, "{url}");
    }
    assert!(is_apple_music_url(
        "https://MUSIC.APPLE.COM/us/album/x/1499378108"
    ));
    for other in [
        "https://music.apple.com.evil.example/us/album/x/1",
        "https://open.spotify.com/track/abc",
        "not a url",
    ] {
        assert!(!is_apple_music_url(other), "{other}");
    }
}

#[test]
fn a_lookup_lists_songs_with_a_title_and_artist() {
    let tracks = parse_apple_music_tracks(
        r#"{
  "resultCount": 3,
  "results": [
    { "wrapperType": "collection", "collectionId": 1499378108, "collectionName": "Album" },
    { "wrapperType": "track", "trackName": "One", "artistName": "Artist", "collectionName": "Album", "artworkUrl100": "https://a.example/100x100bb.jpg", "previewUrl": "https://a.example/one.m4a", "trackTimeMillis": 221373 },
    { "wrapperType": "track", "trackName": "Two", "artistName": "Artist" }
  ]
}"#,
    );
    let [one, two] = tracks.as_slice() else {
        panic!("two songs")
    };
    assert_eq!(
        [&one.title, &one.artist, &one.album],
        ["One", "Artist", "Album"]
    );
    assert_eq!(
        one.artwork_url.as_deref(),
        Some("https://a.example/600x600bb.jpg")
    );
    assert_eq!(
        one.preview_url.as_deref(),
        Some("https://a.example/one.m4a")
    );
    assert_eq!(one.duration_ms, 221_373);
    assert_eq!(two.preview_url, None);
    for none in [
        r#"{ "results": [ { "wrapperType": "track", "trackName": "No artist" } ] }"#,
        r#"{ "resultCount": 0 }"#,
    ] {
        assert!(parse_apple_music_tracks(none).is_empty());
    }
}

#[test]
fn a_spotify_embed_lists_a_song_or_an_artists_songs() {
    let song = parse_spotify_entity_json(
        r#"{"props":{"pageProps":{"state":{"data":{"entity":{"type":"track","name":"Never Gonna Give You Up","artists":[{"name":"Rick Astley"}],"duration":213560,"audioPreview":{"url":"https://p.scdn.co/preview"}}}}}}}"#,
    );
    assert_eq!(song.len(), 1);
    assert_eq!(song[0].artist, "Rick Astley");
    assert_eq!(
        song[0].preview_url.as_deref(),
        Some("https://p.scdn.co/preview")
    );

    let songs = parse_spotify_entity_json(
        r#"{"props":{"pageProps":{"state":{"data":{"entity":{"type":"artist","name":"Rick Astley","trackList":[{"title":"Never Gonna Give You Up","subtitle":"Rick Astley","duration":213573},{"title":"Together Forever","subtitle":"Rick Astley","duration":205533},{"title":"Whenever You Need Somebody","subtitle":"Rick Astley","duration":192000}]}}}}}}"#,
    );
    assert_eq!(songs.len(), 3);
    assert_eq!(songs[1].title, "Together Forever");
    assert_eq!(
        (songs[2].artist.as_str(), songs[0].album.as_str()),
        ("Rick Astley", "")
    );

    assert!(parse_spotify_embed_html("<html></html>").is_empty());
    assert!(parse_spotify_entity_json("not json").is_empty());
}

// YouTube.

/// The best of the hits for a song, as `youtube::pick_song` picks it.
fn best<'a>(title: &str, duration: i64, hits: &[(&'a str, i64)]) -> Option<&'a str> {
    let score = |hit: &(&str, i64)| score_youtube_candidate(title, duration, hit.0, hit.1);
    let mut best = None;
    for hit in hits {
        let score = score(hit);
        if score > best.map_or(i32::MIN, |(score, _)| score) {
            best = Some((score, hit.0));
        }
    }
    best.map(|(_, title)| title)
}

#[test]
fn the_studio_recording_wins() {
    let studio = "Gilbert O'Sullivan - Alone Again";
    let live = "Gilbert O'Sullivan - Alone Again (Live 1972)";
    let hits = [
        (live, 260_000),
        ("Alone Again (cover)", 217_000),
        (studio, 217_000),
    ];
    assert_eq!(best("Alone Again", 217_000, &hits), Some(studio));

    let named = "Gilbert O'Sullivan - Alone Again (Naturally)";
    let hits = [
        ("Alone Again (Original Mix)", 228_000),
        (named, 222_000),
        (
            "Gilbert O'Sullivan - Alone Again (Naturally) (Live 1972)",
            250_000,
        ),
    ];
    assert_eq!(best("Alone Again (Naturally)", 221_373, &hits), Some(named));
}

#[test]
fn a_hit_must_be_the_song_asked_for() {
    let one = |title, duration| best("Alone Again", 217_000, &[(title, duration)]);
    assert_eq!(one("Alone Again (Remix)", 217_000), None);
    assert_eq!(one("Gilbert O'Sullivan - Alone Again", 400_000), None);
    assert_eq!(one("Gilbert O'Sullivan - Clair", 217_000), None);
    // The search did not say how long it is.
    assert!(one("Gilbert O'Sullivan - Alone Again", 0).is_some());
    let live = "Alone Again (Live)";
    assert_eq!(best(live, 260_000, &[(live, 260_000)]), Some(live));
}

#[test]
fn youtube_names_are_tidied() {
    assert!(is_same_album("Himself", "himself"));
    assert!(!is_same_album(
        "Himself",
        "Himself Plays Gilbert O'Sullivan"
    ));
    let expected = (
        "Never Gonna Give You Up".to_owned(),
        "Rick Astley".to_owned(),
    );
    assert_eq!(
        normalize_youtube_track("Never Gonna Give You Up", "Rick Astley - Topic"),
        expected
    );
    let long = "Rick Astley - Never Gonna Give You Up (Official Video) (4K Remaster)";
    assert_eq!(normalize_youtube_track(long, "Rick Astley"), expected);
}

#[test]
fn youtube_addresses_are_for_music_or_for_video() {
    use super::youtube::{music_search_url, song_url, video_url};
    assert_eq!(
        music_search_url("Gilbert O'Sullivan - Alone Again"),
        "https://music.youtube.com/search?q=Gilbert%20O%27Sullivan%20-%20Alone%20Again"
    );
    assert_eq!(
        song_url("abcDEF12345"),
        "https://music.youtube.com/watch?v=abcDEF12345"
    );
    assert_eq!(
        video_url("abcDEF12345"),
        "https://www.youtube.com/watch?v=abcDEF12345"
    );
}

// Music videos.

fn hit(title: &str, seconds: i64, channel: &str) -> Candidate {
    Candidate {
        title: title.into(),
        duration: seconds * 1000,
        channel: channel.into(),
    }
}

fn pick(hits: &[Candidate]) -> Option<usize> {
    pick_best(hits, "Bad Guy", "Billie Eilish", 205_000)
}

#[test]
fn a_video_is_searched_for_by_its_plain_title() {
    for (title, artist, query) in [
        (
            "Bad Guy",
            " Billie Eilish ",
            "Billie Eilish Bad Guy official video",
        ),
        (
            "Bad Guy (feat. Justin Bieber) [Remastered]",
            "Billie Eilish",
            "Billie Eilish Bad Guy official video",
        ),
        (
            "(I Can't Get No) Satisfaction",
            "Billie Eilish",
            "Billie Eilish Satisfaction official video",
        ),
        (
            "(Untitled)",
            "Billie Eilish",
            "Billie Eilish (Untitled) official video",
        ),
        ("Bad Guy", "", "Bad Guy official video"),
    ] {
        assert_eq!(search_query(title, artist), query);
    }
}

#[test]
fn the_official_upload_on_the_artists_channel_wins() {
    let official = "Billie Eilish - Bad Guy (Official Video)";
    let hits = [
        hit(official, 205, "Music Mix"),
        hit(
            "Billie Eilish - bad guy (Official Music Video)",
            206,
            "Billie Eilish",
        ),
        hit("Billie Eilish - Bad Guy (Lyrics)", 195, "Billie Eilish"),
    ];
    assert_eq!(pick(&hits), Some(1));
    // Among equals the search's order decides.
    let twice = [
        hit(official, 205, "Billie Eilish"),
        hit(official, 205, "Billie Eilish"),
    ];
    assert_eq!(pick(&twice), Some(0));
    assert_eq!(pick(&[]), None);
    // Nothing but the channel and the length says this is the video.
    for channel in [
        "BillieEilishVEVO",
        "Billie Eilish Official",
        "Official Billie Eilish",
    ] {
        assert_eq!(pick(&[hit("Bad Guy", 205, channel)]), Some(0), "{channel}");
    }
}

#[test]
fn other_kinds_of_upload_are_turned_down() {
    for title in [
        "Billie Eilish - Bad Guy (Lyric Video)",
        "Billie Eilish - Bad Guy (Official Audio)",
        "Billie Eilish - Bad Guy (Live at Glastonbury) [Official Video]",
        "Billie Eilish - Bad Guy (Official Video) | REACTION",
        "Billie Eilish - Bad Guy (Official Video Teaser)",
        "Bad Guy - Billie Eilish (Cover) Official Video",
        "Billie Eilish - Bury a Friend (Official Video)",
    ] {
        assert_eq!(pick(&[hit(title, 205, "Billie Eilish")]), None, "{title}");
    }
    assert_eq!(
        pick(&[hit("Bad Guy (Official Video)", 205, "Some Band")]),
        None
    );
    // A word the video's own title uses is no reason.
    let live = hit("Oasis - Live Forever (Official Video)", 278, "Oasis");
    assert_eq!(
        pick_best(&[live], "Live Forever", "Oasis", 277_000),
        Some(0)
    );
}

#[test]
fn elsewhere_the_wording_and_length_must_both_be_right() {
    let official = "Billie Eilish - Bad Guy (Official Video)";
    assert_eq!(pick(&[hit(official, 210, "Interscope")]), Some(0));
    assert_eq!(
        pick(&[hit("Billie Eilish - Bad Guy", 205, "Music Mix")]),
        None
    );
    assert_eq!(pick(&[hit(official, 290, "Music Mix")]), None);
    // A clip, and a loop, on the artist's own channel.
    assert_eq!(pick(&[hit(official, 40, "Billie Eilish")]), None);
    assert_eq!(pick(&[hit(official, 3600, "Billie Eilish")]), None);
    // With no length known, the channel and wording are enough.
    let unknown = [hit(official, 0, "Billie Eilish")];
    assert_eq!(pick_best(&unknown, "Bad Guy", "Billie Eilish", 0), Some(0));
}

#[test]
fn one_artist_of_a_joint_credit_is_enough_whatever_the_accents() {
    let hits = [hit(
        "Beyonce - Deja Vu (Official Video) ft. Jay-Z",
        245,
        "Beyoncé",
    )];
    assert_eq!(
        pick_best(&hits, "Déjà Vu (feat. JAY-Z)", "Beyoncé & JAY-Z", 240_000),
        Some(0)
    );
}

// Covers.

const LASTING: &str = "https://is1-ssl.mzstatic.com/image/thumb/a/600x600bb.jpg";
const EXPIRING: &str =
    "https://store-030.blobstore.apple.com/sq/a?X-Amz-Expires=86400&X-Amz-Signature=x";
const SAVED: &str = "file:///C:/covers/a.img";

fn cover(album: &str, artist: &str, url: Option<&str>) -> CoverSource {
    CoverSource {
        album: album.into(),
        artist: artist.into(),
        artwork_url: url.map(Into::into),
    }
}

#[test]
fn a_cover_is_asked_for_in_the_size_it_is_shown_in() {
    let spotify = |size: &str| format!("https://i.scdn.co/image/ab67616d0000{size}00aa");
    assert_eq!(covers::of_size(&spotify("b273"), 32), Some(spotify("4851")));
    assert_eq!(
        covers::of_size(&spotify("b273"), 280),
        Some(spotify("1e02"))
    );
    assert_eq!(
        covers::of_size(&spotify("4851"), 900),
        Some(spotify("b273"))
    );
    assert_eq!(covers::of_size(&spotify("b273"), 600), None);
    let apple = "https://is1-ssl.mzstatic.com/image/thumb/a/64x64bb.jpg";
    assert_eq!(covers::of_size(LASTING, 40).as_deref(), Some(apple));
    // One that is small already stays, and so does one in another shape.
    assert_eq!(covers::of_size(apple, 300), None);
    assert_eq!(
        covers::of_size("https://a.mzstatic.com/a/640x360mv.jpg", 64),
        None
    );
    assert_eq!(covers::of_size(SAVED, 64), None);
    assert_eq!(
        covers::of_size("https://example.com/600x600bb.jpg", 64),
        None
    );
}

#[test]
fn a_signed_cover_does_not_last() {
    assert!(covers::lasts(LASTING) && covers::lasts(SAVED));
    assert!(!covers::lasts(EXPIRING) && !covers::lasts(""));
}

#[test]
fn a_song_takes_the_cover_of_its_album() {
    let songs = [
        cover("Record", "Main, Guest", None),
        cover("record ", "Main", Some(LASTING)),
        cover("Record", "Someone Else", Some(EXPIRING)),
        cover("", "Main", None),
    ];
    let filled = covers::fill(&songs, &HashMap::new());
    // Only what is new is given.
    let shown: Vec<_> = filled
        .iter()
        .zip(&songs)
        .map(|(filled, song)| filled.as_deref().or(song.artwork_url.as_deref()))
        .collect();
    assert_eq!(shown, [Some(LASTING), Some(LASTING), Some(EXPIRING), None]);

    let known = covers::covers_by_album(&[cover("Record", "Main", Some(SAVED))]);
    let known = known.into_iter().collect();
    let filled = covers::fill(&[cover("Record", "Main", Some(EXPIRING))], &known);
    assert_eq!(filled[0].as_deref(), Some(SAVED));
}

#[test]
fn albums_without_covers_are_listed_once_with_a_working_link_if_any() {
    let songs = [
        cover("One", "Main", None),
        cover("One", "Main", Some(EXPIRING)),
        cover("Two", "Main", Some(LASTING)),
        cover("Three", "Main", None),
    ];
    assert_eq!(covers::albums_without_covers(&songs), [1, 3]);
}

#[test]
fn a_cover_is_the_albums_or_another_editions_by_the_artist() {
    let other = "https://x/other.jpg";
    let edition = cover("Midnights (3am Edition)", "Taylor Swift", Some(other));
    let album = cover("Midnights", "Taylor Swift", Some(LASTING));
    let find = |results: &[CoverSource]| covers::cover_among(results, "Midnights", "Taylor Swift");
    assert_eq!(find(&[edition.clone(), album]).as_deref(), Some(LASTING));
    assert_eq!(find(&[edition]).as_deref(), Some(other));
    let tribute = cover("Midnights", "Lullaby Players", Some(LASTING));
    assert_eq!(find(&[tribute]), None);
    let hits = cover("Greatest Hits", "Queen", Some(LASTING));
    assert_eq!(covers::cover_among(&[hits], "Greatest Hits", ""), None);
}

// Deezer.

#[test]
fn deezer_is_asked_for_the_title_and_first_artist() {
    let url = |kind, title, artist| deezer::api_url(kind, title, artist);
    assert_eq!(
        url(DeezerKind::Track, "Say \"Hi\"", "Clean Bandit, Sean Paul & Anne-Marie"),
        "https://api.deezer.com/search/track?q=artist%3A%22Clean%20Bandit%22%20track%3A%22Say%20%20Hi%22&limit=10"
    );
    assert_eq!(
        url(DeezerKind::Album, "Hits", ""),
        "https://api.deezer.com/search/album?q=album%3A%22Hits%22&limit=10"
    );
    assert_eq!(
        url(DeezerKind::Artist, "Dua Lipa", ""),
        "https://api.deezer.com/search/artist?q=Dua%20Lipa&limit=10"
    );
}

#[test]
fn a_deezer_result_has_the_same_title_and_artist() {
    let songs = r#"{"data":[
  {"title":"Levitating (Remix)","link":"https://www.deezer.com/track/1","artist":{"name":"Dua Lipa"}},
  {"title":"Levitating","link":"https://www.deezer.com/track/2","artist":{"name":"Someone Else"}},
  {"title":"Levitating","link":"https://elsewhere.example/track/3","artist":{"name":"Dua Lipa"}},
  {"title":"levitating","link":"https://www.deezer.com/track/4","artist":{"name":"Dua Lipa"}}]}"#.as_bytes();
    let find = |title| deezer::find(songs, DeezerKind::Track, title, "Dua Lipa feat. DaBaby");
    assert_eq!(
        find("Levitating").as_deref(),
        Some("https://www.deezer.com/track/4")
    );
    assert_eq!(find("Physical"), None);
}

// Quality.

#[test]
fn a_video_is_as_tall_as_fills_the_screen() {
    for (width, height, limit) in [
        (1366, 768, 720),
        (1920, 1080, 1080),
        (1800, 1130, 1080),
        (2560, 1440, 1440),
        (3840, 2160, 2160),
        (1080, 1920, 720),
        (3440, 1440, 1440),
    ] {
        assert_eq!(screen_height_limit(width, height), Some(limit));
    }
    assert_eq!(
        format_selector("auto", 1920, 1080),
        "bestvideo[height<=?1080]+bestaudio/best[height<=?1080]/best"
    );
    // With no screen known the choice is left to yt-dlp.
    assert_eq!(format_selector("auto", 0, 0), "");
    assert!(format_selector("720", 3840, 2160).contains("height<=?720"));
    assert_eq!(format_selector("audio", 3840, 2160), "bestaudio/best");
}

#[test]
fn a_motion_cover_is_the_smallest_that_is_large_enough() {
    type Stream<'a> = (&'a str, &'a str, u32);
    let pick = |shown, streams: &[Stream<'_>]| {
        let list: String = streams
            .iter()
            .map(|(codec, size, rate)| {
                format!("#EXT-X-STREAM-INF:AVERAGE-BANDWIDTH=1,BANDWIDTH={rate},CODECS=\"{codec}\",RESOLUTION={size}\r\n{codec}-{size}-{rate}.m3u8\r\n")
            })
            .collect();
        let base = "https://example.com/art/master.m3u8";
        let url = pick_artwork_variant(&format!("#EXTM3U\n{list}"), base, shown)?;
        Some(url.replace("https://example.com/art/", ""))
    };
    let square = |size, rate| ("avc1", size, rate);
    for (shown, streams, picked) in [
        (
            640,
            vec![
                square("3840x3840", 9),
                square("768x768", 3),
                square("486x486", 1),
                square("1080x1080", 5),
            ],
            Some("avc1-768x768-3.m3u8"),
        ),
        (
            640,
            vec![square("270x270", 1), square("486x486", 2)],
            Some("avc1-486x486-2.m3u8"),
        ),
        (
            640,
            vec![("hvc1", "768x768", 3), square("1080x1080", 5)],
            Some("avc1-1080x1080-5.m3u8"),
        ),
        (
            640,
            vec![square("768x768", 3), square("768x768", 6)],
            Some("avc1-768x768-6.m3u8"),
        ),
        (
            320,
            vec![
                square("270x270", 1),
                square("408x408", 2),
                square("768x768", 3),
            ],
            Some("avc1-408x408-2.m3u8"),
        ),
        (640, vec![], None),
    ] {
        assert_eq!(pick(shown, &streams).as_deref(), picked);
    }
}
