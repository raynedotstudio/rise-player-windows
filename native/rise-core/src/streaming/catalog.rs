//! Parsing track lists out of streaming-service responses (iTunes lookup JSON, Spotify embed pages).

use serde::{Deserialize, Serialize};
use serde_json::Value;

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct MusicTrack {
    pub title: String,
    pub artist: String,
    pub album: String,
    pub artwork_url: Option<String>,
    pub preview_url: Option<String>,
    pub duration_ms: i64,
    pub track_id: Option<String>,
}

pub fn larger_apple_artwork(url: Option<&str>) -> Option<String> {
    url.map(|u| u.replace("100x100bb", "600x600bb"))
}

/// Parses an iTunes Lookup API JSON payload into tracks.
pub fn parse_apple_music_tracks(json: &str) -> Vec<MusicTrack> {
    let Ok(root) = serde_json::from_str::<Value>(json) else {
        return Vec::new();
    };
    let Some(results) = root.get("results").and_then(Value::as_array) else {
        return Vec::new();
    };

    let mut tracks = Vec::new();
    for item in results {
        let is_track = item
            .get("wrapperType")
            .and_then(Value::as_str)
            .is_some_and(|w| w == "track");
        if !is_track {
            continue;
        }

        let title = item.get("trackName").and_then(Value::as_str).unwrap_or("");
        let artist = item.get("artistName").and_then(Value::as_str).unwrap_or("");
        if title.trim().is_empty() || artist.trim().is_empty() {
            continue;
        }

        let track_id = item.get("trackId").and_then(|v| {
            if let Some(n) = v.as_i64() {
                Some(n.to_string())
            } else if let Some(u) = v.as_u64() {
                Some(u.to_string())
            } else {
                v.as_str().map(ToOwned::to_owned)
            }
        });

        let duration_ms = item
            .get("trackTimeMillis")
            .and_then(Value::as_f64)
            .map(|ms| ms.round() as i64)
            .unwrap_or(0);

        tracks.push(MusicTrack {
            title: title.to_string(),
            artist: artist.to_string(),
            album: item
                .get("collectionName")
                .and_then(Value::as_str)
                .unwrap_or("")
                .to_string(),
            artwork_url: larger_apple_artwork(item.get("artworkUrl100").and_then(Value::as_str)),
            preview_url: item
                .get("previewUrl")
                .and_then(Value::as_str)
                .map(ToOwned::to_owned),
            duration_ms,
            track_id,
        });
    }
    tracks
}

pub fn extract_spotify_next_data(html: &str) -> Option<&str> {
    let marker = "id=\"__NEXT_DATA__\"";
    let marker_idx = html.find(marker)?;
    let open = html[marker_idx..].find('>')? + marker_idx;
    let rest = &html[open + 1..];
    let close_rel = rest
        .as_bytes()
        .windows(9)
        .position(|w| w.eq_ignore_ascii_case(b"</script>"))?;
    Some(&rest[..close_rel])
}

pub fn parse_spotify_embed_html(html: &str) -> Vec<MusicTrack> {
    let Some(json) = extract_spotify_next_data(html) else {
        return Vec::new();
    };
    parse_spotify_entity_json(json)
}

pub fn parse_spotify_entity_json(json: &str) -> Vec<MusicTrack> {
    let Ok(root) = serde_json::from_str::<Value>(json) else {
        return Vec::new();
    };
    let Some(entity) = root
        .get("props")
        .and_then(|v| v.get("pageProps"))
        .and_then(|v| v.get("state"))
        .and_then(|v| v.get("data"))
        .and_then(|v| v.get("entity"))
    else {
        return Vec::new();
    };
    parse_spotify_entity(entity)
}

fn parse_spotify_entity(entity: &Value) -> Vec<MusicTrack> {
    let kind = entity.get("type").and_then(Value::as_str).unwrap_or("");
    let album = entity
        .get("name")
        .and_then(Value::as_str)
        .or_else(|| entity.get("title").and_then(Value::as_str))
        .unwrap_or("");
    let entity_artist = entity
        .get("subtitle")
        .and_then(Value::as_str)
        .map(ToOwned::to_owned)
        .or_else(|| read_artists(entity));
    let artwork = find_largest_artwork(entity);
    let mut tracks = Vec::new();

    if let Some(track_list) = entity.get("trackList").and_then(Value::as_array) {
        let is_album = kind.eq_ignore_ascii_case("album");
        for item in track_list {
            let Some(title) = item
                .get("title")
                .and_then(Value::as_str)
                .or_else(|| item.get("name").and_then(Value::as_str))
            else {
                continue;
            };
            if title.trim().is_empty() {
                continue;
            }
            let artist = item
                .get("subtitle")
                .and_then(Value::as_str)
                .filter(|s| !s.trim().is_empty())
                .map(ToOwned::to_owned)
                .or_else(|| read_artists(item))
                .or_else(|| entity_artist.clone())
                .unwrap_or_default();

            tracks.push(MusicTrack {
                title: title.trim().to_string(),
                artist: artist.trim().to_string(),
                album: if is_album {
                    album.to_string()
                } else {
                    String::new()
                },
                artwork_url: find_largest_artwork(item).or_else(|| artwork.clone()),
                preview_url: read_preview_url(item),
                duration_ms: read_duration_ms(item),
                track_id: None,
            });
        }
    } else if kind.eq_ignore_ascii_case("track")
        || (kind.is_empty() && entity.get("id").and_then(Value::as_str).is_some())
    {
        // Only a track is a song itself: a playlist or station that lists none is not one called by its name.
        if let Some(title) = entity
            .get("title")
            .and_then(Value::as_str)
            .or_else(|| entity.get("name").and_then(Value::as_str))
        {
            if !title.trim().is_empty() {
                let album_name = entity
                    .get("albumOfTrack")
                    .and_then(|a| a.get("name"))
                    .and_then(Value::as_str)
                    .unwrap_or("");
                tracks.push(MusicTrack {
                    title: title.trim().to_string(),
                    artist: entity_artist.unwrap_or_default().trim().to_string(),
                    album: album_name.to_string(),
                    artwork_url: artwork,
                    preview_url: read_preview_url(entity),
                    duration_ms: read_duration_ms(entity),
                    track_id: None,
                });
            }
        }
    }

    tracks
}

fn read_artists(item: &Value) -> Option<String> {
    let arr = item.get("artists").and_then(Value::as_array)?;
    let names: Vec<&str> = arr
        .iter()
        .filter_map(|a| {
            a.get("name")
                .and_then(Value::as_str)
                .or_else(|| a.get("title").and_then(Value::as_str))
                .map(str::trim)
                .filter(|s| !s.is_empty())
        })
        .collect();
    if names.is_empty() {
        None
    } else {
        Some(names.join(", "))
    }
}

fn read_preview_url(item: &Value) -> Option<String> {
    let preview = item.get("audioPreview")?;
    if let Some(s) = preview.as_str() {
        return Some(s.to_string());
    }
    preview
        .get("url")
        .and_then(Value::as_str)
        .map(ToOwned::to_owned)
}

fn read_duration_ms(item: &Value) -> i64 {
    let Some(dur) = item.get("duration") else {
        return 0;
    };
    if let Some(ms) = dur.as_f64() {
        return ms.round() as i64;
    }
    dur.get("totalMilliseconds")
        .and_then(Value::as_f64)
        .map(|ms| ms.round() as i64)
        .unwrap_or(0)
}

fn find_largest_artwork(node: &Value) -> Option<String> {
    fn visit(node: &Value, depth: usize, best: &mut Option<String>, best_width: &mut i32) {
        if depth > 8 {
            return;
        }
        match node {
            Value::Object(map) => {
                if let Some(url) = map.get("url").and_then(Value::as_str) {
                    let lower = url.to_ascii_lowercase();
                    let is_image = map.contains_key("maxHeight")
                        || map.contains_key("maxWidth")
                        || map.contains_key("width")
                        || map.contains_key("height")
                        || lower.contains("spotifycdn.com")
                        || (lower.contains("scdn.co") && !lower.contains("p.scdn.co"));
                    if is_image && lower.starts_with("https://") {
                        let width = map
                            .get("maxWidth")
                            .and_then(Value::as_i64)
                            .or_else(|| map.get("width").and_then(Value::as_i64))
                            .unwrap_or(0) as i32;
                        if width > *best_width {
                            *best_width = width;
                            *best = Some(url.to_string());
                        }
                    }
                }
                for (key, val) in map {
                    if key != "audioPreview" {
                        visit(val, depth + 1, best, best_width);
                    }
                }
            }
            Value::Array(arr) => {
                for val in arr {
                    visit(val, depth + 1, best, best_width);
                }
            }
            _ => {}
        }
    }

    let mut best = None;
    let mut best_width = -1;
    visit(node, 0, &mut best, &mut best_width);
    best
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_itunes_lookup_tracks() {
        let json = r#"{
            "results": [
                { "wrapperType": "collection", "collectionName": "Album" },
                {
                    "wrapperType": "track",
                    "trackId": 12345,
                    "trackName": "Midnight City",
                    "artistName": "M83",
                    "collectionName": "Hurry Up, We're Dreaming",
                    "artworkUrl100": "https://example.com/100x100bb.jpg",
                    "previewUrl": "https://example.com/preview.m4a",
                    "trackTimeMillis": 243000
                }
            ]
        }"#;
        let tracks = parse_apple_music_tracks(json);
        assert_eq!(tracks.len(), 1);
        assert_eq!(tracks[0].title, "Midnight City");
        assert_eq!(
            tracks[0].artwork_url.as_deref(),
            Some("https://example.com/600x600bb.jpg")
        );
        assert_eq!(tracks[0].duration_ms, 243000);
        assert_eq!(tracks[0].track_id.as_deref(), Some("12345"));
    }

    #[test]
    fn parses_spotify_embed_html() {
        let html = r#"<html><script id="__NEXT_DATA__" type="application/json">{"props":{"pageProps":{"state":{"data":{"entity":{"type":"album","name":"Random Access Memories","coverArt":{"sources":[{"url":"https://i.scdn.co/image/small.jpg","width":64},{"url":"https://i.scdn.co/image/large.jpg","width":640}]},"trackList":[{"title":"Give Life Back to Music","subtitle":"Daft Punk","duration":274000,"audioPreview":{"url":"https://p.scdn.co/mp3-preview/123"}}]}}}}}}</script></html>"#;
        let tracks = parse_spotify_embed_html(html);
        assert_eq!(tracks.len(), 1);
        assert_eq!(tracks[0].title, "Give Life Back to Music");
        assert_eq!(tracks[0].artist, "Daft Punk");
        assert_eq!(tracks[0].album, "Random Access Memories");
        assert_eq!(
            tracks[0].artwork_url.as_deref(),
            Some("https://i.scdn.co/image/large.jpg")
        );
        assert_eq!(tracks[0].duration_ms, 274000);
    }

    #[test]
    fn a_spotify_station_without_tracks_is_not_a_song() {
        let json = r#"{"props":{"pageProps":{"state":{"data":{"entity":{"type":"playlist","id":"37i9dQZF1E8","name":"Coldplay Radio","subtitle":"Spotify"}}}}}}"#;
        assert!(parse_spotify_entity_json(json).is_empty());
    }

    #[test]
    fn spotify_artwork_prefers_the_widest_image_and_never_a_preview() {
        let html = r#"<script id="__NEXT_DATA__">{"props":{"pageProps":{"state":{"data":{"entity":{"type":"album","name":"A","visualIdentity":{"image":[{"url":"https://img.example/64.jpg","maxWidth":64},{"url":"https://img.example/640.jpg","maxWidth":640}]},"trackList":[{"title":"T","subtitle":"S","audioPreview":{"url":"https://p.scdn.co/preview1"}}]}}}}}}</script>"#;
        let tracks = parse_spotify_embed_html(html);
        assert_eq!(
            tracks[0].artwork_url.as_deref(),
            Some("https://img.example/640.jpg")
        );
        assert_eq!(
            tracks[0].preview_url.as_deref(),
            Some("https://p.scdn.co/preview1")
        );
    }
}
