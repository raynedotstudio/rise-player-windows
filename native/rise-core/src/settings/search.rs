//! Finds settings from inexact words: misspelt, half typed, run together, in any order, or another
//! word for the same thing ("dark mode" finds Theme).

use serde::Deserialize;

use crate::text;

/// Below this the words have too little in common to be what was meant.
const LOWEST_SCORE: f64 = 0.5;
const DETAILS_WEIGHT: f64 = 0.72;
const SECTION_WEIGHT: f64 = 0.55;
/// Another word for it is nearly as good as the word itself.
const SYNONYM_WEIGHT: f64 = 0.9;

/// Each row is one idea in the words people use for it. Any of them finds settings that use another.
const SYNONYMS: &[&[&str]] = &[
    &[
        "theme",
        "dark",
        "light",
        "night",
        "appearance",
        "colour",
        "color",
        "mode",
        "look",
        "tema",
        "oscuro",
        "claro",
    ],
    &[
        "background",
        "backdrop",
        "mica",
        "acrylic",
        "glass",
        "transparent",
        "transparency",
        "blur",
        "glaze",
        "tint",
        "fondo",
    ],
    &[
        "subtitle",
        "subtitles",
        "caption",
        "captions",
        "cc",
        "subs",
        "subtitulos",
    ],
    &["lyrics", "words", "karaoke", "letra", "letras"],
    &[
        "equaliser",
        "equalizer",
        "eq",
        "bass",
        "treble",
        "sound",
        "profile",
        "sonido",
        "ecualizador",
    ],
    &[
        "volume", "loud", "louder", "loudness", "boost", "gain", "volumen",
    ],
    &[
        "device",
        "output",
        "speaker",
        "speakers",
        "headphones",
        "headset",
        "dispositivo",
        "altavoces",
    ],
    &[
        "device",
        "devices",
        "ipod",
        "iphone",
        "ipad",
        "phone",
        "usb",
        "dispositivos",
    ],
    &["crossfade", "gapless", "fade", "blend", "transition", "mix"],
    &[
        "resume", "continue", "remember", "position", "history", "bookmark", "reanudar",
    ],
    &["recent", "recently", "history", "last", "recientes"],
    &[
        "library",
        "folder",
        "folders",
        "location",
        "locations",
        "music",
        "scan",
        "biblioteca",
        "carpetas",
    ],
    &[
        "streaming",
        "stream",
        "online",
        "internet",
        "apple",
        "spotify",
        "youtube",
        "service",
        "account",
        "login",
        "signin",
        "sign",
    ],
    &["quality", "bitrate", "resolution", "hd", "4k", "calidad"],
    &["sidebar", "menu", "navigation", "pane", "items", "barra"],
    &[
        "extension",
        "extensions",
        "plugin",
        "plugins",
        "addon",
        "addons",
        "extensiones",
    ],
    &[
        "notification",
        "notifications",
        "notice",
        "message",
        "popup",
        "toast",
        "alert",
        "avisos",
    ],
    &["cd", "disc", "rip", "ripping", "import", "disco"],
    &["font", "text", "size", "typeface", "fuente"],
    &[
        "visualiser",
        "visualizer",
        "visualisation",
        "visualization",
        "bars",
        "spectrum",
        "wave",
        "visualizador",
    ],
    &["cache", "storage", "space", "disk", "clear", "memory"],
    &[
        "default",
        "open",
        "associations",
        "defaults",
        "predeterminado",
    ],
    &[
        "button",
        "buttons",
        "controls",
        "transport",
        "layout",
        "botones",
        "controles",
    ],
    &["window", "resize", "fullscreen", "size", "ventana"],
    &[
        "about", "version", "credits", "licence", "license", "github", "acerca",
    ],
    &["update", "updates", "upgrade", "actualizar"],
    &["language", "locale", "idioma"],
    &["shuffle", "repeat", "queue", "smart", "autoplay", "cola"],
    &[
        "artwork",
        "cover",
        "covers",
        "art",
        "picture",
        "thumbnail",
        "thumbnails",
        "image",
        "caratula",
    ],
];

/// Words that say nothing about which setting is wanted.
const FILLER: &[&str] = &[
    "the", "a", "an", "of", "to", "for", "in", "on", "and", "or", "my", "how", "do", "i", "change",
    "set", "setting", "settings", "turn", "enable", "disable", "off", "with", "is", "it", "el",
    "la", "los", "las", "de", "en", "y",
];

/// What the search knows about one setting.
#[derive(Debug, Clone, Deserialize)]
pub struct SettingsEntry {
    pub title: String,
    /// Its description, and the choices it offers.
    pub details: String,
    /// The headings it is under.
    pub section: String,
}

fn words(text: &str) -> Vec<String> {
    text::words(text, &['\'', '’'])
}

/// The places in `entries` of the settings that match, best first.
pub fn find(query: &str, entries: &[SettingsEntry], limit: usize) -> Vec<usize> {
    let all = words(query);
    let mut wanted: Vec<&str> = all
        .iter()
        .map(String::as_str)
        .filter(|word| !FILLER.contains(word))
        .collect();
    // A search made only of filler ("on") is still a search.
    if wanted.is_empty() {
        wanted = all.iter().map(String::as_str).collect();
    }
    if wanted.is_empty() {
        return Vec::new();
    }
    let mut matches: Vec<(usize, f64)> = entries
        .iter()
        .enumerate()
        .map(|(index, entry)| (index, score(&wanted, entry)))
        .filter(|(_, score)| *score >= LOWEST_SCORE)
        .collect();
    matches.sort_by(|(a, a_score), (b, b_score)| {
        let length = |index: usize| entries[index].title.chars().count();
        b_score
            .total_cmp(a_score)
            .then_with(|| length(*a).cmp(&length(*b)))
    });
    matches
        .into_iter()
        .take(limit)
        .map(|(index, _)| index)
        .collect()
}

fn score(wanted: &[&str], entry: &SettingsEntry) -> f64 {
    let title = words(&entry.title);
    let details = words(&entry.details);
    let section = words(&entry.section);

    let mut total = 0.0;
    for word in wanted {
        let mut found = best(word, &title);
        if found < 1.0 {
            found = found.max(DETAILS_WEIGHT * best(word, &details));
        }
        if found < 1.0 {
            found = found.max(SECTION_WEIGHT * best(word, &section));
        }
        if found < SYNONYM_WEIGHT {
            found = found.max(SYNONYM_WEIGHT * best_synonym(word, &title, &details));
        }
        total += found;
    }
    let score = total / wanted.len() as f64;

    // The words can be run together, or split where the setting's are not: "crossfade" and "cross fade".
    let joined = wanted.concat();
    let squashed = title.concat();
    if joined.chars().count() >= 3 && !squashed.is_empty() {
        score.max(alike(&joined, &squashed))
    } else {
        score
    }
}

fn best<S: AsRef<str>>(word: &str, candidates: &[S]) -> f64 {
    candidates
        .iter()
        .map(|candidate| alike(word, candidate.as_ref()))
        .fold(0.0, f64::max)
}

fn best_synonym(word: &str, title: &[String], details: &[String]) -> f64 {
    let mut found: f64 = 0.0;
    for group in SYNONYMS {
        // Close enough to one of the group's words, so a misspelt synonym works too.
        let closeness = best(word, group);
        if closeness < 0.75 {
            continue;
        }
        if group.iter().any(|other| is_or_starts(other, title)) {
            found = found.max(closeness);
        } else if group.iter().any(|other| is_or_starts(other, details)) {
            found = found.max(closeness * DETAILS_WEIGHT);
        }
    }
    found
}

/// Synonyms are matched strictly, or two guesses in a row would find anything.
fn is_or_starts(word: &str, candidates: &[String]) -> bool {
    candidates
        .iter()
        .any(|candidate| candidate == word || (word.len() >= 4 && candidate.starts_with(word)))
}

/// How alike two words are, from 0 to 1. The first may be only the beginning of the second.
fn alike(typed: &str, word: &str) -> f64 {
    if typed == word {
        return 1.0;
    }
    let (letters, target): (Vec<char>, Vec<char>) =
        (typed.chars().collect(), word.chars().collect());
    let (typed_length, length) = (letters.len(), target.len());
    if word.starts_with(typed) {
        return 0.9 + 0.09 * typed_length as f64 / length as f64;
    }
    if typed_length >= 4 && length >= 4 && typed.starts_with(word) {
        return 0.85;
    }
    if typed_length >= 3 && word.contains(typed) {
        return 0.8;
    }
    if typed_length < 3 || length < 3 {
        return 0.0;
    }

    // One slip in a short word, more in a longer one.
    let allowed = match typed_length {
        ..=4 => 1.0,
        5..=7 => 2.0,
        _ => 3.0,
    };
    let mut slips = edits(&letters, &target) as f64;
    // A slip in a word not yet finished is judged against as much of the word as has been typed.
    if length > typed_length {
        slips = slips.min(edits(&letters, &target[..typed_length]) as f64 + 0.5);
    }
    if slips <= allowed {
        return 0.88 - 0.55 * slips / typed_length.max(4) as f64;
    }

    // Letters left out: "thmbnls" for thumbnails.
    let shortened = typed_length >= 4
        && letters[0] == target[0]
        && typed_length * 2 >= length
        && is_subsequence(&letters, &target);
    if shortened {
        0.62
    } else {
        0.0
    }
}

fn is_subsequence(letters: &[char], word: &[char]) -> bool {
    let mut word = word.iter();
    letters.iter().all(|letter| word.any(|own| own == letter))
}

/// Letters to change, add or remove to turn one word into the other. Two swapped neighbours count
/// as one slip.
fn edits(a: &[char], b: &[char]) -> usize {
    let mut rows = vec![vec![0; b.len() + 1]; a.len() + 1];
    for (i, row) in rows.iter_mut().enumerate() {
        row[0] = i;
    }
    for (j, cell) in rows[0].iter_mut().enumerate() {
        *cell = j;
    }
    for i in 1..=a.len() {
        for j in 1..=b.len() {
            let changed = rows[i - 1][j - 1] + usize::from(a[i - 1] != b[j - 1]);
            let mut fewest = changed.min(rows[i - 1][j] + 1).min(rows[i][j - 1] + 1);
            if i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1] {
                fewest = fewest.min(rows[i - 2][j - 2] + 1);
            }
            rows[i][j] = fewest;
        }
    }
    rows[a.len()][b.len()]
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn inexact_words_find_the_setting() {
        let entry = |title: &str, details: &str| SettingsEntry {
            title: title.into(),
            details: details.into(),
            section: String::new(),
        };
        let entries = [
            entry("Theme", "Light, dark or the system's"),
            entry("Crossfade", "Blend songs"),
            entry("Thumbnails", ""),
        ];
        for (query, expected) in [
            ("dark mode", 0),
            ("cross fade", 1),
            ("crosfade", 1),
            ("thmbnls", 2),
            ("the theme", 0),
        ] {
            assert_eq!(find(query, &entries, 8).first(), Some(&expected), "{query}");
        }
        assert!(find("zzzz", &entries, 8).is_empty());
        assert!(find(" - ", &entries, 8).is_empty());
    }
}
