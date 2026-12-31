use std::fs;
use std::sync::atomic::Ordering;

use serde_json::json;

use super::playing_tests::library_song;
use super::tests::{apple_session, run, spotify_session, Stage};
use super::*;
use crate::library::hub::HubSource;
use crate::library::{HubCatalog, HubKind, HubScope};

fn songs(ids: &[&str]) -> serde_json::Value {
    let songs: Vec<_> = ids
        .iter()
        .map(|id| library_song(id, "Album", Some("https://a.example/cover.jpg")))
        .collect();
    json!({ "data": songs, "meta": { "total": ids.len() } })
}

fn path_of(id: &str) -> String {
    format!("applemusic://song/{id}")
}

impl Stage {
    fn fuse(&self, is_on: bool) {
        let covers = self.folder.join("covers");
        self.client.fuse_library(is_on, covers);
    }

    fn fused_count(&self) -> usize {
        self.client
            .fused_songs()
            .iter()
            .map(|f| f.songs.len())
            .sum()
    }

    fn library_changes(&self) -> usize {
        self.world.library_changes.swap(0, Ordering::SeqCst)
    }
}

#[test]
fn the_library_joins_while_it_is_on_and_signed_in() {
    let stage = Stage::apple();
    stage.reply("me/library/songs", 200, songs(&["i.1", "i.2"]));
    stage.fuse(true);
    let status = stage.client.library_status();
    assert!(status.is_reading, "{status:?}");
    assert_eq!(stage.fused_count(), 0);

    stage.serve();
    let ready = LibraryStatus {
        provider: Some(Provider::AppleMusic),
        song_count: 2,
        ..LibraryStatus::default()
    };
    assert_eq!(stage.client.library_status(), ready);
    assert_eq!(stage.client.fused_providers(), [Provider::AppleMusic]);
    assert!(stage.library_changes() > 0);
    let details = stage.client.track_details(&path_of("i.1"));
    assert_eq!(details.expect("details").album, "Album");
    let cover = stage.client.library_cover(&path_of("i.2"));
    assert_eq!(cover.as_deref(), Some("https://a.example/cover.jpg"));

    stage.fuse(false);
    assert_eq!(stage.client.library_status(), LibraryStatus::default());
    assert_eq!((stage.fused_count(), stage.library_changes()), (0, 1));

    // Signing out forgets the songs, but not what those in the queue are called.
    stage.fuse(true);
    stage.serve();
    stage.client.sign_out(Provider::AppleMusic);
    assert_eq!(stage.fused_count(), 0);
    assert_eq!(stage.client.library_status(), LibraryStatus::default());
    assert!(!stage.folder.join("apple-music-library.json").exists());
    assert!(stage.client.known_song(&path_of("i.1")).is_some());
}

#[test]
fn the_saved_library_is_there_at_once_and_read_again_only_when_it_is_old() {
    let stage = Stage::apple();
    stage.reply("me/library/songs", 200, songs(&["i.1"]));
    stage.fuse(true);
    stage.serve();
    let asked = stage.asked("me/library/songs");

    let next = Stage::reopen(&stage);
    next.fuse(true);
    assert_eq!(next.fused_count(), 1);
    assert!(!next.client.library_status().is_reading);
    assert_eq!(next.asked("me/library/songs"), 0);
    assert_eq!(asked, 1);

    let file = stage.folder.join("apple-music-library.json");
    let text = fs::read_to_string(&file).expect("a library");
    fs::write(&file, text.replace("\"Format\":2", "\"Format\":1")).expect("write");
    let old = Stage::reopen(&stage);
    old.reply("me/library/songs", 200, songs(&["i.1"]));
    old.fuse(true);
    assert_eq!(old.fused_count(), 1);
    assert_eq!(old.library_changes(), 1);
    old.serve();
    assert_eq!(old.asked("me/library/songs"), 1);
    // Nothing in it is new, so the pages are left alone.
    assert_eq!(old.library_changes(), 0);
    assert!(!old.client.library_status().is_reading);
}

#[test]
fn a_read_that_fails_keeps_the_songs_there_are() {
    let stage = Stage::apple();
    stage.reply("me/library/songs", 200, songs(&["i.1"]));
    stage.fuse(true);
    stage.serve();
    for (status, body) in [(500, ""), (401, ""), (200, "<html>")] {
        stage.reply("me/library/songs", status, body);
        stage.client.sign_in(apple_session());
        stage.serve();
        let now = stage.client.library_status();
        assert!(now.read_failed && !now.is_reading, "{status} {now:?}");
        assert_eq!((now.song_count, stage.fused_count()), (1, 1));
    }
}

#[test]
fn signing_out_stops_a_read() {
    let stage = Stage::apple();
    stage.reply("me/library/songs", 200, songs(&["i.1"]));
    stage.fuse(true);
    stage.client.sign_out(Provider::AppleMusic);
    stage.serve();
    assert_eq!(stage.fused_count(), 0);
    assert_eq!(stage.client.library_status(), LibraryStatus::default());
    assert!(!stage.folder.join("apple-music-library.json").exists());

    // Another service's sign-in reads that one's.
    stage.client.sign_in(spotify_session());
    let status = stage.client.library_status();
    assert_eq!(status.provider, Some(Provider::Spotify));
    assert!(status.is_reading);
    stage.client.close();
    stage.serve();
    assert_eq!(stage.fused_count(), 0);
}

#[test]
fn only_the_last_of_several_reads_counts() {
    let stage = Stage::apple();
    stage.fuse(true);
    stage.client.sign_in(apple_session());
    stage.reply("me/library/songs", 200, songs(&["i.1", "i.2", "i.3"]));
    stage.serve();
    assert_eq!(stage.fused_count(), 3);
    assert!(!stage.client.library_status().is_reading);
}

#[test]
fn an_album_shares_one_download_of_its_cover() {
    let stage = Stage::new();
    let details = |url: &str| TrackDetails {
        title: "Song".into(),
        artwork_url: Some(url.into()),
        ..TrackDetails::default()
    };
    for path in ["https://y/1", "https://y/2"] {
        let details = details("https://a.example/1.jpg");
        stage.client.set_track_details(path, details);
    }
    stage.reply("a.example", 200, "picture");
    assert!(stage.client.ready_artwork("https://y/1").is_none());
    let picture = run!(stage, |client| client.track_artwork("https://y/1"));
    assert_eq!(picture.expect("a picture").as_slice(), b"picture");
    assert!(stage.client.ready_artwork("https://y/2").is_some());
    let picture = run!(stage, |client| client.track_artwork("https://y/2"));
    assert!(picture.is_some());
    assert_eq!(stage.asked("a.example"), 1);

    // One that failed is tried again, and one kept with the library is read from there.
    let gone = details("https://b.example/2.jpg");
    stage.client.set_track_details("https://y/3", gone);
    for _ in 0..2 {
        let none = run!(stage, |client| client.track_artwork("https://y/3"));
        assert!(none.is_none());
    }
    assert_eq!(stage.asked("b.example"), 2);
    fs::create_dir_all(&stage.folder).expect("folder");
    let file = stage.folder.join("ü 1.img");
    fs::write(&file, "kept").expect("write");
    let url = url::Url::from_file_path(&file).expect("url");
    let kept = details(url.as_str());
    stage.client.set_track_details("https://y/4", kept);
    let picture = run!(stage, |client| client.track_artwork("https://y/4"));
    assert_eq!(picture.expect("a picture").as_slice(), b"kept");
    let none = run!(stage, |client| client.track_artwork("https://y/unknown"));
    assert!(none.is_none());
}

#[test]
fn a_song_is_known_by_what_was_noted_last() {
    let stage = Stage::apple();
    stage.reply("me/library/songs", 200, songs(&["i.1"]));
    stage.fuse(true);
    stage.serve();
    let paths = ["C:\\a.mp3".to_owned(), path_of("i.1")];
    let known = |stage: &Stage| stage.client.known_apple_song(&paths).expect("a song");
    assert_eq!(known(&stage).title, "i.1");
    let better = TrackDetails {
        title: "Better".into(),
        ..TrackDetails::default()
    };
    stage.client.set_track_details(&path_of("i.1"), better);
    assert_eq!(known(&stage).title, "Better");
}

#[test]
fn the_pages_show_streamed_songs_with_their_covers() {
    let stage = Stage::apple();
    stage.reply("me/library/songs", 200, songs(&["i.1", "i.2"]));
    stage.fuse(true);
    stage.serve();
    let fused = stage.client.fused_songs();
    let lists = [(fused[0].provider, &fused[0].songs[..])];
    let catalog = HubCatalog::fused(Vec::new(), &lists, &[path_of("i.2").to_uppercase()]);
    let albums = catalog.entries(HubKind::Albums);
    assert_eq!(albums[0].paths, [path_of("i.1")]);
    assert_eq!(
        albums[0].artwork_url.as_deref(),
        Some("https://a.example/cover.jpg")
    );
    let count = |source| {
        let scope = HubScope {
            source: Some(source),
            ..HubScope::default()
        };
        catalog.scoped(HubKind::Songs, &scope).len()
    };
    assert_eq!(
        (count(HubSource::Local), count(HubSource::Streaming)),
        (0, 1)
    );
}

#[test]
fn the_libraries_of_two_services_are_there_at_once() {
    let stage = Stage::apple();
    stage.reply("me/library/songs", 200, songs(&["i.1"]));
    stage.reply(
        "pathfinder",
        200,
        json!({ "data": { "me": { "library": { "tracks": {
        "totalCount": 1,
        "items": [{ "track": { "_uri": "spotify:track:4cOdK2wGLETKBW3PvgPWqT", "data": {
            "name": "Theirs", "albumOfTrack": { "name": "Album" },
        } } }],
    } } } } }),
    );
    stage.fuse(true);
    stage.client.sign_in(spotify_session());
    stage.serve();
    let services = [Provider::AppleMusic, Provider::Spotify];
    assert_eq!(stage.client.fused_providers(), services);
    assert_eq!(stage.fused_count(), 2);
    assert_eq!(stage.client.library_statuses().len(), 2);
    assert!(stage.folder.join("spotify-library.json").exists());

    stage.library_changes();
    stage.client.put_first(Some(Provider::Spotify));
    assert_eq!(stage.client.fused_providers()[0], Provider::Spotify);
    assert_eq!(stage.library_changes(), 1);
    // The songs of the other stay.
    stage.client.sign_out(Provider::Spotify);
    assert_eq!(stage.client.fused_providers(), [Provider::AppleMusic]);
    assert!(stage.folder.join("apple-music-library.json").exists());
}

#[test]
fn a_library_saved_while_there_was_only_one_moves_to_its_own_file() {
    let stage = Stage::apple();
    stage.reply("me/library/songs", 200, songs(&["i.1"]));
    stage.fuse(true);
    stage.serve();
    let own = stage.folder.join("apple-music-library.json");
    let only = stage.folder.join("streaming-library.json");
    fs::rename(&own, &only).expect("rename");
    let next = Stage::reopen(&stage);
    next.reply("me/library/songs", 200, songs(&["i.1", "i.2"]));
    next.fuse(true);
    assert_eq!(next.fused_count(), 1);
    next.client.sign_in(apple_session());
    next.serve();
    assert_eq!(next.fused_count(), 2);
    assert!(own.exists() && !only.exists());
}
