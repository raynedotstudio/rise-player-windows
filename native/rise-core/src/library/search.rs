//! Accent- and case-insensitive library search: text normalisation and relevance scoring.

fn fold_latin_char(ch: char) -> Option<&'static str> {
    match ch {
        'À'..='Å' | 'à'..='å' | 'Ā'..='ą' => Some("a"),
        'Æ' | 'æ' => Some("ae"),
        'Ç' | 'ç' | 'Ć'..='č' => Some("c"),
        'Ð' | 'ð' | 'Ď'..='đ' => Some("d"),
        'È'..='Ë' | 'è'..='ë' | 'Ē'..='ě' => Some("e"),
        'Ĝ'..='ģ' => Some("g"),
        'Ĥ'..='ħ' => Some("h"),
        'Ì'..='Ï' | 'ì'..='ï' | 'Ĩ'..='ı' => Some("i"),
        'Ĳ' | 'ĳ' => Some("ij"),
        'Ĵ' | 'ĵ' => Some("j"),
        'Ķ'..='ĸ' => Some("k"),
        'Ĺ'..='ł' => Some("l"),
        'Ñ' | 'ñ' | 'Ń'..='ŋ' => Some("n"),
        'Ò'..='Ö' | 'Ø' | 'ò'..='ö' | 'ø' | 'Ō'..='ő' => Some("o"),
        'Œ' | 'œ' => Some("oe"),
        'Ŕ'..='ř' => Some("r"),
        'Ś'..='š' => Some("s"),
        'ß' => Some("ss"),
        'Ţ'..='ŧ' => Some("t"),
        'Ù'..='Ü' | 'ù'..='ü' | 'Ũ'..='ų' => Some("u"),
        'Ŵ' | 'ŵ' => Some("w"),
        'Ý' | 'Ÿ' | 'ý' | 'ÿ' | 'Ŷ'..='ŷ' => Some("y"),
        'Ź'..='ž' => Some("z"),
        '’' | '‘' | '`' => Some("'"),
        '–' | '—' => Some("-"),
        _ => None,
    }
}

fn is_combining_mark(ch: char) -> bool {
    matches!(
        ch as u32,
        0x0300..=0x036F
            | 0x1AB0..=0x1AFF
            | 0x1DC0..=0x1DFF
            | 0x20D0..=0x20FF
            | 0xFE20..=0xFE2F
    )
}

/// Folds case, Latin diacritics and typographic punctuation, and collapses whitespace, so that
/// "  Beyoncé — Café " and "beyonce - cafe" compare equal.
pub fn normalize_for_search(text: &str) -> String {
    let trimmed = text.trim();
    if trimmed.is_empty() {
        return String::new();
    }

    let mut out = String::with_capacity(trimmed.len());
    let mut last_was_space = false;

    for ch in trimmed.chars() {
        if is_combining_mark(ch) {
            continue;
        }
        if ch.is_whitespace() {
            if !last_was_space && !out.is_empty() {
                out.push(' ');
                last_was_space = true;
            }
            continue;
        }

        if let Some(folded) = fold_latin_char(ch) {
            out.push_str(folded);
            last_was_space = false;
        } else {
            for lower in ch.to_lowercase() {
                out.push(lower);
            }
            last_was_space = false;
        }
    }

    if out.ends_with(' ') {
        out.pop();
    }
    out
}

fn field_score(value: &str, normalized_term: &str, exact: i32, prefix: i32, contains: i32) -> i32 {
    if value.is_empty() || normalized_term.is_empty() {
        return 0;
    }
    if value == normalized_term {
        return exact;
    }
    if value.starts_with(normalized_term) {
        let denom = value.len().max(normalized_term.len()) as f64;
        let ratio_bonus = (100.0 * normalized_term.len() as f64 / denom) as i32;
        return prefix + ratio_bonus;
    }
    if value.contains(normalized_term) {
        // Check for word boundary match (" <term>")
        let mut at_word_start = false;
        for (idx, _) in value.match_indices(normalized_term) {
            if idx > 0 && value.as_bytes()[idx - 1] == b' ' {
                at_word_start = true;
                break;
            }
        }
        return if at_word_start {
            contains + 60
        } else {
            contains
        };
    }
    0
}

fn bounded_levenshtein(
    a: &[char],
    b: &[char],
    max_dist: usize,
    prev: &mut Vec<usize>,
    curr: &mut Vec<usize>,
) -> usize {
    let n = a.len();
    let m = b.len();
    if n.abs_diff(m) > max_dist {
        return max_dist + 1;
    }

    prev.clear();
    prev.extend(0..=m);
    curr.resize(m + 1, 0);

    for i in 1..=n {
        curr[0] = i;
        let mut row_min = curr[0];
        let ca = a[i - 1];
        for j in 1..=m {
            let cost = usize::from(ca != b[j - 1]);
            let v = (curr[j - 1] + 1).min(prev[j] + 1).min(prev[j - 1] + cost);
            curr[j] = v;
            if v < row_min {
                row_min = v;
            }
        }
        if row_min > max_dist {
            return max_dist + 1;
        }
        std::mem::swap(prev, curr);
    }

    prev[m]
}

pub fn fuzzy_score(normalized_haystack: &str, normalized_term: &str) -> i32 {
    let query_tokens: Vec<&str> = normalized_term.split_whitespace().collect();
    if query_tokens.is_empty() {
        return 0;
    }
    let hay_tokens: Vec<&str> = normalized_haystack.split_whitespace().collect();
    if hay_tokens.is_empty() {
        return 0;
    }

    let mut q_chars = Vec::new();
    let mut h_chars = Vec::new();
    let mut prev = Vec::new();
    let mut curr = Vec::new();

    let mut matched = 0usize;
    for q in &query_tokens {
        if normalized_haystack.contains(q) {
            matched += 1;
            continue;
        }
        q_chars.clear();
        q_chars.extend(q.chars());
        let q_len = q_chars.len();
        let max_dist = if q_len >= 7 {
            2
        } else if q_len >= 4 {
            1
        } else {
            0
        };
        if max_dist == 0 {
            continue;
        }

        let mut token_matched = false;
        for h in &hay_tokens {
            h_chars.clear();
            h_chars.extend(h.chars());
            if h_chars.len().abs_diff(q_len) <= max_dist
                && bounded_levenshtein(&h_chars, &q_chars, max_dist, &mut prev, &mut curr)
                    <= max_dist
            {
                token_matched = true;
                break;
            }
        }
        if token_matched {
            matched += 1;
        }
    }

    if matched == query_tokens.len() {
        80
    } else {
        0
    }
}

/// Whether `text`, once normalised, contains the already-normalised `normalized_query`.
pub fn contains_normalized(text: &str, normalized_query: &str) -> bool {
    !normalized_query.is_empty() && normalize_for_search(text).contains(normalized_query)
}

/// Relevance of one library entry for an already-normalised query, or 0 for no match.
/// Exact, prefix, then substring matches on title > artist > album > file name > lyrics,
/// falling back to an all-tokens fuzzy match (edit distance scaled by token length).
pub fn score_search_entry(
    title: &str,
    artist: &str,
    album: &str,
    filename: &str,
    normalized_lyrics: &str,
    normalized_term: &str,
) -> i32 {
    if normalized_term.is_empty() {
        return 0;
    }

    let norm_title = normalize_for_search(title);
    let norm_artist = normalize_for_search(artist);
    let norm_album = normalize_for_search(album);
    let norm_file = normalize_for_search(filename);

    let mut score = field_score(&norm_title, normalized_term, 1000, 700, 300);
    score = score.max(field_score(&norm_artist, normalized_term, 650, 500, 200));
    score = score.max(field_score(&norm_album, normalized_term, 600, 440, 180));
    score = score.max(field_score(&norm_file, normalized_term, 560, 400, 120));

    if !normalized_lyrics.is_empty() {
        score = score.max(field_score(
            normalized_lyrics,
            normalized_term,
            400,
            260,
            150,
        ));
    }

    if score > 0 {
        return score;
    }

    let mut combined = String::with_capacity(
        norm_title.len() + norm_artist.len() + norm_album.len() + normalized_lyrics.len() + 4,
    );
    combined.push_str(&norm_title);
    combined.push(' ');
    combined.push_str(&norm_artist);
    combined.push(' ');
    combined.push_str(&norm_album);
    if !normalized_lyrics.is_empty() {
        combined.push(' ');
        combined.push_str(normalized_lyrics);
    }

    fuzzy_score(&combined, normalized_term)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn folds_diacritics_and_scores_fuzzy() {
        assert_eq!(normalize_for_search("  Beyoncé — Café  "), "beyonce - cafe");
        assert!(
            score_search_entry(
                "Crazy In Love",
                "Beyoncé",
                "Dangerously in Love",
                "",
                "",
                "beyonce"
            ) > 0
        );
        assert_eq!(
            score_search_entry(
                "Single Ladies",
                "Beyoncé",
                "I Am... Sasha Fierce",
                "",
                "",
                "beyonce ssha"
            ),
            80
        );
    }
}
