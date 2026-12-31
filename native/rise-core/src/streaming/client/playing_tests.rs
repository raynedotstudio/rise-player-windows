//! What plays an item, Apple's public pages, and the saved library.

use std::fs;
use std::path::PathBuf;
use std::sync::{Arc, Mutex};

use serde_json::json;

use super::saved_library::LibraryProgress;
use super::tests::{run, Stage};
use super::*;
use crate::streaming::yt_dlp::YtDlp;

type Runs = Arc<Mutex<Vec<String>>>;

/// A stage whose yt-dlp prints what `answer` gives for its arguments.
fn with_yt_dlp(answer: impl Fn(&str) -> Option<String> + Send + Sync + 'static) -> (Stage, Runs) {
    let runs = Runs::default();
    let seen = Arc::clone(&runs);
    let stage = Stage::with(|folder| {
        YtDlp::fake(
            folder,
            Arc::new(move |_, args, _| {
                let args = args.join(" ");
                lock(&seen).push(args.clone());
                answer(&args).ok_or_else(|| "yt-dlp failed (1): no".to_owned())
            }),
        )
    });
    (stage, runs)
}

fn song() -> Track {
    Track {
        title: "Song".into(),
        artist: "Band".into(),
        album: "Record".into(),
        duration: 200_000,
        preview_url: Some("https://p/clip.m4a".into()),
        ..Track::default()
    }
}

#[test]
fn a_broadcast_without_a_name_shows_as_its_station() {
    let (stage, _) = with_yt_dlp(hits);
    let named = |title: &str, artist: &str, url: &str| TrackDetails {
        title: title.into(),
        artist: artist.into(),
        artwork_url: Some(url.into()),
        ..TrackDetails::default()
    };
    let (station, path) = (
        named("Radio", "Host", "https://p/radio"),
        "applemusic://station/1",
    );
    stage.client.set_track_details(path, station.clone());
    let nameless = named(" ", "", "");
    assert_eq!(stage.client.note_station_song(path, nameless), station);
    let song = named("Song", "Band", "https://p/song");
    assert_eq!(stage.client.note_station_song(path, song.clone()), song);
    assert_eq!(stage.client.track_details(path), Some(song));
}

#[test]
fn an_item_is_named_before_it_is_played() {
    let (stage, _) = with_yt_dlp(hits);
    let client = &stage.client;
    let linked = client.song(SONG_LINK);
    assert!(!linked.title.is_empty() && !linked.needs_reading);
    let noted = TrackDetails {
        title: "Song".into(),
        artwork_url: Some("https://p/cover".into()),
        ..TrackDetails::default()
    };
    client.set_track_details(SONG_LINK, noted);
    let opening = client.opening_details(SONG_LINK).expect("details");
    assert_eq!(opening.song, client.song(SONG_LINK));
    assert_eq!(opening.song.title, "Song");
    assert!(opening.is_stream && !opening.is_video);
    let video = client.opening_details("https://www.youtube.com/watch?v=AAAAAAAAAAA");
    assert!(video.is_some_and(|it| it.is_video));
    assert!(client.opening_details("cdda://1").is_none());
    assert!(!client.song("cdda://1").needs_reading);

    let film = client.opening_details("C:/Films/Film.mkv").expect("film");
    assert_eq!(
        (film.song.title.as_str(), film.is_video),
        ("Film.mkv", true)
    );

    // A file is only shown while it opens when it was read before.
    let file = std::env::temp_dir().join(format!("rise named {}.mp3", std::process::id()));
    fs::write(&file, b"no tags").expect("file");
    let path = file.to_string_lossy().into_owned();
    assert!(client.song(&path).needs_reading);
    assert_eq!(client.opening_details(&path), None);
    let read = client.read_song(&path);
    assert!(read.title.starts_with("rise named"));
    assert_eq!(client.song(&path), read);
    let opening = client.opening_details(&path).expect("read before");
    assert!(!opening.is_video && !opening.is_stream);
    client.forget_song(&path);
    assert!(client.song(&path).needs_reading);
    let _ = fs::remove_file(&file);
}

const HIT: &str = r#"{"id":"AAAAAAAAAAA","title":"Song","duration":200,"channel":"Band"}"#;
const SONG_LINK: &str = "https://music.youtube.com/watch?v=AAAAAAAAAAA";

fn hits(args: &str) -> Option<String> {
    args.contains("ytsearch3:Band - Song")
        .then(|| HIT.to_owned())
}

#[test]
fn a_song_plays_from_the_best_place_there_is() {
    let (stage, runs) = with_yt_dlp(hits);
    let mut track = song();
    track.spotify_id = Some("0123456789012345678901".into());
    track.apple_music_id = Some("1440".into());

    // Nobody is signed in, so it plays from YouTube Music, and is searched for only once.
    for _ in 0..2 {
        let played = track.clone();
        let path = run!(stage, |client| client.playable(played));
        assert_eq!(path.as_deref(), Some(SONG_LINK));
    }
    assert_eq!(lock(&runs).len(), 1);

    stage.client.sign_in(Session {
        provider: Provider::Spotify,
        access_token: "t".into(),
        secondary_token: None,
        storefront: None,
        expires_at: None,
    });
    let played = track.clone();
    let path = run!(stage, |client| client.playable(played)).expect("a path");
    assert_eq!(path, "spotify:track:0123456789012345678901");
    let next = run!(stage, |client| client.fallback(&path, None));
    assert_eq!(next.as_deref(), Some(SONG_LINK));
    let refusal = json!({ "type": "unavailable", "message": "No Premium." });
    let page = "https://open.spotify.com/";
    stage
        .client
        .player_message(Provider::Spotify, page, &refusal);
    let played = track.clone();
    let path = run!(stage, |client| client.playable(played));
    assert_eq!(path.as_deref(), Some(SONG_LINK));

    track.library_path = Some("C:/own.flac".into());
    let path = run!(stage, |client| client.playable(track));
    assert_eq!(path.as_deref(), Some("C:/own.flac"));
}

#[test]
fn a_song_plays_on_the_service_to_stream_with_when_that_has_it() {
    const SPOTIFY: &str = "spotify:track:0123456789012345678901";
    const APPLE: &str = "applemusic://song/7";
    let stage = Stage::apple();
    stage.client.sign_in(super::tests::spotify_session());
    let found = |name: &str, ms: i64| {
        json!({ "results": { "songs": { "data": [{ "id": "7", "type": "songs", "attributes": {
            "name": name, "artistName": "Band", "albumName": "Record", "durationInMillis": ms,
            "playParams": { "id": "7", "kind": "song" }
        } }] } } })
    };
    stage
        .reply("search?", 200, found("Another", 200_000))
        .reply("term=Song", 200, found("Song", 201_000));
    let from_spotify = |title: &str, id: &str| Track {
        title: title.into(),
        spotify_id: Some(id.into()),
        ..song()
    };
    let plays = |track: Track| run!(stage, |client| client.playable(track));

    let track = from_spotify("Song", "0123456789012345678901");
    assert_eq!(plays(track.clone()).as_deref(), Some(SPOTIFY));
    assert_eq!(stage.asked("search?"), 0);

    stage.client.put_first(Some(Provider::AppleMusic));
    for _ in 0..2 {
        assert_eq!(plays(track.clone()).as_deref(), Some(APPLE));
    }
    assert_eq!(stage.asked("search?"), 1);
    // Its own service is left when the other one cannot play it after all.
    let next = run!(stage, |client| client.fallback(APPLE, None));
    assert_eq!(next.as_deref(), Some(SPOTIFY));

    let rare = from_spotify("Rare", "1123456789012345678901");
    let own = "spotify:track:1123456789012345678901";
    assert_eq!(plays(rare).as_deref(), Some(own));
    let asked = stage.asked("search?");
    let episode = from_spotify("Song", "episode:0123456789012345678901");
    let own = "spotify:episode:0123456789012345678901";
    assert_eq!(plays(episode).as_deref(), Some(own));
    let on_apple = Track {
        apple_music_id: Some("9".into()),
        ..song()
    };
    assert_eq!(plays(on_apple).as_deref(), Some("applemusic://song/9"));
    assert_eq!(stage.asked("search?"), asked);
}

#[test]
fn a_list_starts_with_the_first_song_that_plays() {
    let stage = Stage::new();
    let clip = Track {
        is_video: true,
        ..song()
    };
    let own = Track {
        library_path: Some("C:/own.flac".into()),
        ..song()
    };
    let nothing = Track::default();
    let list = vec![clip.clone(), nothing.clone(), own.clone()];
    let first = run!(stage, |client| client.first_playable(list, 1)).expect("a song");
    assert_eq!(
        (first.place, first.path.as_str()),
        (0, "https://p/clip.m4a")
    );
    let noted = stage.client.track_details(&first.path).expect("details");
    assert!(noted.is_video_preview);
    assert_eq!((noted.title.as_str(), noted.duration), ("Song", 200_000));

    let list = vec![nothing.clone(), own, clip];
    let paths = run!(stage, |client| client.playables(list));
    let expected = [None, Some("C:/own.flac"), Some("https://p/clip.m4a")];
    assert_eq!(
        paths.iter().map(Option::as_deref).collect::<Vec<_>>(),
        expected
    );
    // The library knows its own songs.
    assert_eq!(stage.client.track_details("C:/own.flac"), None);
    let none = run!(stage, |client| client.first_playable(vec![nothing], 0));
    assert_eq!(none, None);
}

#[test]
fn a_song_from_an_earlier_queue_is_found_by_its_name() {
    let (stage, _) = with_yt_dlp(hits);
    let path = "applemusic://song/1440";
    assert_eq!(run!(stage, |client| client.fallback(path, None)), None);
    let known = KnownSong {
        title: "Song".into(),
        artist: "Band".into(),
        album: String::new(),
    };
    let found = run!(stage, |client| client.fallback(path, Some(known)));
    // The length is not known, so any upload of it will do.
    assert_eq!(found.as_deref(), Some(SONG_LINK));
}

#[test]
fn a_match_is_saved_until_it_plays_no_more() {
    let (stage, runs) = with_yt_dlp(hits);
    let track = song();
    let played = track.clone();
    run!(stage, |client| client.playable(played));

    // The next session needs no search.
    let next = Client::with_yt_dlp(
        stage.folder.clone(),
        stage.folder.join("cache"),
        Box::new(Silent),
        YtDlp::fake(
            stage.folder.join("cache").join("yt-dlp"),
            Arc::new(|_, args, _| {
                assert!(args.iter().any(|arg| arg == "bestaudio/best"), "{args:?}");
                Err("gone".into())
            }),
        ),
    );
    let (client, played) = (Arc::clone(&next), track.clone());
    let path = stage.run(async move { client.playable(played).await });
    assert_eq!(path.as_deref(), Some(SONG_LINK));
    assert_eq!(lock(&runs).len(), 1);

    let client = Arc::clone(&next);
    let stream = stage.run(async move { client.direct_stream(SONG_LINK, true).await });
    assert_eq!(stream, None);
    let saved = fs::read_to_string(stage.folder.join("cache").join("streaming-matches.json"));
    assert_eq!(saved.expect("the file"), "{}");
}

struct Silent;

impl Shell for Silent {
    fn soloist_order(&self, _: u64, _: &SoloistOrder) {}
    fn send(&self, _: u64, _: &Request) {}
    fn wait(&self, _: u64, _: u64) {}
    fn abandon(&self, _: u64) {}
    fn protect(&self, plain: &[u8]) -> Option<Vec<u8>> {
        Some(plain.to_vec())
    }
    fn unprotect(&self, secret: &[u8]) -> Option<Vec<u8>> {
        Some(secret.to_vec())
    }
    fn session_changed(&self, _: Provider) {}
    fn library_changed(&self) {}
    fn library_status_changed(&self) {}
    fn player_order(&self, _: u64, _: Provider, _: &Order) {}
    fn channel_order(&self, _: &ChannelOrder) {}
    fn player_event(&self, _: Provider, _: &PlayerEvent) {}
    fn log(&self, _: &str) {}
}

#[test]
fn the_official_album_has_a_song_the_search_missed() {
    let (stage, runs) = with_yt_dlp(|args| {
        Some(if args.contains("ytsearch3") {
            String::new()
        } else if args.contains("/search?q=") {
            r#"{"id":"MPRE1","title":"Record","url":"https://music.youtube.com/browse/MPRE1"}"#
                .into()
        } else {
            r#"{"id":"BBBBBBBBBBB","title":"song","playlist_title":"Album - Record"}"#.into()
        })
    });
    let path = run!(stage, |client| client.playable(song()));
    assert_eq!(
        path.as_deref(),
        Some("https://music.youtube.com/watch?v=BBBBBBBBBBB")
    );
    assert_eq!(lock(&runs).len(), 3);
    let start = lock(&runs)[0].clone();
    assert!(start.starts_with("--no-config --cache-dir "), "{start}");
}

#[test]
fn a_video_plays_from_its_upload_or_else_its_preview() {
    let (stage, runs) = with_yt_dlp(|args| {
        args.contains("Band Song official video").then(|| {
            r#"{"id":"VVVVVVVVVVV","title":"Band - Song (Official Video)","duration":205,"channel":"BandVEVO"}"#.into()
        })
    });
    let video = Track {
        is_video: true,
        ..song()
    };
    let played = video.clone();
    let path = run!(stage, |client| client.playable(played));
    assert_eq!(
        path.as_deref(),
        Some("https://www.youtube.com/watch?v=VVVVVVVVVVV")
    );
    let other = Track {
        title: "Other".into(),
        ..video
    };
    // A search that could not run is tried again.
    for count in 2..4 {
        let played = other.clone();
        let path = run!(stage, |client| client.playable(played));
        assert_eq!(path.as_deref(), Some("https://p/clip.m4a"));
        assert_eq!(lock(&runs).len(), count);
    }
    assert!(stage.log().contains("yt-dlp failed (1): no"));
}

#[test]
fn a_stream_is_extracted_once_and_again_after_it_failed() {
    let (stage, runs) =
        with_yt_dlp(|_| Some("https://r1.googlevideo.com/play?x=1\tAgent\n".into()));
    assert_eq!(stage.client.ready_stream(SONG_LINK), None);
    let stream = run!(stage, |client| client.direct_stream(SONG_LINK, false)).expect("a stream");
    assert_eq!(stream.user_agent.as_deref(), Some("Agent"));
    assert_eq!(stage.client.ready_stream(SONG_LINK), Some(stream));
    run!(stage, |client| client.direct_stream(SONG_LINK, true));
    assert_eq!(lock(&runs).len(), 1);
    stage.client.forget_stream(SONG_LINK);
    run!(stage, |client| client.direct_stream(SONG_LINK, true));
    assert_eq!(lock(&runs).len(), 2);
}

#[test]
fn a_link_is_named_by_apple_music_first() {
    let (stage, runs) = with_yt_dlp(|_| Some("Title\tBand\tNA\thttps://p/1\n".into()));
    stage.reply(
        "oembed",
        200,
        json!({ "title": "Band - Song (Official Audio)", "author_name": "Band", "thumbnail_url": "https://t" }),
    );
    let info = run!(stage, |client| client.stream_info(SONG_LINK)).expect("info");
    assert_eq!(
        (info.title.as_str(), info.artist.as_str()),
        ("Song", "Band")
    );
    assert_eq!(info.artwork_url.as_deref(), Some("https://t"));
    assert!(lock(&runs).is_empty());

    let other = "https://youtu.be/BBBBBBBBBBB";
    stage.reply("oembed", 404, "");
    let info = run!(stage, |client| client.stream_info(other)).expect("info");
    assert_eq!((info.title.as_str(), info.album.as_str()), ("Title", ""));
    let elsewhere = run!(stage, |client| client.stream_info("https://example.com/x"));
    assert_eq!(elsewhere, None);
}

#[test]
fn streams_are_checked_before_they_are_opened() {
    let stage = Stage::new();
    let open = |url: &'static str| run!(stage, |client| client.open_stream(url));

    let file = "https://cdn.example/song.mp3";
    assert_eq!(open(file).media_url, file);
    assert_eq!(stage.asked("cdn.example"), 0);

    stage.reply("live.m3u8", 200, "#EXTM3U\n#EXT-X-KEY:METHOD=SAMPLE-AES");
    let live = open("https://cdn.example/live.m3u8");
    assert_eq!(live.failure, Some(StreamFailure::Protected));

    stage.reply("gone.m3u8", 404, "");
    let gone = open("https://cdn.example/gone.m3u8");
    assert_eq!(gone.failure, Some(StreamFailure::Refused(404)));
    // A failure is not kept.
    stage.reply("gone.m3u8", 200, "#EXTM3U");
    assert_eq!(open("https://cdn.example/gone.m3u8").failure, None);
    let asked = stage.asked("gone.m3u8");
    open("https://cdn.example/gone.m3u8");
    assert_eq!(stage.asked("gone.m3u8"), asked);

    let nobody = open("https://nobody.example/a.mpd");
    assert_eq!(nobody.failure, Some(StreamFailure::Unreachable));

    stage.reply(
        "a.ism/Manifest",
        200,
        r#"<SmoothStreamingMedia Duration="10"><StreamIndex Type="audio" Url="u"/></SmoothStreamingMedia>"#,
    );
    let smooth = open("https://cdn.example/a.ism/Manifest");
    let dash = fs::read_to_string(&smooth.media_url).expect("the manifest");
    assert!(dash.contains("<BaseURL>https://cdn.example/a.ism/</BaseURL>"));
    let _ = fs::remove_file(smooth.media_url);
}

#[test]
fn a_web_page_is_searched_for_its_media() {
    let stage = Stage::new();
    let url = "https://radio.example/listen";
    let (_, answer) = {
        let client = Arc::clone(&stage.client);
        stage.start(async move { client.open_stream(url).await })
    };
    let request = lock(&stage.world.asked)[0].clone();
    assert_eq!(request.only_types, ["xml", "sstr", "html"]);
    stage.client.answer(
        1,
        Response {
            status: 200,
            body: br#"<video src="live.mp3">"#.to_vec(),
            url: "https://www.radio.example/en/listen".into(),
            media_type: "text/html".into(),
        },
    );
    let opened = lock(&answer).take().expect("an answer");
    assert_eq!(opened.media_url, "https://www.radio.example/en/live.mp3");
    assert_eq!(
        opened.referer_url.as_deref(),
        Some("https://www.radio.example/en/listen")
    );
}

fn artist_page(photo: Option<&str>) -> String {
    let artwork = photo.map(|url| json!({ "url": url }));
    let data = json!([{ "data": { "sections": [
        { "itemKind": "artistDetailHeader", "items": [{ "artwork": { "dictionary": artwork } }] }
    ] } }]);
    format!(r#"<script id="serialized-server-data">{data}</script>"#)
}

fn results(name: &str, link: &str, found: &[(&str, &str)]) -> String {
    let results: Vec<_> = found
        .iter()
        .map(|(title, url)| json!({ name: title, link: url }))
        .collect();
    json!({ "results": results }).to_string()
}

#[test]
fn a_page_is_kept_on_disk_and_a_missing_artist_is_not() {
    let stage = Stage::new();
    let folder = stage.folder.join("pages");
    let artists = [("Other", "https://m/0"), ("band ", "https://m/1")];
    stage.reply(
        "entity=musicArtist",
        200,
        results("artistName", "artistLinkUrl", &artists),
    );
    stage.reply("https://m/1", 200, artist_page(None));
    let read = |name: &'static str| {
        let folder = Some(folder.clone());
        run!(stage, |client| client.artist_page(
            name,
            None,
            Priority::List,
            folder
        ))
    };
    assert!(read("Band").is_some());
    assert_eq!(stage.asked("https://m/0"), 0);
    let url = run!(stage, |client| client.artist_url("Band"));
    assert_eq!(url.as_deref(), Some("https://m/1"));

    let nobody = read("Nobody").expect("an empty page");
    assert_eq!(*nobody, Page::default());

    // Offline there is no page, unless it is on disk.
    stage.reply("entity=musicArtist", 0, "");
    assert_eq!(read("Somebody"), None);
}

#[test]
fn a_kept_page_and_picture_need_no_request() {
    let stage = Stage::new();
    let (pages, pictures) = (stage.folder.join("pages"), stage.folder.join("artists"));
    let page = Page {
        photo_template: Some("https://i/{w}x{h}{c}.{f}".into()),
        ..Page::default()
    };
    let name = format!("{}.json", crate::files::name_for("artist\nband"));
    let json = serde_json::to_vec(&page).expect("json");
    crate::files::write_whole(&pages.join(name), &json).expect("write");
    stage.reply("https://i/1050x1050cc.jpg", 200, "picture");

    for _ in 0..2 {
        let (pages, pictures) = (Some(pages.clone()), pictures.clone());
        let file = run!(stage, |client| client.artist_picture(
            "Band",
            Picture::Photo,
            None,
            Priority::List,
            pictures,
            pages
        ));
        assert_eq!(fs::read(file.expect("a file")).expect("read"), b"picture");
        stage.client.forget_pages();
    }
    assert_eq!(lock(&stage.world.asked).len(), 1);
}

#[test]
fn a_cover_is_fetched_once_for_its_small_copy() {
    let stage = Stage::new();
    let small = stage.folder.join("small");
    let cover = |address: &str| {
        let (address, small) = (address.to_owned(), small.clone());
        run!(stage, |client| client.small_cover(&address, 80, small))
    };
    stage.reply("https://i/cover.jpg", 200, "picture");
    let first = cover("https://i/cover.jpg").expect("a file");
    assert_eq!(fs::read(&first).expect("read"), b"picture");
    assert_eq!(cover("https://i/cover.jpg").as_ref(), Some(&first));
    assert_eq!(lock(&stage.world.asked).len(), 1);

    // One in a file that is small already is shown from there.
    assert_eq!(cover(&first.to_string_lossy()), Some(first));
    assert_eq!(cover("nowhere"), None);
}

pub(super) fn library_song(id: &str, album: &str, artwork: Option<&str>) -> serde_json::Value {
    json!({ "id": id, "type": "library-songs", "attributes": {
        "name": id, "artistName": "Band", "albumName": album,
        "artwork": artwork.map(|url| json!({ "url": url, "width": 600, "height": 600 })) } })
}

#[test]
fn the_library_is_saved_with_covers_that_last() {
    let stage = Stage::apple();
    let covers = stage.folder.join("artwork");
    let expiring = "https://store-1.blobstore.apple.com/a?X-Amz-Expires=1";
    stage.reply(
        "me/library/songs",
        200,
        json!({ "data": [library_song("i.1", "Mine", Some(expiring)), library_song("i.2", "Bare", None)] }),
    );
    stage.reply("blobstore", 200, "picture");
    let steps = Arc::new(Mutex::new(Vec::new()));
    let (seen, folder) = (Arc::clone(&steps), covers.clone());
    let songs = run!(stage, |client| client.refresh_library(
        Provider::AppleMusic,
        folder,
        move |step| lock(&seen).push(match step {
            LibraryProgress::Read { count, .. } => count,
            LibraryProgress::Songs { songs } => songs.len() * 100,
        })
    ));
    let songs = songs.expect("no failure").expect("songs");
    assert_eq!(*lock(&steps), [2, 200]);
    let cover = songs[0].artwork_url.clone().expect("a cover");
    assert!(cover.starts_with("file:"), "{cover}");
    assert_eq!(songs[1].artwork_url, None);

    let saved = stage
        .client
        .saved_library(Provider::AppleMusic)
        .expect("a library");
    assert_eq!((saved.songs, saved.is_outdated), (songs, false));

    // Clearing the artwork means looking again.
    fs::remove_dir_all(&covers).expect("remove");
    let saved = stage
        .client
        .saved_library(Provider::AppleMusic)
        .expect("a library");
    assert!(saved.is_outdated && saved.songs[0].artwork_url.is_none());

    stage.client.forget_library(Provider::Spotify);
    assert!(stage.client.saved_library(Provider::AppleMusic).is_some());
    stage.client.forget_library(Provider::AppleMusic);
    assert_eq!(stage.client.saved_library(Provider::AppleMusic), None);
}

#[test]
fn a_library_forgotten_while_it_is_read_is_not_saved() {
    let stage = Stage::apple();
    let songs = json!({ "data": [library_song("i.1", "Mine", None)] });
    stage.reply("me/library/songs", 200, songs);
    let (client, folder) = (Arc::clone(&stage.client), PathBuf::from("unused"));
    let (_, answer) = stage.start(async move {
        client
            .refresh_library(Provider::AppleMusic, folder, |_| {})
            .await
    });
    stage.client.forget_library(Provider::AppleMusic);
    stage.serve();
    assert!(lock(&answer).take().is_some());
    assert_eq!(stage.client.saved_library(Provider::AppleMusic), None);
}

#[test]
fn a_library_saved_by_a_released_version_is_read() {
    let stage = Stage::apple();
    let released = r#"{"Provider":0,"FetchedAt":"2020-12-22T10:20:59.4682628+00:00","Songs":[{"Path":"applemusic://song/i.1","Title":"One","Album":"A","Artist":"B","Genre":"","Year":0,"TrackNumber":13,"DurationMs":331207,"AddedMs":0,"ArtworkUrl":null}],"Format":2,"Coverless":["x"],"CoverlessUntil":"2020-01-01T00:00:00+00:00"}"#;
    fs::create_dir_all(&stage.folder).expect("folder");
    fs::write(stage.folder.join("streaming-library.json"), released).expect("write");
    let saved = stage
        .client
        .saved_library(Provider::AppleMusic)
        .expect("a library");
    assert_eq!(saved.songs[0].track_number, 13);
    assert!(saved.is_outdated);
}

#[test]
fn a_disc_is_looked_up_once() {
    let stage = Stage::new();
    stage.reply(
        "discid/abc",
        200,
        json!({ "releases": [{ "id": "r", "title": "Disc", "media": [
            { "track-count": 1, "discs": [{ "id": "abc" }], "tracks": [{ "title": "One" }] }] }] }),
    );
    for _ in 0..2 {
        let release = run!(stage, |client| client.disc_release("abc", 1));
        assert_eq!(release.expect("a release").title, "Disc");
    }
    assert_eq!(stage.asked("discid"), 1);
}
