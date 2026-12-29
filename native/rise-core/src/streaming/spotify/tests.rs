//! What the Spotify web player's responses are read as.

use super::account::{parse_plan, plan_of, Plan};
use super::artist::ReleaseType;
use super::*;
use crate::streaming::model::{ArtistRef, CatalogAlbum, Item, ItemKind, Provider, SectionLayout};
use serde_json::json;

const TRACK: &str = "1111111111111111111111";
const ALBUM: &str = "2222222222222222222222";
const ARTIST: &str = "3333333333333333333333";

fn titles(items: &[Item]) -> Vec<&str> {
    items.iter().map(|item| item.title.as_str()).collect()
}

fn rick() -> ArtistRef {
    ArtistRef {
        provider: Provider::Spotify,
        id: "0gxyHStUsqpMadRV0Di1Qt".into(),
        name: "Rick Astley".into(),
    }
}

// Where a song belongs.

#[test]
fn a_song_names_its_album_and_first_artist() {
    let json = r#"{ "data": { "trackUnion": {
  "__typename": "Track",
  "uri": "spotify:track:4cOdK2wGLETKBW3PvgPWqT",
  "name": "Never Gonna Give You Up",
  "albumOfTrack": {
    "uri": "spotify:album:6eUW0wxWtzkFdaEFsTJto6",
    "name": "Whenever You Need Somebody",
    "coverArt": { "sources": [
      { "url": "https://i.scdn.co/image/small", "width": 64 },
      { "url": "https://i.scdn.co/image/large", "width": 640 } ] },
    "date": { "isoString": "1987-11-12T00:00:00Z" },
    "tracks": { "totalCount": 10, "items": [ { "track": { "uri": "spotify:track:4cOdK2wGLETKBW3PvgPWqT" } } ] }
  },
  "firstArtist": { "items": [
    { "uri": "spotify:artist:0gxyHStUsqpMadRV0Di1Qt", "profile": { "name": "Rick Astley" } } ] },
  "otherArtists": { "items": [
    { "uri": "spotify:artist:1dfeR4HaWDbWqFHLkxsg1d", "profile": { "name": "Someone Else" } } ] }
} } }"#;
    let origin = catalog::parse_track_origin(json.as_bytes()).expect("an origin");
    let album = CatalogAlbum {
        id: "6eUW0wxWtzkFdaEFsTJto6".into(),
        title: "Whenever You Need Somebody".into(),
        artist: "Rick Astley".into(),
        url: "https://open.spotify.com/album/6eUW0wxWtzkFdaEFsTJto6".into(),
        artwork_url: Some("https://i.scdn.co/image/large".into()),
        year: 1987,
        track_count: 10,
        is_single: false,
        is_clean: false,
    };
    assert_eq!(origin.album, Some(album));
    assert_eq!(origin.artist, Some(rick()));
}

#[test]
fn a_songs_artist_may_be_listed_with_it_or_its_album() {
    let json = r#"{ "data": { "trackUnion": { "artists": { "items": [
  { "uri": "spotify:artist:0gxyHStUsqpMadRV0Di1Qt", "profile": { "name": "Rick Astley" } } ] } } } }"#;
    let origin = catalog::parse_track_origin(json.as_bytes()).expect("an origin");
    assert_eq!((origin.album, origin.artist), (None, Some(rick())));

    let json = r#"{ "data": { "trackUnion": { "albumOfTrack": {
  "uri": "spotify:album:6eUW0wxWtzkFdaEFsTJto6", "name": "Whenever You Need Somebody",
  "artists": { "items": [ { "uri": "spotify:artist:0gxyHStUsqpMadRV0Di1Qt", "profile": { "name": "Rick Astley" } } ] } } } } }"#;
    let origin = catalog::parse_track_origin(json.as_bytes()).expect("an origin");
    assert_eq!(origin.artist, Some(rick()));
    let album = origin.album.expect("an album");
    assert_eq!((album.artist.as_str(), album.year), ("Rick Astley", 0));
    assert_eq!(album.artwork_url, None);
}

#[test]
fn an_album_is_its_own_origin() {
    let json = r#"{ "data": { "albumUnion": {
  "uri": "spotify:album:6eUW0wxWtzkFdaEFsTJto6",
  "name": "Whenever You Need Somebody",
  "coverArt": { "sources": [ { "url": "https://i.scdn.co/image/large", "width": 640 } ] },
  "date": { "isoString": "1987-11-12T00:00:00Z" },
  "tracksV2": { "totalCount": 10, "items": [] },
  "artists": { "items": [
    { "uri": "spotify:artist:0gxyHStUsqpMadRV0Di1Qt", "profile": { "name": "Rick Astley" } },
    { "uri": "spotify:artist:1dfeR4HaWDbWqFHLkxsg1d", "profile": { "name": "Someone Else" } } ] }
} } }"#;
    let origin = catalog::parse_album_origin(json.as_bytes()).expect("an origin");
    let album = origin.album.expect("an album");
    assert_eq!(album.id, "6eUW0wxWtzkFdaEFsTJto6");
    assert_eq!(album.title, "Whenever You Need Somebody");
    assert_eq!(album.artist, "Rick Astley");
    assert_eq!((album.year, album.track_count), (1987, 10));
    assert_eq!(origin.artist, Some(rick()));
}

#[test]
fn an_origin_needs_a_usable_id_and_name() {
    let unusable = r#"{ "data": { "trackUnion": {
  "albumOfTrack": { "uri": "spotify:album:short", "name": "Whenever You Need Somebody" },
  "firstArtist": { "items": [ { "uri": "spotify:artist:0gxyHStUsqpMadRV0Di1Qt", "profile": { "name": " " } } ] }
} } }"#;
    for json in [
        unusable,
        "{}",
        "not json",
        r#"{ "errors": [ { "message": "PersistedQueryNotFound" } ] }"#,
        r#"{ "data": { "trackUnion": { "__typename": "NotFound" }, "albumUnion": { "__typename": "NotFound" } } }"#,
    ] {
        assert_eq!(catalog::parse_track_origin(json.as_bytes()), None);
        assert_eq!(catalog::parse_album_origin(json.as_bytes()), None);
    }
}

#[test]
fn album_songs_take_the_albums_name_and_cover() {
    let json = r#"{ "data": { "albumUnion": { "name": "Record", "coverArt": { "sources": [ { "url": "cover", "width": 300 } ] },
  "tracksV2": { "items": [ { "track": { "uri": "spotify:track:1111111111111111111111", "name": "Song" } } ] } } } }"#;
    let songs = catalog::parse_album_songs(json.as_bytes());
    let [song] = songs.as_slice() else {
        panic!("one song")
    };
    assert_eq!(song.album, "Record");
    assert_eq!(song.artwork_url.as_deref(), Some("cover"));
    assert_eq!(song.to_track().spotify_id.as_deref(), Some(TRACK));
}

#[test]
fn a_playlist_is_described_in_plain_text() {
    let json = r#"{"data":{"playlistV2":{
  "name":"Chill Mix",
  "description":"Unwind with <a href=\"spotify:playlist:1\">these</a> &amp; more",
  "ownerV2":{"data":{"name":"Spotify"}},
  "images":{"items":[{"sources":[{"url":"https://small","width":60},{"url":"https://large","width":640}]}]}
}}}"#;
    let details = catalog::parse_playlist_details(json.as_bytes()).expect("a playlist");
    assert_eq!(details.name, "Chill Mix");
    assert_eq!(details.curator, "Spotify");
    assert_eq!(details.description, "Unwind with these & more");
    assert_eq!(details.artwork_url.as_deref(), Some("https://large"));
    assert_eq!(catalog::parse_playlist_details(br#"{"data":{}}"#), None);
}

// The search and artist pages.

#[test]
fn a_search_has_every_kind_but_no_song_that_cannot_play() {
    let json = r#"{ "data": { "searchV2": {
  "tracksV2": { "items": [
    { "item": { "data": { "uri": "spotify:track:1111111111111111111111", "name": "Song", "duration": { "totalMilliseconds": 2000 }, "playability": { "playable": true },
        "albumOfTrack": { "name": "Record", "coverArt": { "sources": [ { "url": "small", "width": 64 }, { "url": "large", "width": 640 } ] } },
        "artists": { "items": [ { "profile": { "name": "Band" } } ] } } } },
    { "item": { "data": { "uri": "spotify:track:2222222222222222222222", "name": "Blocked", "playability": { "playable": false } } } } ] },
  "albumsV2": { "items": [ { "__typename": "AlbumResponseWrapper", "data": { "uri": "spotify:album:2222222222222222222222", "name": "Record", "date": { "year": 2019 }, "artists": { "items": [ { "profile": { "name": "Band" } } ] } } } ] },
  "artists": { "items": [ { "data": { "uri": "spotify:artist:3333333333333333333333", "profile": { "name": "Band" } } } ] },
  "playlists": { "items": [ { "data": { "uri": "spotify:playlist:2222222222222222222222", "name": "This Is Band", "ownerV2": { "data": { "name": "Spotify" } } } } ] } } } }"#.as_bytes();
    let results = search::parse_search(json);
    assert_eq!(titles(&results.songs), ["Song"]);
    let song = &results.songs[0];
    assert_eq!(song.album, "Record");
    assert_eq!(song.artwork_url.as_deref(), Some("large"));
    assert_eq!(song.queue_path(), Some(format!("{TRACK_PREFIX}{TRACK}")));
    assert_eq!(results.albums[0].year, 2019);
    assert_eq!(
        results.artists[0].external_url,
        Some(format!("https://open.spotify.com/artist/{ARTIST}"))
    );
    assert_eq!(titles(&results.playlists), ["This Is Band"]);
    assert_eq!(
        search::find_album_id(json, "record", "Band").as_deref(),
        Some(ALBUM)
    );
}

#[test]
fn a_search_finds_an_album_or_song_by_title_and_artist() {
    let albums = r#"{"data":{"searchV2":{"albumsV2":{"items":[
  {"data":{"uri":"spotify:album:111","name":"Other","artists":{"items":[{"profile":{"name":"Band"}}]}}},
  {"data":{"uri":"spotify:album:222","name":"The Album (Deluxe)","artists":{"items":[{"profile":{"name":"Band"}}]}}},
  {"data":{"uri":"spotify:album:333","name":"the album","artists":{"items":[{"profile":{"name":"Band"}}]}}}
]}}}}"#.as_bytes();
    let find = |json, artist| search::find_album_id(json, "The Album", artist);
    assert_eq!(find(albums, "Band").as_deref(), Some("333"));
    assert_eq!(find(albums, "Someone Else"), None);
    assert_eq!(find(b"not json", "Band"), None);

    let unwrapped = r#"{"data":{"searchV2":{"albumsV2":{"items":[{"uri":"spotify:album:444","name":"Album","artists":{"items":[{"profile":{"name":"Band, Friend"}}]}}]}}}}"#.as_bytes();
    assert_eq!(
        search::find_album_id(unwrapped, "Album", "Band").as_deref(),
        Some("444")
    );

    let songs = r#"{"data":{"searchV2":{"tracksV2":{"items":[
  {"item":{"data":{"uri":"spotify:track:1111111111111111111111","name":"Song (Live)","artists":{"items":[{"profile":{"name":"Band"}}]}}}},
  {"item":{"data":{"uri":"spotify:track:2222222222222222222222","name":"Song","artists":{"items":[{"profile":{"name":"Band"}}]}}}}
]}}}}"#.as_bytes();
    assert_eq!(
        search::find_track_id(songs, "Song", "Band").as_deref(),
        Some(ALBUM)
    );
    assert_eq!(search::find_track_id(songs, "Song", "Nobody"), None);
}

#[test]
fn recommendations_leave_out_the_seed_and_repeats() {
    let json = r#"{"tracks":[{"uri":"spotify:track:3333333333333333333333"},{"uri":"spotify:track:1111111111111111111111"},
        {"original_gid":"x","uri":"spotify:track:2222222222222222222222"},{"uri":"spotify:track:1111111111111111111111"},
        {"uri":"spotify:album:3333333333333333333333"}]}"#;
    assert_eq!(
        search::recommended_track_ids(json, Some(ARTIST)),
        [TRACK, ALBUM]
    );
}

#[test]
fn an_artists_page_has_every_section() {
    let artist = || ArtistRef {
        provider: Provider::Spotify,
        id: ARTIST.into(),
        name: "Band".into(),
    };
    let overview = r#"{ "data": { "artistUnion": {
  "profile": { "name": "Band", "playlistsV2": { "items": [ { "data": { "uri": "spotify:playlist:2222222222222222222222", "name": "Our picks" } } ] } },
  "discography": {
    "latest": { "uri": "spotify:album:2222222222222222222222", "name": "Newest", "date": { "year": 2026 } },
    "topTracks": { "items": [ { "track": { "uri": "spotify:track:1111111111111111111111", "name": "Hit" } } ] } },
  "relatedContent": { "appearsOn": { "items": [ { "releases": { "items": [ { "uri": "spotify:album:1111111111111111111111", "name": "Other", "artists": { "items": [ { "profile": { "name": "Friend" } } ] } } ] } } ] } },
  "relatedMusicVideos": { "items": [ { "data": { "uri": "spotify:track:3333333333333333333333", "name": "Hit (Video)", "artists": { "items": [ { "profile": { "name": "Band" } } ] } } } ] } } } }"#;
    let page = artist::parse_overview(overview.as_bytes(), artist()).expect("an artist");
    assert_eq!(titles(&page.top_songs), ["Hit"]);
    assert_eq!(page.latest_release.expect("a release").title, "Newest");
    assert_eq!(titles(&page.playlists), ["Our picks"]);
    assert_eq!(page.appears_on[0].subtitle, "Friend");
    // A video is watched, not queued as the song it has the id of.
    let video = page.music_videos[0].to_track();
    assert!(video.is_video && video.spotify_id.is_none());

    let releases = r#"{ "data": { "artistUnion": { "discography": { "all": { "totalCount": 3, "items": [
  { "releases": { "items": [ { "uri": "spotify:album:2222222222222222222222", "name": "LP", "type": "ALBUM", "date": { "isoString": "2021-05-01T00:00:00Z" }, "tracks": { "totalCount": 12 } } ] } },
  { "releases": { "items": [ { "uri": "spotify:album:1111111111111111111111", "name": "Short", "type": "EP" } ] } },
  { "releases": { "items": [] } } ] } } } } }"#;
    let discography = artist::parse_releases(releases.as_bytes(), "Band");
    assert_eq!(discography.total_count, 3);
    let kinds: Vec<_> = discography
        .releases
        .iter()
        .map(|r| r.release_type)
        .collect();
    assert_eq!(kinds, [ReleaseType::Album, ReleaseType::Single]);
    let first = &discography.releases[0].item;
    assert_eq!((first.subtitle.as_str(), first.track_count), ("Band", 12));

    let gone = br#"{ "data": { "artistUnion": null } }"#;
    assert_eq!(artist::parse_overview(gone, artist()), None);
}

#[test]
fn the_web_players_scripts_name_their_queries() {
    let main = r#"x=1;u.u=e=>""+(({44:"xpui-routes-search",71:"xpui-routes-artist",9:"dwp"})[e]||e)+"."+({44:"57c7d794",71:"7c508a16",9:"0"})[e]+".js",u.miniCssF=1"#;
    let names = ["xpui-routes-artist", "xpui-routes-search", "missing"].map(String::from);
    let mut found = scripts::find_page_scripts(main, &names);
    found.sort();
    assert_eq!(
        found,
        [
            "https://open.spotifycdn.com/cdn/build/web-player/xpui-routes-artist.7c508a16.js",
            "https://open.spotifycdn.com/cdn/build/web-player/xpui-routes-search.57c7d794.js",
        ]
    );
    assert!(scripts::find_page_scripts("nothing here", &names).is_empty());

    let hash = "a".repeat(64);
    let script = format!(r#"new a.l("searchDesktop","query","{hash}",null)"#);
    let hashes = scripts::read_query_hashes(&script);
    assert_eq!(hashes.get("searchDesktop"), Some(&hash));
}

// The account and home page.

#[test]
fn a_plan_is_read_from_either_response() {
    assert_eq!(plan_of("PREMIUM"), Plan::Premium);
    assert_eq!(plan_of("FREE"), Plan::Free);
    assert_eq!(plan_of(""), Plan::Unknown);
    for (json, is_product_state, plan) in [
        (
            r#"{"catalogue":"premium","type":"premium"}"#,
            true,
            Plan::Premium,
        ),
        (r#"{"type":"free"}"#, true, Plan::Free),
        (r#"{"other":1}"#, true, Plan::Unknown),
        (r#"{"id":"x","product":"premium"}"#, false, Plan::Premium),
        (r#"{"id":"x","product":"free"}"#, false, Plan::Free),
        (r#"{"id":"x","product":"open"}"#, false, Plan::Free),
        (r#"{"id":"x"}"#, false, Plan::Unknown),
        (r#"{"error":{"status":429}}"#, false, Plan::Unknown),
        ("not json", false, Plan::Unknown),
        ("", false, Plan::Unknown),
    ] {
        assert_eq!(
            parse_plan(json.as_bytes(), is_product_state),
            plan,
            "{json}"
        );
    }
}

#[test]
fn a_profile_has_its_name_and_largest_picture() {
    let json = r#"{
  "data": {
    "me": {
      "profile": {
        "name": "Alex",
        "username": "alex99",
        "avatar": {
          "sources": [
            { "width": 64, "url": "https://i.scdn.co/image/small.jpg" },
            { "width": 300, "url": "https://i.scdn.co/image/large.jpg" }
          ]
        }
      }
    }
  }
}"#;
    let profile = home::parse_player_profile(json.as_bytes())
        .expect("readable")
        .expect("a profile");
    assert_eq!(profile.name, "Alex");
    assert_eq!(profile.handle.as_deref(), Some("alex99"));
    assert_eq!(
        profile.avatar_url.as_deref(),
        Some("https://i.scdn.co/image/large.jpg")
    );
}

#[test]
fn songs_played_twice_are_listed_once() {
    let json = r#"{
  "items": [
    {
      "track": {
        "id": "t1",
        "name": "Track One",
        "duration_ms": 185000,
        "artists": [ { "name": "Artist A" }, { "name": "Artist B" } ],
        "album": { "name": "Album X", "release_date": "2024-05-10", "images": [ { "url": "https://img/1.jpg" } ] },
        "external_urls": { "spotify": "https://open.spotify.com/track/t1" }
      }
    },
    {
      "track": {
        "id": "t1",
        "name": "Track One",
        "duration_ms": 185000,
        "artists": [ { "name": "Artist A" } ]
      }
    }
  ]
}"#;
    let tracks = home::parse_tracks(json.as_bytes(), true).expect("readable");
    assert_eq!(titles(&tracks), ["Track One"]);
    assert_eq!(tracks[0].subtitle, "Artist A, Artist B");
    assert_eq!((tracks[0].duration, tracks[0].year), (185_000, 2024));
    assert_eq!(
        tracks[0].external_url.as_deref(),
        Some("https://open.spotify.com/track/t1")
    );
}

#[test]
fn the_home_page_has_its_shelves() {
    let json = r#"{
  "data": {
    "home": {
      "sectionContainer": {
        "sections": {
          "items": [
            {
              "data": { "__typename": "HomeShortsSectionData" },
              "sectionItems": {
                "items": [
                  {
                    "content": {
                      "__typename": "PlaylistResponseWrapper",
                      "data": {
                        "uri": "spotify:playlist:pl1",
                        "name": "Daily Mix 1",
                        "ownerV2": { "data": { "name": "Spotify" } },
                        "content": { "totalCount": 50 },
                        "images": { "items": [ { "sources": [ { "width": 300, "url": "https://img/pl1.jpg" } ] } ] }
                      }
                    }
                  }
                ]
              }
            },
            {
              "data": { "__typename": "HomeGenericSectionData", "title": { "transformedLabel": "Jump back in" } },
              "sectionItems": {
                "items": [
                  {
                    "content": {
                      "__typename": "AlbumResponseWrapper",
                      "data": {
                        "uri": "spotify:album:al1",
                        "name": "Skyfall",
                        "artists": { "items": [ { "profile": { "name": "Adele" } } ] },
                        "coverArt": { "sources": [ { "width": 640, "url": "https://img/al1.jpg" } ] },
                        "date": { "isoString": "2012-10-05T00:00:00Z" }
                      }
                    }
                  },
                  {
                    "content": {
                      "__typename": "ArtistResponseWrapper",
                      "data": {
                        "uri": "spotify:artist:ar1",
                        "profile": { "name": "Selena Gomez" },
                        "visuals": { "avatarImage": { "sources": [ { "width": 320, "url": "https://img/ar1.jpg" } ] } }
                      }
                    }
                  }
                ]
              }
            }
          ]
        }
      }
    }
  }
}"#;
    let (sections, _) = home::parse_home(json.as_bytes()).expect("readable");
    let [shorts, recent] = sections.as_slice() else {
        panic!("two shelves")
    };
    assert_eq!(
        (shorts.title.as_str(), shorts.layout),
        ("Jump back in", SectionLayout::Grid)
    );
    assert_eq!(titles(&shorts.items), ["Daily Mix 1"]);
    assert_eq!(
        shorts.items[0].external_url.as_deref(),
        Some("https://open.spotify.com/playlist/pl1")
    );
    assert_eq!(
        (recent.title.as_str(), recent.layout),
        ("Jump back in", SectionLayout::HorizontalCards)
    );
    assert_eq!(titles(&recent.items), ["Skyfall", "Selena Gomez"]);
    assert_eq!(
        (recent.items[0].subtitle.as_str(), recent.items[0].year),
        ("Adele", 2012)
    );
    assert_eq!(recent.items[1].kind, ItemKind::Artist);
}

#[test]
fn liked_songs_use_the_albums_artist_and_say_when_there_are_more() {
    let json = r#"{"data":{"me":{"library":{"tracks":{"totalCount":3,"items":[
  {"addedAt":{"isoString":"2024-02-03T00:00:00Z"},"track":{"_uri":"spotify:track:4uLU6hMCjMI75M1A2tKUQC","data":{
    "name":"Liked","trackNumber":2,"duration":{"totalMilliseconds":180000},
    "artists":{"items":[{"profile":{"name":"Guest"}},{"profile":{"name":"Main"}}]},
    "albumOfTrack":{"name":"Record","date":{"isoString":"2019-01-01T00:00:00Z"},
      "artists":{"items":[{"profile":{"name":"Main"}}]},
      "coverArt":{"sources":[{"url":"https://small","width":64},{"url":"https://large","width":640}]}}}}},
  {"track":{"_uri":"spotify:episode:abc","data":{"name":"Not a song"}}}
]}}}}}"#.as_bytes();
    let page = home::parse_liked_songs(json, 0).expect("readable");
    assert!(page.has_more);
    let [song] = page.songs.as_slice() else {
        panic!("one song")
    };
    assert_eq!(song.path, "spotify:track:4uLU6hMCjMI75M1A2tKUQC");
    assert_eq!(
        [&song.title, &song.album, &song.artist],
        ["Liked", "Record", "Main"]
    );
    assert_eq!(
        (song.year, song.track_number, song.duration_ms),
        (2019, 2, 180_000)
    );
    assert_eq!(song.artwork_url.as_deref(), Some("https://large"));
    assert!(!home::parse_liked_songs(json, 1).expect("readable").has_more);

    let other = home::parse_liked_songs(br#"{"errors":[]}"#, 0).expect("readable");
    assert!(other.songs.is_empty() && !other.has_more);
}

// Canvas: the looping video of a song.

const URI: &str = "spotify:track:4uLU6hMCjMI75M1A2tKUQC";
const VIDEO: &str = "https://canvaz.scdn.co/upload/artist/abc/video/def.cnvs.mp4";

fn field(number: u8, value: &[u8]) -> Vec<u8> {
    let length = u8::try_from(value.len()).expect("short");
    [&[number << 3 | 2, length], value].concat()
}

fn canvas(id: &str, url: &str, kind: u8, uri: &str) -> Vec<u8> {
    let (id, url) = (field(1, id.as_bytes()), field(2, url.as_bytes()));
    [id, url, vec![0x20, kind], field(5, uri.as_bytes())].concat()
}

fn response(canvases: &[Vec<u8>]) -> Vec<u8> {
    let mut bytes: Vec<u8> = canvases
        .iter()
        .flat_map(|canvas| field(1, canvas))
        .collect();
    bytes.extend([0x10, 0x90, 0x1C]); // ttl_in_seconds = 3600
    bytes
}

#[test]
fn a_canvas_request_names_each_song() {
    assert_eq!(
        super::canvas::encode_request(&[URI.to_owned()]),
        field(1, &field(1, URI.as_bytes()))
    );
}

#[test]
fn only_canvases_that_are_videos_are_read() {
    let still = "https://i.scdn.co/image/still.jpg";
    let other = "spotify:track:0000000000000000000000";
    let videos = super::canvas::parse_response(&response(&[
        canvas("a", VIDEO, 2, URI),
        canvas("b", still, 0, other),
    ]));
    let [video] = videos.as_slice() else {
        panic!("one video")
    };
    assert_eq!((video.track_uri.as_str(), video.url.as_str()), (URI, VIDEO));
}

#[test]
fn a_canvas_response_may_be_damaged_or_have_more_fields() {
    let mut newer = canvas("a", VIDEO, 1, URI);
    newer.extend([0x3D, 1, 2, 3, 4]); // field 7, fixed32
    let whole = response(&[newer]);
    let count = |bytes: &[u8]| super::canvas::parse_response(bytes).len();
    assert_eq!(count(&whole), 1);
    assert_eq!(count(&whole[..whole.len() - 6]), 0);
    assert_eq!(count(&[0xFF]), 0);
}

#[test]
fn cards_with_a_shelf_each_are_put_together() {
    let shelf = |kind: &str, title: &str, ids: &[&str]| {
        let cards = ids.iter().map(|id| {
            json!({ "content": { "__typename": "PodcastOrAudiobookResponseWrapper", "data": {
                "__typename": "Audiobook", "name": format!("Book {id}"),
                "uri": format!("spotify:show:{id}"), "authorsV2": [{ "name": "A" }, { "name": "B" }],
            } } })
        });
        json!({
            "data": { "__typename": kind, "title": { "transformedLabel": title } },
            "sectionItems": { "items": cards.collect::<Vec<_>>() },
        })
    };
    let loose = "HomeFeedBaselineSectionData";
    let json = json!({ "data": { "home": {
        "homeChips": [
            { "id": "music-chip", "label": { "transformedLabel": "Musik" }, "subChips": [] },
            { "id": "", "label": { "transformedLabel": "Nothing" } },
        ],
        "sectionContainer": { "sections": { "items": [
            shelf(loose, "", &["0"]),
            shelf(loose, "For you", &["1"]),
            shelf(loose, "", &["2"]),
            shelf("HomeGenericSectionData", "Shared", &["3", "4"]),
            shelf(loose, "For you", &["1", "5"]),
            shelf(loose, "", &["6"]),
        ] } },
    } } });
    let (sections, chips) = home::parse_home(json.to_string().as_bytes()).expect("readable");
    let shelves: Vec<_> = sections
        .iter()
        .map(|s| (s.title.as_str(), titles(&s.items)))
        .collect();
    assert_eq!(
        shelves,
        [
            ("For you", vec!["Book 1", "Book 2", "Book 5", "Book 6"]),
            ("Shared", vec!["Book 3", "Book 4"]),
        ]
    );
    let book = &sections[0].items[0];
    assert_eq!(
        (book.kind, book.subtitle.as_str()),
        (ItemKind::Playlist, "A, B")
    );
    assert_eq!(
        book.external_url.as_deref(),
        Some("https://open.spotify.com/show/1")
    );
    assert_eq!(chips.len(), 1);
    assert_eq!(
        (chips[0].id.as_str(), chips[0].name.as_str()),
        ("music-chip", "Musik")
    );
}

#[test]
fn an_episode_plays_as_a_song_does() {
    let id = "31mLUsrYaczKexDR7FZ9vP";
    let json = json!({ "data": { "podcastUnionV2": {
        "name": "The Show",
        "coverArt": { "sources": [{ "url": "https://img/show.jpg", "width": 300 }] },
        "episodesV2": { "items": [
            { "entity": { "_uri": "spotify:episode:x", "data": { "__typename": "RestrictedContent" } } },
            { "entity": { "_uri": format!("spotify:episode:{id}"), "data": {
                "name": "One", "duration": { "totalMilliseconds": 6_577_200 },
                "releaseDate": { "isoString": "2026-12-27T22:00:00Z" },
            } } },
        ] },
    } } });
    let episodes = catalog::parse_episodes(json.to_string().as_bytes());
    let [episode] = episodes.as_slice() else {
        panic!("one episode")
    };
    assert_eq!((episode.album.as_str(), episode.year), ("The Show", 2026));
    assert_eq!(episode.artwork_url.as_deref(), Some("https://img/show.jpg"));
    let path = episode.queue_path().expect("it plays");
    assert_eq!(path, format!("spotify:episode:{id}"));
    assert_eq!(playable_id(&path).as_deref(), Some(episode.id.as_str()));
    assert_eq!(
        web_page_of(&path),
        Some(format!("https://open.spotify.com/episode/{id}"))
    );
    assert_eq!(playable_uri("episode:short"), None);
}
