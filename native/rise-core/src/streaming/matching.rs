//! Matching streaming-catalogue tracks to YouTube results: title cleanup, album keys and scoring.

const VARIANT_WORDS: &[&str] = &[
    "live",
    "remix",
    "cover",
    "karaoke",
    "instrumental",
    "acoustic",
    "slowed",
    "sped up",
    "nightcore",
    "reverb",
    "tribute",
    "edit",
];

const DURATION_TOLERANCE_MS: i64 = 3000;

pub fn score_youtube_candidate(
    track_title: &str,
    track_duration_ms: i64,
    candidate_title: &str,
    candidate_duration_ms: i64,
) -> i32 {
    let title = candidate_title.to_lowercase();
    let wanted = track_title.to_lowercase();
    if wanted.is_empty() || !title.contains(&wanted) {
        return i32::MIN;
    }

    let mut score: i32 = 0;
    for variant in VARIANT_WORDS {
        let in_candidate = title.contains(variant);
        let in_track = wanted.contains(variant);
        if in_candidate && !in_track {
            return i32::MIN;
        }
        if in_candidate && in_track {
            score += 10;
        }
    }

    if track_duration_ms > 0 && candidate_duration_ms > 0 {
        let gap_ms = (candidate_duration_ms - track_duration_ms).abs();
        if gap_ms > DURATION_TOLERANCE_MS {
            return i32::MIN;
        }
        score += 100 - (gap_ms / 1000) as i32;
    }

    score
}

/// Removes a trailing "(...)" edition marker, e.g. "Southpaw (Deluxe Edition)" -> "Southpaw ".
pub fn strip_edition(title: &str) -> &str {
    if let Some(open) = title.rfind('(') {
        if open > 0 && title.trim_end().ends_with(')') {
            return &title[..open];
        }
    }
    title
}

/// Lowercase alphanumeric key so "Alone Again (Naturally)" and "alone again naturally" compare equal.
pub fn album_match_key(text: &str) -> String {
    let mut out = String::with_capacity(text.len());
    for ch in text.chars() {
        if ch.is_alphanumeric() {
            for lower in ch.to_lowercase() {
                out.push(lower);
            }
        }
    }
    out
}

/// True when a YouTube Music album title matches the Apple album name, ignoring case, punctuation, and edition suffixes.
pub fn is_same_album(apple_album: &str, youtube_album: &str) -> bool {
    album_match_key(strip_edition(apple_album)) == album_match_key(strip_edition(youtube_album))
}

const NOISE_MARKERS: &[&str] = &[
    "official video",
    "official music video",
    "official audio",
    "official lyric video",
    "lyric video",
    "lyrics",
    "audio",
    "visualizer",
    "visualiser",
    "music video",
    "hd",
    "4k",
    "remaster",
    "remastered",
    "mv",
    "video",
];

const ARTIST_SUFFIXES: &[&str] = &[" - topic", " - official", " official"];

pub fn clean_youtube_artist(author: &str) -> String {
    let trimmed = author.trim();
    let lower = trimmed.to_lowercase();
    for suffix in ARTIST_SUFFIXES {
        if lower.ends_with(suffix) {
            let keep_bytes = trimmed.len().saturating_sub(suffix.len());
            if trimmed.is_char_boundary(keep_bytes) {
                return trimmed[..keep_bytes].trim().to_owned();
            }
        }
    }
    trimmed.to_owned()
}

pub fn clean_youtube_title(title: &str) -> String {
    let mut result = title.trim().to_owned();
    let mut changed = true;
    while changed {
        changed = false;
        for (open, close) in [('(', ')'), ('[', ']')] {
            let Some(start) = result.rfind(open) else {
                continue;
            };
            if start == 0 {
                continue;
            }
            let Some(rel_end) = result[start + 1..].find(close) else {
                continue;
            };
            let end = start + 1 + rel_end;
            let inside_lower = result[start + 1..end].to_lowercase();
            if NOISE_MARKERS.iter().any(|m| inside_lower.contains(m)) {
                let mut combined = String::with_capacity(result.len());
                combined.push_str(&result[..start]);
                combined.push_str(&result[end + 1..]);
                result = combined.trim().to_owned();
                changed = true;
            }
        }
    }
    result
}

pub fn normalize_youtube_track(title: &str, author: &str) -> (String, String) {
    let mut artist = clean_youtube_artist(author);
    let mut clean_title = clean_youtube_title(title);

    if let Some(sep) = clean_title.find(" - ") {
        if sep > 0 {
            let prefix = clean_title[..sep].trim().to_owned();
            let suffix = clean_title[sep + 3..].trim().to_owned();
            let same_artist = !artist.is_empty()
                && (album_match_key(&prefix) == album_match_key(&artist)
                    || artist.to_lowercase().contains(&prefix.to_lowercase()));
            if artist.trim().is_empty() || same_artist {
                if !prefix.trim().is_empty() {
                    artist = prefix;
                }
                if !suffix.trim().is_empty() {
                    clean_title = suffix;
                }
            }
        }
    }

    (clean_title.trim().to_owned(), artist.trim().to_owned())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rejects_unrequested_remix_and_scores_close_duration() {
        assert_eq!(
            score_youtube_candidate(
                "Don't Start Now",
                183_000,
                "Don't Start Now (Remix)",
                183_000
            ),
            i32::MIN
        );
        assert_eq!(
            score_youtube_candidate(
                "Don't Start Now",
                183_000,
                "Don't Start Now (Official Audio)",
                184_000
            ),
            99
        );
    }

    #[test]
    fn matches_albums_ignoring_edition_and_punctuation() {
        assert!(is_same_album("Southpaw", "Southpaw (Deluxe Edition)"));
        assert_eq!(
            album_match_key("Alone Again (Naturally)"),
            album_match_key("alone again naturally")
        );
        assert!(!is_same_album("Discovery", "Homework"));
    }

    #[test]
    fn normalizes_youtube_title_and_topic_artist() {
        let (title, artist) = normalize_youtube_track(
            "Daft Punk - One More Time (Official Video)",
            "Daft Punk - Topic",
        );
        assert_eq!(title, "One More Time");
        assert_eq!(artist, "Daft Punk");
    }
}
