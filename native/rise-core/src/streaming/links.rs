//! Recognising Apple Music and Spotify share links.

use serde::Serialize;

#[repr(u8)]
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum SpotifyLinkKind {
    Track = 0,
    Album = 1,
    Artist = 2,
    Playlist = 3,
    /// A podcast or an audiobook.
    Show = 4,
    /// An episode of a podcast, or a chapter of an audiobook.
    Episode = 5,
}

fn split_scheme_and_rest(url: &str) -> Option<(&str, &str)> {
    let idx = url.find("://")?;
    let scheme = &url[..idx];
    if scheme.is_empty()
        || !scheme
            .chars()
            .all(|c| c.is_ascii_alphanumeric() || c == '+' || c == '-' || c == '.')
    {
        return None;
    }
    Some((scheme, &url[idx + 3..]))
}

fn parse_host_path_query(url: &str) -> Option<(&str, &str, &str)> {
    let (_, rest) = split_scheme_and_rest(url.trim())?;
    let authority_end = rest.find(['/', '?', '#']).unwrap_or(rest.len());
    let authority = &rest[..authority_end];
    if authority.is_empty() {
        return None;
    }
    // Strip optional userinfo and port.
    let host_port = authority.rsplit('@').next().unwrap_or(authority);
    let host = host_port.split(':').next().unwrap_or(host_port);
    if host.is_empty() {
        return None;
    }

    let after_auth = &rest[authority_end..];
    let no_frag = after_auth.split('#').next().unwrap_or(after_auth);
    let (path, query) = match no_frag.find('?') {
        Some(q) => (&no_frag[..q], &no_frag[q + 1..]),
        None => (no_frag, ""),
    };
    Some((host, path, query))
}

pub fn is_apple_music_url(url: &str) -> bool {
    let Some((host, _, _)) = parse_host_path_query(url) else {
        return false;
    };
    host.eq_ignore_ascii_case("music.apple.com")
}

pub fn try_get_apple_music_lookup_id(url: &str) -> Option<&str> {
    let (_, path, query) = parse_host_path_query(url)?;
    for pair in query.split('&').filter(|s| !s.is_empty()) {
        if let Some((k, v)) = pair.split_once('=') {
            if k == "i" && !v.is_empty() && v.bytes().all(|b| b.is_ascii_digit()) {
                return Some(v);
            }
        }
    }

    let last = path.trim_end_matches('/').rsplit('/').next()?;
    if !last.is_empty() && last.bytes().all(|b| b.is_ascii_digit()) {
        return Some(last);
    }
    None
}

pub fn try_parse_spotify_url(url: &str) -> Option<(SpotifyLinkKind, &str)> {
    let (host, path, _) = parse_host_path_query(url)?;
    if !host.eq_ignore_ascii_case("open.spotify.com") {
        return None;
    }

    let segments: Vec<&str> = path.split('/').filter(|s| !s.is_empty()).collect();
    let mut index = 0usize;
    if segments
        .first()
        .is_some_and(|s| s.eq_ignore_ascii_case("embed"))
    {
        index += 1;
    }
    if segments
        .get(index)
        .is_some_and(|s| s.get(..5).is_some_and(|p| p.eq_ignore_ascii_case("intl-")))
    {
        index += 1;
    }
    if segments.len() < index + 2 {
        return None;
    }

    let kind = match segments[index].to_ascii_lowercase().as_str() {
        "track" => SpotifyLinkKind::Track,
        "album" => SpotifyLinkKind::Album,
        "artist" => SpotifyLinkKind::Artist,
        "playlist" => SpotifyLinkKind::Playlist,
        "show" => SpotifyLinkKind::Show,
        "episode" => SpotifyLinkKind::Episode,
        _ => return None,
    };

    let id = segments[index + 1];
    if id.is_empty() {
        return None;
    }
    Some((kind, id))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn apple_music_url_and_lookup_id() {
        assert!(is_apple_music_url(
            "https://MUSIC.APPLE.COM/us/album/x/1499378108"
        ));
        assert!(!is_apple_music_url(
            "https://music.apple.com.evil.example/us/album/x/1"
        ));
        assert_eq!(
            try_get_apple_music_lookup_id(
                "https://music.apple.com/us/album/alone-again/1499378108?i=1499378115"
            ),
            Some("1499378115")
        );
        assert_eq!(
            try_get_apple_music_lookup_id(
                "https://music.apple.com/us/album/alone-again/1499378108?i=abc"
            ),
            Some("1499378108")
        );
        assert_eq!(
            try_get_apple_music_lookup_id("https://music.apple.com/us/browse"),
            None
        );
    }

    #[test]
    fn spotify_url_kind_and_id() {
        assert_eq!(
            try_parse_spotify_url("https://open.spotify.com/track/4cOdK2wGLETKBW3PvgPWqT"),
            Some((SpotifyLinkKind::Track, "4cOdK2wGLETKBW3PvgPWqT"))
        );
        assert_eq!(
            try_parse_spotify_url(
                "https://open.spotify.com/intl-de/album/6eUW0wxWtzkFdaEFsTJto6?si=abc"
            ),
            Some((SpotifyLinkKind::Album, "6eUW0wxWtzkFdaEFsTJto6"))
        );
        assert_eq!(
            try_parse_spotify_url("https://open.spotify.com/embed/playlist/37i9dQZF1DXcBWIGoYBM5M"),
            Some((SpotifyLinkKind::Playlist, "37i9dQZF1DXcBWIGoYBM5M"))
        );
        assert_eq!(
            try_parse_spotify_url("https://open.spotify.com/show/abc"),
            Some((SpotifyLinkKind::Show, "abc"))
        );
        assert_eq!(
            try_parse_spotify_url("https://open.spotify.com/concert/abc"),
            None
        );
        // Multi-byte segment: must not panic slicing mid-character.
        assert_eq!(
            try_parse_spotify_url("https://open.spotify.com/ééé/x"),
            None
        );
        assert_eq!(
            try_parse_spotify_url("https://open.spotify.com.evil.example/track/abc"),
            None
        );
    }
}
