//! Rules for turning a pasted stream URL into something the engine can open: which URLs go to
//! the engine untouched, which need a manifest check, and how a web page's media URL is found.
//! The shell does the HTTP requests and hands the responses back here.

use serde::Serialize;
use url::Url;

/// What the shell should do with a stream URL before the engine opens it.
#[repr(i32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum StreamPlan {
    /// Open as is: not HTTP, or a YouTube link the engine's yt-dlp hook understands.
    Passthrough = 0,
    /// A Smooth Streaming manifest: fetch it, convert it to DASH and check for DRM.
    SmoothManifest = 1,
    /// An HLS or DASH manifest: open it, and check it for DRM.
    Manifest = 2,
    /// A media file: open it directly.
    DirectMedia = 3,
    /// Unknown: fetch it and look at the response with [`response_kind`].
    Inspect = 4,
}

/// How a fetched response should be read.
#[repr(i32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum ResponseKind {
    /// XML, possibly a Smooth Streaming manifest.
    Xml = 0,
    /// A web page: look for its media with [`extract_media_url`].
    Html = 1,
    /// Anything else: open the final URL directly.
    Media = 2,
}

const MEDIA_EXTENSIONS: &[&str] = &[
    ".m3u8", ".mpd", ".mp4", ".webm", ".mkv", ".mp3", ".m4a", ".m4b", ".m4v", ".aac", ".ogg",
    ".opus", ".flac", ".ts",
];

/// Decides how to open `url`.
pub fn plan(url: &str) -> StreamPlan {
    let Ok(parsed) = Url::parse(url.trim()) else {
        return StreamPlan::Passthrough;
    };
    if !matches!(parsed.scheme(), "http" | "https") {
        return StreamPlan::Passthrough;
    }
    let host = parsed.host_str().unwrap_or_default().to_ascii_lowercase();
    if is_youtube_host(&host) || host.ends_with("googlevideo.com") {
        return StreamPlan::Passthrough;
    }
    let path = parsed.path().to_ascii_lowercase();
    if path.ends_with("/manifest") || path.contains(".ism/manifest") {
        StreamPlan::SmoothManifest
    } else if path.ends_with(".m3u8") || path.ends_with(".mpd") {
        StreamPlan::Manifest
    } else if MEDIA_EXTENSIONS.iter().any(|ext| path.ends_with(ext)) {
        StreamPlan::DirectMedia
    } else {
        StreamPlan::Inspect
    }
}

fn is_youtube_host(host: &str) -> bool {
    host == "youtu.be" || host.ends_with("youtube.com")
}

/// Classifies a response by its `Content-Type` media type.
pub fn response_kind(media_type: &str) -> ResponseKind {
    let media_type = media_type.to_ascii_lowercase();
    if media_type.contains("xml") && !media_type.contains("xhtml") || media_type.contains("sstr") {
        ResponseKind::Xml
    } else if media_type.contains("html") {
        ResponseKind::Html
    } else {
        ResponseKind::Media
    }
}

/// Whether a manifest is protected by a proprietary DRM system (Widevine, PlayReady, FairPlay
/// or HLS sample encryption) that a player without a licensed CDM cannot decrypt.
pub fn has_proprietary_drm(manifest: &str) -> bool {
    const MARKERS: &[&str] = &[
        "edef8ba9-79d6-4ace-a3c8-27dcd51d21ed", // Widevine
        "9a04f079-9840-4286-ab92-e65be0885f95", // PlayReady
        "com.apple.streamingkeydelivery",       // FairPlay
        "method=sample-aes",
    ];
    let lower = manifest.to_ascii_lowercase();
    MARKERS.iter().any(|marker| lower.contains(marker))
}

/// Finds the best media URL in a web page, resolved against `base`. In order of preference:
/// an absolute HLS or DASH manifest URL, a `<video>` or `<source>` `src`, an `og:video` or
/// `twitter:player:stream` meta tag, then an absolute media file URL.
pub fn extract_media_url(html: &str, base: &str) -> Option<String> {
    let base = Url::parse(base).ok()?;
    let resolve = |raw: &str| resolve_candidate(raw, &base);

    absolute_urls(html, &[".m3u8", ".mpd"])
        .find_map(resolve)
        .or_else(|| {
            tags(html, &["video", "source"])
                .filter_map(|attrs| attribute(attrs, "src"))
                .find_map(|raw| resolve(&raw))
        })
        .or_else(|| {
            tags(html, &["meta"])
                .filter(|attrs| {
                    ["property", "name"].iter().any(|name| {
                        attribute(attrs, name).is_some_and(|value| is_video_meta(&value))
                    })
                })
                .filter_map(|attrs| attribute(attrs, "content"))
                .find_map(|raw| resolve(&raw))
        })
        .or_else(|| {
            absolute_urls(html, &[".mp4", ".webm", ".m4v", ".ts", ".ogg"]).find_map(resolve)
        })
}

fn is_video_meta(name: &str) -> bool {
    matches!(
        name.to_ascii_lowercase().as_str(),
        "og:video" | "og:video:url" | "og:video:secure_url" | "twitter:player:stream"
    )
}

fn resolve_candidate(raw: &str, base: &Url) -> Option<String> {
    let decoded = decode_entities(raw.trim()).replace("\\/", "/");
    let lower = decoded.to_ascii_lowercase();
    if decoded.is_empty() || lower.starts_with("blob:") || lower.starts_with("data:") {
        return None;
    }
    let resolved = base.join(&decoded).ok()?;
    matches!(resolved.scheme(), "http" | "https").then(|| resolved.to_string())
}

/// Absolute `http(s)://` URLs in `text` whose path ends with one of `extensions`.
fn absolute_urls<'a>(text: &'a str, extensions: &'a [&'a str]) -> impl Iterator<Item = &'a str> {
    let lower = text.to_ascii_lowercase();
    let starts: Vec<usize> = lower
        .match_indices("http")
        .map(|(i, _)| i)
        .filter(|&i| lower[i..].starts_with("http://") || lower[i..].starts_with("https://"))
        .collect();
    starts.into_iter().filter_map(move |start| {
        let rest = &text[start..];
        let end = rest
            .find(|c: char| c.is_whitespace() || matches!(c, '"' | '\'' | '<' | '>' | '\\'))
            .unwrap_or(rest.len());
        let candidate = &rest[..end];
        let path = candidate.split(['?', '#']).next().unwrap_or(candidate);
        let path = path.to_ascii_lowercase();
        extensions
            .iter()
            .any(|ext| path.ends_with(ext))
            .then_some(candidate)
    })
}

/// The attribute text of each start tag named one of `names`, case-insensitively.
fn tags<'a>(html: &'a str, names: &'a [&'a str]) -> impl Iterator<Item = &'a str> {
    html.match_indices('<').filter_map(move |(start, _)| {
        let rest = &html[start + 1..];
        let name_len = rest
            .find(|c: char| !c.is_ascii_alphanumeric())
            .unwrap_or(rest.len());
        let name = &rest[..name_len];
        if !names.iter().any(|n| n.eq_ignore_ascii_case(name)) {
            return None;
        }
        let body = &rest[name_len..];
        let end = body.find('>').unwrap_or(body.len());
        Some(&body[..end])
    })
}

/// The value of attribute `name` in a tag's attribute text.
fn attribute(attrs: &str, name: &str) -> Option<String> {
    let bytes = attrs.as_bytes();
    let mut i = 0;
    while i < bytes.len() {
        while i < bytes.len() && (bytes[i].is_ascii_whitespace() || bytes[i] == b'/') {
            i += 1;
        }
        let key_start = i;
        while i < bytes.len() && !bytes[i].is_ascii_whitespace() && !matches!(bytes[i], b'=' | b'/')
        {
            i += 1;
        }
        let key = &attrs[key_start..i];
        while i < bytes.len() && bytes[i].is_ascii_whitespace() {
            i += 1;
        }
        let value = if i < bytes.len() && bytes[i] == b'=' {
            i += 1;
            while i < bytes.len() && bytes[i].is_ascii_whitespace() {
                i += 1;
            }
            if i < bytes.len() && matches!(bytes[i], b'"' | b'\'') {
                let quote = bytes[i];
                let start = i + 1;
                let end = attrs[start..]
                    .find(quote as char)
                    .map_or(attrs.len(), |e| start + e);
                i = (end + 1).min(attrs.len());
                &attrs[start..end]
            } else {
                let start = i;
                while i < bytes.len() && !bytes[i].is_ascii_whitespace() {
                    i += 1;
                }
                &attrs[start..i]
            }
        } else {
            ""
        };
        if key.is_empty() {
            i += 1;
        } else if key.eq_ignore_ascii_case(name) {
            return Some(value.to_owned());
        }
    }
    None
}

/// Decodes the HTML character references that appear in attribute URLs.
fn decode_entities(text: &str) -> String {
    let mut out = String::with_capacity(text.len());
    let mut rest = text;
    while let Some(amp) = rest.find('&') {
        out.push_str(&rest[..amp]);
        rest = &rest[amp..];
        let decoded = rest.find(';').filter(|&semi| semi <= 10).and_then(|semi| {
            let entity = &rest[1..semi];
            let ch = match entity {
                "amp" => Some('&'),
                "quot" => Some('"'),
                "apos" => Some('\''),
                "lt" => Some('<'),
                "gt" => Some('>'),
                _ => entity.strip_prefix('#').and_then(|number| {
                    let code = match number.strip_prefix(['x', 'X']) {
                        Some(hex) => u32::from_str_radix(hex, 16).ok(),
                        None => number.parse().ok(),
                    };
                    code.and_then(char::from_u32)
                }),
            };
            ch.map(|ch| (ch, semi + 1))
        });
        match decoded {
            Some((ch, len)) => {
                out.push(ch);
                rest = &rest[len..];
            }
            None => {
                out.push('&');
                rest = &rest[1..];
            }
        }
    }
    out.push_str(rest);
    out
}

/// Lifetime assumed for a signed stream URL that does not say when it expires.
pub const DEFAULT_URL_LIFETIME_SECS: i64 = 2 * 60 * 60;
/// Time taken off a signed URL's expiry, so a track started near it can still finish buffering.
pub const URL_EXPIRY_MARGIN_SECS: i64 = 10 * 60;

/// Until when (Unix seconds) a signed stream URL such as a googlevideo.com one can be reused:
/// its `expire` parameter less [`URL_EXPIRY_MARGIN_SECS`], or `now` plus
/// [`DEFAULT_URL_LIFETIME_SECS`] when it has none. Never later than six hours from `now`.
pub fn url_usable_until(url: &str, now: i64) -> i64 {
    let ceiling = now + 6 * 60 * 60;
    let expires = Url::parse(url).ok().and_then(|parsed| {
        parsed
            .query_pairs()
            .find(|(key, _)| key == "expire")
            .and_then(|(_, value)| value.parse::<i64>().ok())
    });
    match expires {
        Some(expires) => (expires - URL_EXPIRY_MARGIN_SECS).min(ceiling),
        None => now + DEFAULT_URL_LIFETIME_SECS,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn plans_by_host_and_extension() {
        assert_eq!(
            plan("https://music.youtube.com/watch?v=abc"),
            StreamPlan::Passthrough
        );
        assert_eq!(
            plan("https://rr1---sn.googlevideo.com/videoplayback?x"),
            StreamPlan::Passthrough
        );
        assert_eq!(plan("rtmp://example.com/live"), StreamPlan::Passthrough);
        assert_eq!(
            plan("https://cdn.example/a.ism/Manifest"),
            StreamPlan::SmoothManifest
        );
        assert_eq!(
            plan("https://cdn.example/live.M3U8?token=1"),
            StreamPlan::Manifest
        );
        assert_eq!(
            plan("https://cdn.example/song.flac"),
            StreamPlan::DirectMedia
        );
        assert_eq!(plan("https://example.com/watch/123"), StreamPlan::Inspect);
    }

    #[test]
    fn classifies_responses() {
        assert_eq!(
            response_kind("application/vnd.ms-sstr+xml"),
            ResponseKind::Xml
        );
        assert_eq!(response_kind("text/xml"), ResponseKind::Xml);
        assert_eq!(response_kind("application/xhtml+xml"), ResponseKind::Html);
        assert_eq!(response_kind("text/html"), ResponseKind::Html);
        assert_eq!(response_kind("audio/mpeg"), ResponseKind::Media);
    }

    #[test]
    fn detects_drm() {
        assert!(has_proprietary_drm("#EXT-X-KEY:METHOD=SAMPLE-AES,URI=..."));
        assert!(has_proprietary_drm(
            "<ContentProtection schemeIdUri=\"urn:uuid:EDEF8BA9-79D6-4ACE-A3C8-27DCD51D21ED\"/>"
        ));
        assert!(!has_proprietary_drm("#EXT-X-KEY:METHOD=AES-128,URI=key"));
    }

    #[test]
    fn extracts_media_in_preference_order() {
        let base = "https://site.example/show/1";
        let page = r#"<meta property="og:video" content="/og.mp4">
            <video class=x SRC='clip.webm'></video>
            <script>var u = "https://cdn.example/live/master.m3u8?t=1";</script>"#;
        assert_eq!(
            extract_media_url(page, base).as_deref(),
            Some("https://cdn.example/live/master.m3u8?t=1")
        );

        let page = r#"<meta content="/og.mp4?a=1&amp;b=2" name="og:video:secure_url"><source src="blob:x">"#;
        assert_eq!(
            extract_media_url(page, base).as_deref(),
            Some("https://site.example/og.mp4?a=1&b=2")
        );

        let page = r#"<video src="media/clip.webm"></video>"#;
        assert_eq!(
            extract_media_url(page, base).as_deref(),
            Some("https://site.example/show/media/clip.webm")
        );

        let page = r#"{"file":"https:\/\/x.example\/a.mp4","alt":"https://y.example/b.mp4"}"#;
        assert_eq!(
            extract_media_url(page, base).as_deref(),
            Some("https://y.example/b.mp4")
        );

        assert_eq!(extract_media_url("<p>nothing</p>", base), None);
        assert_eq!(
            extract_media_url("<video src=\"a.mp4\">", "not a url"),
            None
        );
    }

    #[test]
    fn decodes_entities() {
        assert_eq!(
            decode_entities("a&amp;b&#47;c&#x2F;d&bogus;e&"),
            "a&b/c/d&bogus;e&"
        );
    }

    #[test]
    fn signed_urls_expire_early() {
        let now = 1_000_000;
        let url = format!(
            "https://r.googlevideo.com/videoplayback?expire={}&x=1",
            now + 3600
        );
        assert_eq!(
            url_usable_until(&url, now),
            now + 3600 - URL_EXPIRY_MARGIN_SECS
        );
        assert_eq!(
            url_usable_until("https://cdn.example/a.mp3", now),
            now + DEFAULT_URL_LIFETIME_SECS
        );
        let far = format!("https://r.googlevideo.com/v?expire={}", now + 86_400);
        assert_eq!(url_usable_until(&far, now), now + 6 * 3600);
    }
}
