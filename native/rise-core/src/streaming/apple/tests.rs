//! What Apple's responses, pages and links are read as.

use super::link::{self, Link, LinkKind};
use super::*;
use crate::streaming::model::{
    ArtistRef, CardSize, CatalogAlbum, Item, ItemKind, Provider, SectionLayout, Track,
};

fn album(id: &str, title: &str, artist: &str, url: &str, year: u32, songs: i32) -> CatalogAlbum {
    CatalogAlbum {
        id: id.into(),
        title: title.into(),
        artist: artist.into(),
        url: url.into(),
        artwork_url: Some("https://a/600x600bb.jpg".into()),
        year,
        track_count: songs,
        is_single: false,
        is_clean: false,
    }
}

fn artist(id: &str, name: &str) -> ArtistRef {
    ArtistRef {
        provider: Provider::AppleMusic,
        id: id.into(),
        name: name.into(),
    }
}

fn song(id: &str, title: &str, artist: &str, album: &str, seconds: i64) -> Track {
    Track {
        title: title.into(),
        artist: artist.into(),
        album: album.into(),
        duration: seconds * 1000,
        apple_music_id: Some(id.into()),
        ..Track::default()
    }
}

fn titles(items: &[Item]) -> Vec<&str> {
    items.iter().map(|item| item.title.as_str()).collect()
}

// Songs, playlists and stations.

#[test]
fn a_page_of_songs_names_the_next() {
    let page = api::parse_tracks(
        r#"{
  "next": "/v1/catalog/us/playlists/pl.abc/tracks?offset=100",
  "data": [
    {
      "id": "1499378115",
      "type": "songs",
      "attributes": {
        "name": "Alone Again",
        "artistName": "The Weeknd",
        "albumName": "After Hours",
        "durationInMillis": 250051,
        "artwork": { "url": "https://is1-ssl.mzstatic.com/image/{w}x{h}bb.jpg" },
        "previews": [ { "url": "https://audio.example/preview.m4a" } ],
        "playParams": { "id": "1499378115", "kind": "song" }
      }
    }
  ]
}"#
        .as_bytes(),
    );
    assert_eq!(
        page.next.as_deref(),
        Some("/v1/catalog/us/playlists/pl.abc/tracks?offset=100")
    );
    let [track] = page.tracks.as_slice() else {
        panic!("one song")
    };
    assert_eq!(
        (
            track.title.as_str(),
            track.artist.as_str(),
            track.album.as_str()
        ),
        ("Alone Again", "The Weeknd", "After Hours")
    );
    assert_eq!(track.apple_music_id.as_deref(), Some("1499378115"));
    assert_eq!(
        track.artwork_url.as_deref(),
        Some("https://is1-ssl.mzstatic.com/image/600x600bb.jpg")
    );
    assert_eq!(
        track.preview_url.as_deref(),
        Some("https://audio.example/preview.m4a")
    );
    assert_eq!(track.duration, 250_051);
}

#[test]
fn a_song_plays_by_its_catalogue_id_or_else_its_own() {
    let id = |json: &str| {
        api::parse_tracks(json.as_bytes()).tracks[0]
            .apple_music_id
            .clone()
    };
    let of_library = r#"{ "data": [ { "id": "i.abc", "type": "library-songs", "attributes": {
    "name": "Song", "artistName": "Artist",
    "playParams": { "id": "i.abc", "kind": "song", "isLibrary": true, "catalogId": "42" } } } ] }"#;
    assert_eq!(id(of_library).as_deref(), Some("42"));
    let upload = r#"{ "data": [ { "id": "i.upload", "type": "library-songs", "attributes": {
    "name": "Home Demo", "artistName": "Me",
    "playParams": { "id": "i.upload", "kind": "song", "isLibrary": true } } } ] }"#;
    assert_eq!(id(upload).as_deref(), Some("i.upload"));
    // Listed, but not for this country to play.
    let unplayable = r#"{ "data": [ { "id": "7", "type": "songs", "attributes": { "name": "Region Locked", "artistName": "A" } } ] }"#;
    assert_eq!(id(unplayable), None);
}

#[test]
fn videos_and_nameless_songs_are_not_songs() {
    let json = r#"{ "data": [
  { "id": "1", "type": "music-videos", "attributes": { "name": "Video" } },
  { "id": "2", "type": "songs", "attributes": { "name": "" } }
] }"#;
    for json in [json, "{ not json"] {
        let page = api::parse_tracks(json.as_bytes());
        assert!(page.tracks.is_empty() && page.next.is_none(), "{json}");
    }
}

#[test]
fn a_playlist_is_described_in_plain_text() {
    let details = api::parse_playlist(r#"{ "data": [ { "id": "pl.abc", "type": "playlists", "attributes": {
    "name": "Today's Hits", "curatorName": "Apple Music Hits",
    "editorialNotes": { "short": "The biggest songs.", "standard": "The <b>biggest</b> songs<br />right now &amp; always." },
    "artwork": { "url": "https://img.example/{w}x{h}bb.jpg" } } } ] }"#.as_bytes())
        .expect("a playlist");
    assert_eq!(details.name, "Today's Hits");
    assert_eq!(details.curator, "Apple Music Hits");
    assert_eq!(
        details.description,
        "The biggest songs\nright now & always."
    );
    assert_eq!(
        details.artwork_url.as_deref(),
        Some("https://img.example/600x600bb.jpg")
    );

    let own = api::parse_playlist(
        r#"{ "data": [ { "id": "p.abc", "type": "library-playlists", "attributes": {
    "name": "Road Trip", "description": { "standard": "Songs for the drive." } } } ] }"#
            .as_bytes(),
    )
    .expect("a playlist");
    assert_eq!(own.description, "Songs for the drive.");
    assert_eq!(own.artwork_url, None);

    for none in [r#"{ "data": [] }"#, "{ broken"] {
        assert_eq!(api::parse_playlist(none.as_bytes()), None);
    }
}

#[test]
fn a_station_is_one_thing_to_play() {
    let station = api::parse_station(
        r#"{ "data": [ { "id": "ra.985484166", "type": "stations", "attributes": {
    "name": "Chill Radio",
    "artwork": { "url": "https://is1-ssl.mzstatic.com/image/thumb/{w}x{h}bb.jpg" } } } ] }"#
            .as_bytes(),
    )
    .expect("a station");
    assert_eq!(station.title, "Chill Radio");
    assert_eq!(station.apple_music_id.as_deref(), Some("ra.985484166"));
    assert_eq!(
        station.artwork_url.as_deref(),
        Some("https://is1-ssl.mzstatic.com/image/thumb/600x600bb.jpg")
    );
    for none in [
        "{}",
        "not json",
        r#"{ "data": [ { "id": "pl.abc", "type": "playlists", "attributes": { "name": "x" } } ] }"#,
    ] {
        assert_eq!(api::parse_station(none.as_bytes()), None);
    }
}

// Albums, artists and videos.

#[test]
fn singles_and_eps_are_told_from_albums() {
    let page = api::parse_albums(r#"{ "next": "/v1/catalog/us/artists/1/albums?offset=100", "data": [
  { "id": "10", "type": "albums", "attributes": { "name": "Rumours", "artistName": "Fleetwood Mac",
    "url": "https://music.apple.com/us/album/rumours/10", "releaseDate": "1977-02-04", "trackCount": 11,
    "contentRating": "clean", "artwork": { "url": "https://a/{w}x{h}bb.jpg" } } },
  { "id": "11", "type": "albums", "attributes": { "name": "Dreams - EP", "artistName": "Fleetwood Mac",
    "url": "https://music.apple.com/us/album/dreams/11", "trackCount": 3 } },
  { "id": "12", "type": "albums", "attributes": { "name": "Go Your Own Way", "isSingle": true,
    "url": "https://music.apple.com/us/album/go/12", "trackCount": 1 } } ] }"#.as_bytes());
    let [rumours, ep, single] = page.albums.as_slice() else {
        panic!("three albums")
    };
    assert_eq!(rumours.title, "Rumours");
    assert_eq!((rumours.year, rumours.track_count), (1977, 11));
    assert!(rumours.is_clean && !rumours.is_single);
    assert_eq!(
        rumours.artwork_url.as_deref(),
        Some("https://a/600x600bb.jpg")
    );
    assert!(ep.is_single && single.is_single);
    assert_eq!(
        page.next.as_deref(),
        Some("/v1/catalog/us/artists/1/albums?offset=100")
    );
}

#[test]
fn an_artist_is_found_by_album_or_exact_name() {
    let of_album = r#"{ "data": [ { "id": "10", "type": "albums", "relationships": { "artists": { "data": [ { "id": "158038", "type": "artists" } ] } } } ] }"#;
    assert_eq!(
        api::parse_artist_id(of_album.as_bytes()).as_deref(),
        Some("158038")
    );
    assert_eq!(api::parse_artist_id(b"{}"), None);

    let search = r#"{ "results": { "artists": { "data": [
  { "id": "1", "attributes": { "name": "Fleetwood Mac Tribute" } },
  { "id": "158038", "attributes": { "name": "Fleetwood Mac" } } ] } } }"#
        .as_bytes();
    assert_eq!(
        api::parse_artist_search(search, "fleetwood mac").as_deref(),
        Some("158038")
    );
    assert_eq!(api::parse_artist_search(search, "Stevie Nicks"), None);

    assert_eq!(
        api::parse_resource_ids(br#"{"data":[{"id":"123","type":"artists"},{"id":"r.abc","type":"artists"},{"id":"456","type":"artists"}]}"#),
        ["123", "456"]
    );
}

#[test]
fn a_song_names_its_album_and_main_artist() {
    let origin = api::parse_origin(r#"{ "data": [ { "id": "1499378115", "type": "songs",
  "attributes": { "name": "Alone Again", "artistName": "The Weeknd & Someone Else", "albumName": "After Hours",
    "url": "https://music.apple.com/us/album/alone-again/1499378108?i=1499378115" },
  "relationships": {
    "albums": { "data": [ { "id": "1499378108", "type": "albums", "attributes": {
      "name": "After Hours", "artistName": "The Weeknd", "url": "https://music.apple.com/us/album/after-hours/1499378108",
      "releaseDate": "2020-03-20", "trackCount": 14, "artwork": { "url": "https://a/{w}x{h}bb.jpg" } } } ] },
    "artists": { "data": [
      { "id": "479756766", "type": "artists", "attributes": { "name": "The Weeknd" } },
      { "id": "1", "type": "artists", "attributes": { "name": "Someone Else" } } ] } } } ] }"#.as_bytes())
        .expect("an origin");
    let url = "https://music.apple.com/us/album/after-hours/1499378108";
    assert_eq!(
        origin.album,
        Some(album(
            "1499378108",
            "After Hours",
            "The Weeknd",
            url,
            2020,
            14
        ))
    );
    assert_eq!(origin.artist, Some(artist("479756766", "The Weeknd")));
}

#[test]
fn an_album_listed_without_details_is_read_from_the_song() {
    let origin = api::parse_origin(
        r#"{ "data": [ { "id": "1499378115", "type": "songs",
  "attributes": { "name": "Alone Again", "artistName": "The Weeknd", "albumName": "After Hours",
    "releaseDate": "2020-03-20", "artwork": { "url": "https://a/{w}x{h}bb.jpg" },
    "url": "https://music.apple.com/gb/album/alone-again/1499378108?i=1499378115" },
  "relationships": {
    "albums": { "data": [ { "id": "1499378108", "type": "albums" } ] },
    "artists": { "data": [ { "id": "479756766", "type": "artists" } ] } } } ] }"#
            .as_bytes(),
    )
    .expect("an origin");
    let url = "https://music.apple.com/gb/album/alone-again/1499378108";
    assert_eq!(
        origin.album,
        Some(album(
            "1499378108",
            "After Hours",
            "The Weeknd",
            url,
            2020,
            0
        ))
    );
    assert_eq!(origin.artist, Some(artist("479756766", "The Weeknd")));
}

#[test]
fn an_album_is_its_own_origin() {
    let origin = api::parse_origin(r#"{ "data": [ { "id": "10", "type": "albums",
  "attributes": { "name": "Rumours", "artistName": "Fleetwood Mac", "url": "https://music.apple.com/us/album/rumours/10",
    "releaseDate": "1977-02-04", "trackCount": 11 },
  "relationships": { "artists": { "data": [ { "id": "158038", "type": "artists", "attributes": { "name": "Fleetwood Mac" } } ] } } } ] }"#.as_bytes())
        .expect("an origin");
    let album = origin.album.expect("an album");
    assert_eq!(
        (album.id.as_str(), album.title.as_str(), album.year),
        ("10", "Rumours", 1977)
    );
    assert_eq!(origin.artist, Some(artist("158038", "Fleetwood Mac")));
}

#[test]
fn an_origin_is_only_what_the_response_names() {
    // A song linked by its own page (not through its album) and listed with no artist id has neither.
    let song = r#"{ "data": [ { "id": "1499378115", "type": "songs", "attributes": { "name": "Alone Again", "artistName": "The Weeknd",
  "albumName": "After Hours", "url": "https://music.apple.com/us/song/alone-again/1499378115" } } ] }"#;
    for json in [song, "{}", "not json"] {
        assert_eq!(api::parse_origin(json.as_bytes()), None, "{json}");
    }
}

const VIDEOS: &str = r#"{ "id": "1445864491", "type": "music-videos", "attributes": {
    "name": "Bad Guy", "artistName": "Billie Eilish", "durationInMillis": 205000, "releaseDate": "2019-03-29",
    "url": "https://music.apple.com/gb/music-video/bad-guy/1445864491",
    "artwork": { "url": "https://is1-ssl.mzstatic.com/image/{w}x{h}mv.jpg" },
    "previews": [ { "url": "https://video.example/preview.m4v" } ] } },
{ "id": "1450695739", "type": "songs", "attributes": { "name": "Bad Guy", "artistName": "Billie Eilish" } },
{ "id": "2", "type": "music-videos", "attributes": { "name": "" } },
{ "id": "i.abc", "type": "music-videos", "attributes": { "name": "Uploaded" } },
{ "id": "1450000000", "type": "music-videos", "attributes": { "name": "Bury a Friend", "artistName": "Billie Eilish" } }"#;

#[test]
fn videos_are_read_with_a_wide_picture_and_a_link() {
    let json = format!(r#"{{ "data": [ {VIDEOS} ] }}"#);
    let videos = api::parse_music_videos(json.as_bytes(), "gb");
    let ids: Vec<_> = videos.iter().map(|video| video.id.as_str()).collect();
    assert_eq!(ids, ["1445864491", "1450000000"]);

    let video = &videos[0];
    assert_eq!(
        (video.kind, video.provider),
        (ItemKind::MusicVideo, Provider::AppleMusic)
    );
    assert_eq!(
        (video.title.as_str(), video.subtitle.as_str()),
        ("Bad Guy", "Billie Eilish")
    );
    assert_eq!((video.duration, video.year), (205_000, 2019));
    assert_eq!(
        video.external_url.as_deref(),
        Some("https://music.apple.com/gb/music-video/bad-guy/1445864491")
    );
    assert_eq!(
        video.preview_url.as_deref(),
        Some("https://video.example/preview.m4v")
    );
    assert_eq!(
        video.artwork_url.as_deref(),
        Some("https://is1-ssl.mzstatic.com/image/640x360mv.jpg")
    );

    // One listed without its own link gets one in the storefront asked.
    assert_eq!(
        videos[1].external_url.as_deref(),
        Some("https://music.apple.com/gb/music-video/1450000000")
    );
    assert_eq!(videos[1].preview_url, None);

    for none in ["{ not json", "{}"] {
        assert!(api::parse_music_videos(none.as_bytes(), "us").is_empty());
    }
}

#[test]
fn an_album_lists_its_videos_and_artist() {
    let json = format!(
        r#"{{ "data": [ {{ "id": "1450695723", "type": "albums", "attributes": {{ "name": "WHEN WE ALL FALL ASLEEP" }},
          "relationships": {{ "artists": {{ "data": [ {{ "id": "1065981054", "type": "artists" }} ] }} }},
          "views": {{ "related-videos": {{ "data": [ {VIDEOS} ] }} }} }} ] }}"#
    );
    let album = api::parse_catalog_album(json.as_bytes(), "gb").expect("an album");
    assert_eq!(album.artist_id.as_deref(), Some("1065981054"));
    assert_eq!(titles(&album.videos), ["Bad Guy", "Bury a Friend"]);

    let plain =
        br#"{ "data": [ { "id": "10", "type": "albums", "attributes": { "name": "Rumours" } } ] }"#;
    let album = api::parse_catalog_album(plain, "us").expect("an album");
    assert!(album.artist_id.is_none() && album.videos.is_empty());
    for none in [r#"{ "data": [] }"#, "not json"] {
        assert!(api::parse_catalog_album(none.as_bytes(), "us").is_none());
    }
}

#[test]
fn an_album_search_prefers_the_exact_title_then_another_edition() {
    let search = r#"{ "results": { "albums": { "data": [
  { "id": "100", "type": "albums", "attributes": { "name": "Rumours", "artistName": "Tribute Band" } },
  { "id": "200", "type": "albums", "attributes": { "name": "Rumours (Deluxe Edition)", "artistName": "Fleetwood Mac" } },
  { "id": "300", "type": "albums", "attributes": { "name": "Rumours", "artistName": "Fleetwood Mac" } },
  { "id": "l.abc", "type": "library-albums", "attributes": { "name": "Tusk", "artistName": "Fleetwood Mac" } }
] } } }"#;
    let find = |json: &str, title: &str, artist: &str| {
        api::parse_album_search(json.as_bytes(), title, artist)
    };
    assert_eq!(
        find(search, "rumours", "Fleetwood Mac").as_deref(),
        Some("300")
    );
    assert_eq!(
        find(search, "Rumours (Super Deluxe)", "Fleetwood Mac").as_deref(),
        Some("200")
    );
    assert_eq!(find(search, "Rumours", "Someone Else"), None);
    // Only a library album, which has no catalogue id.
    assert_eq!(find(search, "Tusk", "Fleetwood Mac"), None);
    assert_eq!(find("not json", "Rumours", "Fleetwood Mac"), None);
}

// The search and artist pages.

#[test]
fn a_search_has_every_kind_but_no_song_that_cannot_play() {
    let results = catalog::parse_search(r#"{ "results": {
  "songs": { "data": [
    { "id": "1", "type": "songs", "attributes": { "name": "Song", "artistName": "Band", "albumName": "Record", "durationInMillis": 1000, "playParams": { "id": "1", "kind": "song" } } },
    { "id": "2", "type": "songs", "attributes": { "name": "Unavailable", "artistName": "Band" } } ] },
  "albums": { "data": [ { "id": "3", "type": "albums", "attributes": { "name": "Record", "artistName": "Band", "releaseDate": "2020-01-02", "trackCount": 9 } } ] },
  "artists": { "data": [ { "id": "4", "type": "artists", "attributes": { "name": "Band" } } ] },
  "music-videos": { "data": [ { "id": "5", "type": "music-videos", "attributes": { "name": "Clip", "artistName": "Band" } } ] },
  "playlists": { "data": [ { "id": "pl.6", "type": "playlists", "attributes": { "name": "Band Essentials", "curatorName": "Apple Music" } } ] } } }"#.as_bytes(), "gb");
    assert_eq!(titles(&results.songs), ["Song"]);
    assert_eq!(results.songs[0].album, "Record");
    assert_eq!(
        results.songs[0].external_url.as_deref(),
        Some("https://music.apple.com/gb/song/1")
    );
    assert_eq!(results.albums[0].track_count, 9);
    assert_eq!(results.artists[0].kind, ItemKind::Artist);
    assert_eq!(results.videos[0].kind, ItemKind::MusicVideo);
    assert_eq!(results.playlists[0].subtitle, "Apple Music");
    for none in ["<html>", "{}"] {
        assert_eq!(
            catalog::parse_search(none.as_bytes(), "us"),
            Default::default()
        );
    }
}

#[test]
fn an_artists_views_each_have_their_next_page() {
    let json = r#"{ "data": [ { "id": "9", "type": "artists", "views": {
  "singles": { "next": "/v1/catalog/us/artists/9/view/singles?offset=25", "data": [ { "id": "1", "type": "albums", "attributes": { "name": "One - Single", "artistName": "Band" } } ] },
  "featured-playlists": { "data": [ { "id": "pl.1", "type": "playlists", "attributes": { "name": "Essentials" } } ] } } } ] }"#;
    let views = catalog::parse_artist_views(json.as_bytes(), "us").expect("views");
    let view = |name: &str| {
        let found = views.iter().find(|view| view.name == name);
        &found.expect("the view").value
    };
    assert_eq!(
        view("singles").next.as_deref(),
        Some("/v1/catalog/us/artists/9/view/singles?offset=25")
    );
    assert_eq!(titles(&view("singles").items), ["One - Single"]);
    assert_eq!(view("featured-playlists").next, None);
    assert_eq!(
        catalog::parse_artist_views(br#"{ "data": [] }"#, "us"),
        None
    );
}

#[test]
fn album_songs_are_by_album_without_videos() {
    let json = r#"{ "data": [ { "id": "7", "type": "albums", "relationships": { "tracks": { "data": [
  { "id": "1", "type": "songs", "attributes": { "name": "A", "playParams": { "id": "1" } } },
  { "id": "2", "type": "music-videos", "attributes": { "name": "A (Video)" } } ] } } } ] }"#;
    let albums = catalog::parse_album_songs(json.as_bytes(), "us");
    assert_eq!(albums.len(), 1);
    assert_eq!(albums[0].name, "7");
    assert_eq!(titles(&albums[0].value), ["A"]);
}

// The browse page.

fn shelves(shelves: &[String]) -> Vec<crate::streaming::model::Section> {
    let titles = browse::ShelfTitles {
        featured: "Featured".into(),
        live_radio: "Live radio".into(),
        radio_episodes: "Radio episodes".into(),
    };
    let html = format!(
        r#"<html><script type="application/json" id="serialized-server-data">{{"data":[{{"data":{{"sections":[{}]}}}}]}}</script></html>"#,
        shelves.join(",")
    );
    browse::parse_shelves(html.as_bytes(), &titles)
}

fn shelf(kind: &str, title: &str, items: &[String]) -> String {
    format!(
        r#"{{"itemKind":"{kind}","header":{{"item":{{"titleLink":{{"title":"{title}"}}}}}},"items":[{}]}}"#,
        items.join(",")
    )
}

fn shelf_item(kind: &str, id: &str, title: &str, more: &str) -> String {
    format!(
        r#"{{"contentDescriptor":{{"kind":"{kind}","identifiers":{{"storeAdamID":"{id}"}},"url":"https://music.apple.com/gb/{kind}/{id}"}},
        "title":"{title}","artwork":{{"dictionary":{{"url":"https://a.example/{{w}}x{{h}}{{c}}.{{f}}"}}}}{more}}}"#
    )
}

#[test]
fn shelves_are_read_in_order() {
    let song = r#","artistName":"Artist","duration":123000,"tertiaryLinks":[{"title":"Album"}]"#;
    let video = r#","subtitleLinks":[{"title":"One"},{"title":"Two"}]"#;
    let sections = shelves(&[
        shelf(
            "flowcaseLockup",
            "",
            &[shelf_item("playlist", "pl.1", "Hits", "")],
        ),
        shelf(
            "trackLockup",
            "Best New Songs",
            &[shelf_item("song", "12", "Song", song)],
        ),
        shelf(
            "verticalVideoLockup",
            "Videos",
            &[shelf_item("musicVideo", "13", "Video", video)],
        ),
    ]);
    let names: Vec<_> = sections.iter().map(|s| s.title.as_str()).collect();
    assert_eq!(names, ["Featured", "Best New Songs", "Videos"]);
    assert_eq!(sections[0].card_size, CardSize::Large);
    assert_eq!(
        sections[0].items[0].artwork_url.as_deref(),
        Some("https://a.example/600x600cc.jpg")
    );

    assert_eq!(sections[1].layout, SectionLayout::TrackList);
    let song = &sections[1].items[0];
    assert_eq!(
        (song.subtitle.as_str(), song.album.as_str(), song.duration),
        ("Artist", "Album", 123_000)
    );
    assert_eq!(song.to_track().apple_music_id.as_deref(), Some("12"));

    let video = &sections[2].items[0];
    assert_eq!(video.subtitle, "One, Two");
    assert_eq!(
        video.artwork_url.as_deref(),
        Some("https://a.example/640x360cc.jpg")
    );
}

#[test]
fn shelves_leave_out_what_cannot_be_opened() {
    let album = || shelf_item("album", "10", "Album", "");
    let sections = shelves(&[
        shelf(
            "linkComponentModel",
            "More to Explore",
            &[r#"{"title":"Concerts"}"#.into()],
        ),
        shelf(
            "squareLockup",
            "Mixed",
            &[
                shelf_item("appleCurator", "9", "Curator", ""),
                album(),
                album(),
            ],
        ),
    ]);
    assert_eq!(sections.len(), 1);
    assert_eq!(titles(&sections[0].items), ["Album"]);
    let titles = browse::ShelfTitles {
        featured: String::new(),
        live_radio: String::new(),
        radio_episodes: String::new(),
    };
    assert!(browse::parse_shelves(b"<html></html>", &titles).is_empty());
}

#[test]
fn shelves_for_people_without_a_subscription_are_renamed() {
    let sections = shelves(&[
        shelf(
            "liveRadioGridLockup",
            "Listen to Live Radio for Free",
            &[shelf_item("radioStation", "ra.1", "Apple Music 1", "")],
        ),
        shelf(
            "horizontalLockup",
            "Subscribe to Play Episodes",
            &[shelf_item("radioStation", "ra.2", "Episode", "")],
        ),
    ]);
    let names: Vec<_> = sections.iter().map(|s| s.title.as_str()).collect();
    assert_eq!(names, ["Live radio", "Radio episodes"]);
    assert_eq!(sections[0].items[0].kind, ItemKind::Station);
}

#[test]
fn a_concert_says_when_and_where_it_is() {
    let more = r#","subtitleLinks":[{"title":"Celtic Park"}],"tertiaryText":"Fri 21 May""#;
    let sections = shelves(&[shelf(
        "concertSquareLockup",
        "Concerts in Glasgow",
        &[shelf_item("concert", "ce.1-a", "Oasis", more)],
    )]);
    let concert = &sections[0].items[0];
    assert_eq!(concert.kind, ItemKind::Concert);
    assert_eq!(concert.subtitle, "Fri 21 May\nCeltic Park");
}

#[test]
fn a_concert_page_is_read_whole() {
    let html = r#"<html><script type="application/json" id="serialized-server-data">{"data":[{"data":{"sections":[
  {"itemKind":"concertDetailHeaderLockup","items":[{"titleLink":{"title":"Oasis","segue":{"destination":{"contentDescriptor":{"kind":"artist","identifiers":{"storeAdamID":"512633"}}}}},
    "artwork":{"dictionary":{"url":"https://a.example/{w}x{h}{c}.{f}"}}}]},
  {"itemKind":"concertDetailButtonSection","items":[{
    "leadingButton":{"link":{"segue":{"$kind":"openExternalURLAction","url":"https://tickets.example/1"}}},
    "trailingButton":{"link":{"segue":{"$kind":"playAction","items":[{"contentDescriptor":{"url":"https://music.apple.com/gb/station/oasis/ra.a-512633"}}]}}}}]},
  {"itemKind":"concertDetailList","items":[{"attributedFooterText":"Powered by Someone","items":[
    {"title":"21 May 2027","subtitle":"19:00","segue":{"$kind":"addToCalendarAction","startDate":"2027-05-21T18:00:00Z","endDate":"2027-05-21T22:00:00Z","eventName":"Oasis @ Celtic Park","address":"18 Kerrydale Street"}},
    {"title":"Celtic Park","subtitle":"Glasgow","segue":{"$kind":"openExternalURLAction","url":"https://maps.example/1"}}]}]},
  {"itemKind":"calendarEventLockup","items":[{"title":"Glasgow","subtitle":"Celtic Park, Sun","artwork":{"date":"2027-05-23T18:00:00Z","timeZone":"Europe/London"},"contentDescriptor":{"kind":"concert","identifiers":{"storeAdamID":"ce.2"},"url":"https://music.apple.com/gb/concerts/ce.2"}}]}
]}}]}</script></html>"#;
    let concert = super::concert::parse_concert(html.as_bytes()).expect("a concert");
    assert_eq!(concert.artist, "Oasis");
    assert_eq!(concert.artist_id.as_deref(), Some("512633"));
    assert_eq!(
        concert.artwork_url.as_deref(),
        Some("https://a.example/600x600cc.jpg")
    );
    assert_eq!(concert.tickets[0].url, "https://tickets.example/1");
    assert!(concert.station_url.is_some());
    assert_eq!((&*concert.date, &*concert.time), ("21 May 2027", "19:00"));
    assert_eq!(
        (&*concert.venue, &*concert.city),
        ("Celtic Park", "Glasgow")
    );
    assert_eq!(concert.map_url.as_deref(), Some("https://maps.example/1"));
    assert_eq!(concert.credit, "Powered by Someone");
    assert_eq!(concert.upcoming[0].id, "ce.2");
    assert_eq!(
        concert.upcoming[0].time_zone.as_deref(),
        Some("Europe/London")
    );
    assert_eq!(
        super::concert::parse_artist_concerts(html.as_bytes()),
        concert.upcoming
    );
    assert_eq!(super::concert::parse_concert(b"<html></html>"), None);
}

#[test]
fn every_shop_that_sells_tickets_is_read() {
    let html = r#"<html><script type="application/json" id="serialized-server-data">{"data":[{"data":{"sections":[
  {"itemKind":"concertDetailHeaderLockup","items":[{"titleLink":{"title":"Oasis"}}]},
  {"itemKind":"concertDetailButtonSection","items":[{"leadingButton":{"link":{"segue":{"$kind":"concertsGetTicketAction","ticketLinks":[
    {"title":"One","segue":{"$kind":"openExternalURLAction","url":"https://one.example/1"}},
    {"title":"Two","segue":{"$kind":"openExternalURLAction","url":"https://two.example/1"}},
    {"title":"Not a page","segue":{"$kind":"openExternalURLAction","url":"file:///C:/Windows/notepad.exe"}},
    {"title":"Nor this","segue":{"$kind":"openExternalURLAction","url":"http://three.example/1"}}]}}}}]}
]}}]}</script></html>"#;
    let concert = super::concert::parse_concert(html.as_bytes()).expect("a concert");
    let shops: Vec<_> = concert
        .tickets
        .iter()
        .map(|shop| (&*shop.name, &*shop.url))
        .collect();
    assert_eq!(
        shops,
        [
            ("One", "https://one.example/1"),
            ("Two", "https://two.example/1")
        ]
    );
}

#[test]
fn concerts_near_a_place_are_read_in_apples_order() {
    let resources = r#""resources":{
  "concerts":{"ce.1":{"id":"ce.1","type":"concerts","attributes":{"url":"https://music.apple.com/gb/concerts/ce.1","startISODateTime":"2027-05-21T18:00:00Z","timezone":"Europe/London"},
    "relationships":{"artists":{"data":[{"id":"5","type":"artists"}]},"venues":{"data":[{"id":"v","type":"venues"}]}}}},
  "artists":{"5":{"id":"5","type":"artists","attributes":{"name":"Oasis"},"views":{"nearby-upcoming-concerts":{"data":[{"id":"ce.1","type":"concerts"}]}}}},
  "venues":{"v":{"id":"v","type":"venues","attributes":{"name":"Celtic Park","structuredAddress":{"city":"Glasgow"}}}}}"#;
    let shelf =
        |title| format!(r#"{{"title":"{title}","data":[{{"id":"ce.1","type":"concerts"}}]}}"#);
    let hub = format!(
        r#"{{"results":{{"containers":{{"a":{},"b":{}}},"meta":{{"containers":{{"order":["b","a"]}}}}}},{resources}}}"#,
        shelf("Later"),
        shelf("Popular")
    );
    let shelves = super::concert::parse_nearby_shelves(hub.as_bytes());
    let titles: Vec<_> = shelves.iter().map(|shelf| &*shelf.title).collect();
    assert_eq!(titles, ["Popular", "Later"]);
    let concert = &shelves[0].concerts[0];
    assert_eq!(
        (&*concert.artist, &*concert.city, &*concert.venue),
        ("Oasis", "Glasgow", "Celtic Park")
    );

    let artist = format!(r#"{{"data":[{{"id":"5","type":"artists"}}],{resources}}}"#);
    let near = super::concert::parse_artist_nearby(artist.as_bytes());
    assert_eq!(near, shelves[0].concerts);
}

// An artist's or album's page.

fn page(json: &str) -> page::Page {
    let html = format!(
        r#"<html><script type="application/json" id="serialized-server-data">{json}</script><script>1</script></html>"#
    );
    page::parse_page(html.as_bytes()).expect("a page")
}

#[test]
fn an_artist_page_is_read_whole() {
    let page = page(
        r#"{"data":[{"data":{"sections":[
  {"items":[{
    "circleArtwork":{"dictionary":{"bgColor":"111111","url":"https://img.example/photo/{w}x{h}{c}.{f}"}},
    "artistLogo":{"dictionary":{"url":"https://img.example/logo/{w}x{h}{c}.{f}"}},
    "videoArtwork":{"dictionary":{"motionDetailSquare":{"previewFrame":{"bgColor":"222222"},"video":"https://video.example/square.m3u8"}}},
    "wideVideoArtwork":{"dictionary":{"wide":{"previewFrame":{"bgColor":"0A0b0C","url":"https://img.example/frame.png"},"video":"https://video.example/wide.m3u8"}}},
    "colorBackdropArtwork":{"dictionary":{"bgColor":"333333"}},
    "bio":"First bio"}]},
  {"items":[{"bio":"Second bio"}]},
  {"header":{"item":{"titleLink":{"title":"Similar Artists"}}},
   "items":[{"title":"One"},{"titleLink":{"title":"Two"}},{"title":"One"},{"other":1}]}
]}}]}"#,
    );
    let photo = page.photo_template.expect("a photo");
    assert_eq!(
        page::fill_template(&photo, 1050, 1050, "cc", "jpg"),
        "https://img.example/photo/1050x1050cc.jpg"
    );
    let logo = page.logo_template.expect("a logo");
    assert_eq!(
        page::fill_template(&logo, 1600, 600, "bb", "png"),
        "https://img.example/logo/1600x600bb.png"
    );
    assert_eq!(
        page.video.as_deref(),
        Some("https://video.example/wide.m3u8")
    );
    assert_eq!(page.background, Some(0x0A_0B0C));
    assert_eq!(page.bio.as_deref(), Some("First bio"));
    assert_eq!(page.similar_artists, ["One", "Two"]);
}

#[test]
fn an_album_page_has_its_notes_and_motion() {
    let page = page(
        r#"{"items":[{"modalPresentationDescriptor":{"paragraphText":"Notes"},
  "videoArtwork":{"video":"https://video.example/a.m3u8"},"wideVideoArtwork":null,"circleArtwork":null}]}"#,
    );
    assert_eq!(page.album_notes.as_deref(), Some("Notes"));
    assert_eq!(page.video.as_deref(), Some("https://video.example/a.m3u8"));
    assert!(page.photo_template.is_none() && page.background.is_none());
}

#[test]
fn a_page_ignores_what_it_cannot_use() {
    for json in [
        r#"{"videoArtwork":{"video":"http://video.example/a.m3u8"}}"#,
        r#"{"videoArtwork":{"video":"https://video.example/a.png"}}"#,
        r#"{"colorBackdropArtwork":{"bgColor":"nothex"}}"#,
        r#"{"colorBackdropArtwork":{"bgColor":12}}"#,
        "{}",
    ] {
        assert_eq!(page(json), page::Page::default(), "{json}");
    }
    for html in [
        "<html></html>",
        r#"<script id="serialized-server-data">{"a":1}"#,
        r#"<script id="serialized-server-data">not json</script>"#,
    ] {
        assert_eq!(page::parse_page(html.as_bytes()), None, "{html}");
    }
}

// The same recording.

fn wanted() -> Track {
    song("i.abc", "Ciao Adios", "Anne-Marie", "Speak Your Mind", 200)
}

#[test]
fn the_same_recording_is_taken_from_its_own_album_first() {
    let hits = song("1", "Ciao Adios", "Anne-Marie", "Hits 2017", 200);
    let own = song(
        "2",
        "Ciao Adios",
        "Anne-Marie",
        "Speak Your Mind (Deluxe)",
        201,
    );
    let find = |songs: &[Track]| matcher::find_same(&wanted(), songs);
    assert_eq!(find(&[hits.clone(), own]).as_deref(), Some("2"));
    assert_eq!(find(&[hits]).as_deref(), Some("1"));
    // A library id does not name a catalogue song.
    assert_eq!(find(&[wanted()]), None);

    // Guests are written in some titles only.
    let short = song("i.x", "Rockabye", "Clean Bandit", "", 251);
    let long = "Rockabye (feat. Sean Paul & Anne-Marie)";
    let long = song("1", long, "Clean Bandit", "Rockabye", 251);
    assert_eq!(matcher::find_same(&short, &[long]).as_deref(), Some("1"));
}

#[test]
fn another_version_artist_or_length_is_another_recording() {
    for (title, artist, seconds) in [
        ("Ciao Adios (Live)", "Anne-Marie", 200),
        ("Ciao Adios", "Someone Else", 200),
        ("Ciao Adios", "Anne-Marie", 260),
    ] {
        let other = song("1", title, artist, "Speak Your Mind", seconds);
        assert_eq!(matcher::find_same(&wanted(), &[other]), None, "{title}");
    }
}

#[test]
fn a_library_song_takes_its_catalogue_songs_id() {
    let id = |json: &str| {
        let song = matcher::parse_library_song(json.as_bytes()).expect("a song");
        song.apple_music_id
    };
    let with = r#"{"data":[{"id":"i.abc","type":"library-songs",
  "attributes":{"name":"Song","artistName":"Artist","durationInMillis":1000,"playParams":{"id":"i.abc","kind":"song","isLibrary":true}},
  "relationships":{"catalog":{"data":[{"id":"123","type":"songs"}]}}}]}"#;
    assert_eq!(id(with).as_deref(), Some("123"));
    let without = r#"{"data":[{"id":"i.abc","type":"library-songs","attributes":{"name":"Song","artistName":"Artist","playParams":{"id":"i.abc","kind":"song"}},
  "relationships":{"catalog":{"data":[]}}}]}"#;
    assert_eq!(id(without).as_deref(), Some("i.abc"));

    let search = r#"{"results":{"songs":{"data":[{"id":"5","type":"songs","attributes":{"name":"Song","artistName":"Artist","playParams":{"id":"5","kind":"song"}}}]}}}"#;
    let songs = matcher::parse_song_search(search.as_bytes());
    assert_eq!(songs[0].apple_music_id.as_deref(), Some("5"));
    assert!(matcher::parse_song_search(b"not json").is_empty());
}

// iTunes' public lookup.

#[test]
fn a_lookup_names_the_songs_album_and_artist() {
    let json = r#"{ "resultCount": 1, "results": [ { "wrapperType": "track", "kind": "song",
  "artistId": 479756766, "collectionId": 1499378108, "trackId": 1499378115,
  "artistName": "The Weeknd", "collectionName": "After Hours", "trackName": "Alone Again",
  "collectionViewUrl": "https://music.apple.com/us/album/alone-again/1499378108?i=1499378115&uo=4",
  "artworkUrl100": "https://a/100x100bb.jpg", "releaseDate": "2020-03-20T07:00:00Z", "trackCount": 14 } ] }"#;
    let origin = itunes::parse_lookup_origin(json.as_bytes(), "gb").expect("an origin");
    // The album's own link, not the result's, which would open the one song.
    let url = "https://music.apple.com/gb/album/1499378108";
    assert_eq!(
        origin.album,
        Some(album(
            "1499378108",
            "After Hours",
            "The Weeknd",
            url,
            2020,
            14
        ))
    );
    assert_eq!(origin.artist, Some(artist("479756766", "The Weeknd")));
    assert_eq!(Link::parse(url).map(|l| l.kind), Some(LinkKind::Album));

    let compilation = r#"{ "results": [ { "artistId": 5000000001, "collectionId": 20, "artistName": "Fleetwood Mac",
  "collectionArtistName": "Various Artists", "collectionName": "Now 12" } ] }"#;
    let origin = itunes::parse_lookup_origin(compilation.as_bytes(), "us").expect("an origin");
    let album = origin.album.expect("an album");
    assert_eq!(album.artist, "Various Artists");
    assert_eq!(origin.artist, Some(artist("5000000001", "Fleetwood Mac")));

    for none in [
        r#"{ "resultCount": 0, "results": [] }"#,
        r#"{ "results": [ { "collectionName": "After Hours", "artistName": "The Weeknd" } ] }"#,
        "not json",
    ] {
        assert_eq!(itunes::parse_lookup_origin(none.as_bytes(), "us"), None);
    }
}

#[test]
fn the_store_opens_at_the_song_on_its_album() {
    let json = r#"{ "resultCount": 1, "results": [ { "wrapperType": "track", "collectionId": 1122782080, "trackId": 1122782283 } ] }"#;
    let link = |json: &str, id: &str| itunes::store_link(json.as_bytes(), id, "gb");
    assert_eq!(
        link(json, "1122782283").expect("readable").as_deref(),
        Some("itmss://itunes.apple.com/gb/album/id1122782080?i=1122782283&app=itunes")
    );
    let nothing = r#"{ "resultCount": 0, "results": [] }"#;
    assert_eq!(link(nothing, "1").expect("readable"), None);
    assert!(link("", "1").is_err());
}

#[test]
fn a_song_is_the_same_whatever_its_case_and_spaces() {
    let track = song("1", "Alone Again", "Gilbert O'Sullivan", "Himself", 0);
    let same = |title, artist| itunes::is_same_song(&track, title, artist);
    assert!(same(" alone again ", "GILBERT O'SULLIVAN"));
    assert!(!same("Alone Again", "Someone Else"));
}

// Links.

#[test]
fn playlists_and_mixes_need_no_name_in_their_link() {
    for (url, id, storefront) in [
        ("https://music.apple.com/us/playlist/todays-hits/pl.f4d106fed2bd41149aaacabb233eb5eb", "pl.f4d106fed2bd41149aaacabb233eb5eb", "us"),
        ("https://music.apple.com/gb/playlist/pl.u-8aAVZAmCNg6ZrP", "pl.u-8aAVZAmCNg6ZrP", "gb"),
        ("https://music.apple.com/us/playlist/favorites-mix/pl.pm-20e9f373919da7f9f4d2bb3d4b6e5f87", "pl.pm-20e9f373919da7f9f4d2bb3d4b6e5f87", "us"),
        ("https://music.apple.com/library/playlist/p.ZOAXxMLtRX3OYx", "p.ZOAXxMLtRX3OYx", "us"),
    ] {
        let expected = Link {
            kind: LinkKind::Playlist,
            id: id.into(),
            storefront: storefront.into(),
        };
        assert_eq!(Link::parse(url), Some(expected));
    }
    for bad in [
        "https://music.apple.com/us/playlist/todays-hits",
        "https://music.apple.com/us/album/name/not-an-id",
        "https://music.apple.com/us/playlist/x/pl.bad'id",
        "https://music.apple.com/us/music-video/bad-guy/i.abc123",
        "applemusic://song/123",
        "not a url",
    ] {
        assert_eq!(Link::parse(bad), None, "{bad}");
    }
}

#[test]
fn links_have_the_paths_their_kind_has() {
    let paths = |url: &str| Link::parse(url).expect("a link").paths();
    for (url, tracks) in [
        (
            "https://music.apple.com/us/playlist/todays-hits/pl.abc",
            "catalog/us/playlists/pl.abc/tracks",
        ),
        (
            "https://music.apple.com/jp/album/name/123",
            "catalog/jp/albums/123/tracks",
        ),
        (
            "https://music.apple.com/library/albums/l.abc",
            "me/library/albums/l.abc/tracks",
        ),
        (
            "https://music.apple.com/us/song/name/456",
            "catalog/us/songs/456",
        ),
    ] {
        assert_eq!(paths(url).tracks.as_deref(), Some(tracks));
    }
    for (url, playlist) in [
        (
            "https://music.apple.com/gb/playlist/todays-hits/pl.abc",
            Some("catalog/gb/playlists/pl.abc"),
        ),
        (
            "https://music.apple.com/library/playlist/p.abc",
            Some("me/library/playlists/p.abc"),
        ),
        ("https://music.apple.com/us/album/name/123", None),
    ] {
        assert_eq!(paths(url).playlist.as_deref(), playlist);
    }
    let station = paths("https://music.apple.com/gb/station/chill/ra.1234");
    assert_eq!(
        station.station.as_deref(),
        Some("catalog/gb/stations/ra.1234")
    );
    // A video is watched: it is not a list of songs.
    let url = link::music_video_url("1445864491", "gb");
    let video = paths(&url);
    assert_eq!(
        video.video.as_deref(),
        Some("catalog/gb/music-videos/1445864491")
    );
    assert_eq!(video.tracks, None);
    assert_eq!(
        paths("https://music.apple.com/us/album/name/123").video,
        None
    );
}

#[test]
fn queue_paths_hold_only_a_song_or_station() {
    for id in ["1499378115", "i.KoqXXOJfKMMBPq"] {
        let path = link::queue_path(id).expect("a path");
        assert_eq!(link::song_id_of(&path), Some(id));
    }
    assert_eq!(
        link::queue_path("ra.985484166").as_deref(),
        Some("applemusic://station/ra.985484166")
    );
    assert_eq!(link::queue_path("pl.abc"), None);
    for bad in [
        "applemusic://song/",
        "applemusic://song/12a",
        "applemusic://song/1');alert(1)//",
        "applemusic://song/ra.123",
        "applemusic://album/123",
        "applemusic://station/ra.985484166",
        "https://music.apple.com/us/song/x/123",
    ] {
        assert_eq!(link::song_id_of(bad), None, "{bad}");
    }
}

// The home page.

#[test]
fn recommendations_become_shelves() {
    let json = r#"{
  "data": [
    {
      "attributes": { "title": { "stringForDisplay": "Top Picks for You" } },
      "relationships": {
        "contents": {
          "data": [
            {
              "id": "123",
              "type": "albums",
              "attributes": {
                "name": "Midnight",
                "artistName": "Luna",
                "trackCount": 12,
                "releaseDate": "2023-11-01",
                "artwork": { "url": "https://is1-ssl.mzstatic.com/image/thumb/{w}x{h}bb.jpg" }
              }
            }
          ]
        }
      }
    }
  ]
}"#;
    let sections = home::parse_recommendations(json.as_bytes(), "us").expect("readable");
    let [section] = sections.as_slice() else {
        panic!("one shelf")
    };
    assert_eq!(section.title, "Top Picks for You");
    assert_eq!(section.layout, SectionLayout::HorizontalCards);
    assert_eq!(titles(&section.items), ["Midnight"]);
    let item = &section.items[0];
    assert_eq!(
        item.artwork_url.as_deref(),
        Some("https://is1-ssl.mzstatic.com/image/thumb/600x600bb.jpg")
    );
    assert_eq!((item.track_count, item.year), (12, 2023));
}

#[test]
fn a_shelf_is_laid_out_as_apple_says_or_by_its_contents() {
    use {CardSize::*, ItemKind::*, SectionLayout::*};
    let layout = |kind: &str, item: ItemKind, index| home::shelf_layout(kind, &[item], index);
    assert_eq!(
        layout("MusicSuperHeroShelf", Album, 3),
        (HorizontalCards, Large)
    );
    assert_eq!(
        layout("MusicTrackLockupShelf", Album, 0),
        (SectionLayout::TrackList, Small)
    );
    assert_eq!(
        layout("MusicCircleCoverShelf", Album, 0),
        (HorizontalCards, Small)
    );
    assert_eq!(
        layout("MusicCoverShelf", Album, 0),
        (HorizontalCards, Medium)
    );
    assert_eq!(layout("", ItemKind::Track, 2).0, SectionLayout::TrackList);
    assert_eq!(layout("", Album, 0).1, Large);
    assert_eq!(layout("", Album, 1).1, Medium);
}

#[test]
fn a_shelfs_items_keep_their_own_kind() {
    let read = |json: &str, fallback| {
        let items = home::parse_resources(json.as_bytes(), Some(fallback), "gb").expect("readable");
        items.into_iter().next().expect("an item")
    };
    let playlist = read(
        r#"{ "data": [ { "id": "p.ZOAXxMLtRX3OYx", "type": "library-playlists", "attributes": {
    "name": "Road Trip",
    "playParams": { "id": "p.ZOAXxMLtRX3OYx", "kind": "playlist", "isLibrary": true, "globalId": "pl.u-8aAVZAmCNg6ZrP" } } } ] }"#,
        ItemKind::Playlist,
    );
    assert_eq!(
        playlist.external_url.as_deref(),
        Some("https://music.apple.com/library/playlist/p.ZOAXxMLtRX3OYx")
    );
    let station = read(
        r#"{ "data": [ { "id": "ra.1234", "type": "stations", "attributes": { "name": "Chill Radio" } } ] }"#,
        ItemKind::Playlist,
    );
    assert_eq!(station.kind, ItemKind::Station);
    assert_eq!(
        station.external_url.as_deref(),
        Some("https://music.apple.com/gb/station/ra.1234")
    );
    // Not a song to queue in Apple Music's player, and not an album to open.
    let video = read(
        r#"{ "data": [ { "id": "1445864491", "type": "music-videos", "attributes": { "name": "Bad Guy", "artistName": "Billie Eilish",
  "artwork": { "url": "https://img.example/{w}x{h}{c}.{f}" } } } ] }"#,
        ItemKind::Track,
    );
    assert_eq!(video.kind, ItemKind::MusicVideo);
    assert_eq!(
        video.external_url.as_deref(),
        Some("https://music.apple.com/gb/music-video/1445864491")
    );
    assert_eq!(
        video.artwork_url.as_deref(),
        Some("https://img.example/640x360bb.jpg")
    );
}

#[test]
fn a_chart_takes_the_kind_it_was_asked_for() {
    let json = r#"{
  "feed": {
    "results": [
      {
        "id": "999",
        "name": "Chart Hit",
        "artistName": "Star",
        "artworkUrl100": "https://is1-ssl.mzstatic.com/image/thumb/100x100bb.jpg",
        "url": "https://music.apple.com/us/album/999",
        "releaseDate": "2025-01-15"
      }
    ]
  }
}"#;
    let items = home::parse_chart(json.as_bytes(), ItemKind::Album).expect("readable");
    assert_eq!(titles(&items), ["Chart Hit"]);
    assert_eq!((items[0].kind, items[0].year), (ItemKind::Album, 2025));
    assert_eq!(
        items[0].artwork_url.as_deref(),
        Some("https://is1-ssl.mzstatic.com/image/thumb/600x600bb.jpg")
    );
}

// The listener's library.

#[test]
fn library_songs_play_by_catalogue_id_and_keep_their_details() {
    let json = r#"{"next":"/v1/me/library/songs?offset=100","data":[
  {"id":"i.AAA","type":"library-songs","attributes":{
    "name":"Song One","albumName":"Album","artistName":"Artist","genreNames":["Pop","Music"],
    "releaseDate":"2021-05-01","trackNumber":3,"durationInMillis":200000,"dateAdded":"2024-01-02T03:04:05Z",
    "artwork":{"url":"https://img/{w}x{h}bb.jpg"},"playParams":{"id":"i.AAA","catalogId":"12345"}}},
  {"id":"i.BBB","type":"library-songs","attributes":{"name":"Upload","playParams":{"id":"i.BBB"}}},
  {"id":"i.CCC","type":"library-songs","attributes":{"playParams":{"id":"i.CCC"}}}
]}"#;
    let page = library::parse_songs(json.as_bytes()).expect("readable");
    assert!(page.has_more);
    let [song, upload] = page.songs.as_slice() else {
        panic!("two songs")
    };
    assert_eq!(song.path, "applemusic://song/12345");
    assert_eq!(
        [&song.title, &song.album, &song.artist, &song.genre],
        ["Song One", "Album", "Artist", "Pop"]
    );
    assert_eq!(
        (song.year, song.track_number, song.duration_ms),
        (2021, 3, 200_000)
    );
    assert_eq!(song.added_ms, 1_704_164_645_000);
    assert_eq!(
        song.artwork_url.as_deref(),
        Some("https://img/600x600bb.jpg")
    );
    assert_eq!(upload.path, "applemusic://song/i.BBB");
    let last = library::parse_songs(br#"{"data":[]}"#).expect("readable");
    assert!(!last.has_more);
}

#[test]
fn a_library_song_takes_missing_details_from_the_catalogue() {
    let json = r#"{"data":[{"id":"i.V7B","type":"library-songs",
  "attributes":{"name":"Mardy Bum","albumName":"Whatever People Say I Am","artistName":"Arctic Monkeys","genreNames":[],
    "playParams":{"id":"i.V7B","kind":"song","isLibrary":true}},
  "relationships":{"catalog":{"data":[{"id":"1059128201","type":"songs",
    "attributes":{"releaseDate":"2006-01-23","genreNames":["Alternative","Music"],"artwork":{"url":"https://c/{w}x{h}bb.jpg"}}}]}}}]}"#;
    let page = library::parse_songs(json.as_bytes()).expect("readable");
    let song = &page.songs[0];
    assert_eq!(song.path, "applemusic://song/1059128201");
    assert_eq!((song.year, song.genre.as_str()), (2006, "Alternative"));
    assert_eq!(song.artwork_url.as_deref(), Some("https://c/600x600bb.jpg"));
}

#[test]
fn a_catalogue_cover_is_preferred_to_one_that_expires() {
    let json = r#"{"meta":{"total":3679},"data":[
  {"id":"i.A","attributes":{"name":"Signed","artwork":{"url":"https://store-030.blobstore.apple.com/sq/a?X-Amz-Expires=86400&X-Amz-Signature=x"},"playParams":{"catalogId":"1"} },
   "relationships":{"catalog":{"data":[{"id":"1","attributes":{"artwork":{"url":"https://c/{w}x{h}bb.jpg"} } }]} } },
  {"id":"i.B","attributes":{"name":"Blank","artwork":{"url":""},"playParams":{"catalogId":"2"} },
   "relationships":{"catalog":{"data":[{"id":"2","attributes":{"artwork":{"url":"https://c/{w}x{h}bb.jpg"} } }]} } },
  {"id":"i.C","attributes":{"name":"Upload","artwork":{"url":"https://store-030.blobstore.apple.com/sq/a?X-Amz-Expires=86400&X-Amz-Signature=x"} } }
]}"#;
    let page = library::parse_songs(json.as_bytes()).expect("readable");
    assert_eq!(page.total, 3679);
    let covers: Vec<_> = page
        .songs
        .iter()
        .map(|song| song.artwork_url.as_deref())
        .collect();
    let expiring =
        "https://store-030.blobstore.apple.com/sq/a?X-Amz-Expires=86400&X-Amz-Signature=x";
    let kept = Some("https://c/600x600bb.jpg");
    assert_eq!(covers, [kept, kept, Some(expiring)]);
}
