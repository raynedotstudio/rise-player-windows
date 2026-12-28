//! Splits a credit such as "Anne-Marie & Little Mix" into the artists it names.
//!
//! A tag holds every artist of a song as one piece of text, and the characters that join artists also
//! appear in band names. A credit is therefore split unless something says it is one name: it is a
//! well-known band, it reads like one ("Florence & The Machine"), or the library treats it as one
//! (several songs by the pair, and none by either alone).

use std::collections::{HashMap, HashSet};
use std::sync::LazyLock;

use regex::Regex;

use super::hub::fold_case;

/// Bands whose names contain a joining character. Compared without regard to case.
const BANDS: &[&str] = &[
    "Above & Beyond",
    "Aly & AJ",
    "Aly & Fila",
    "Angus & Julia Stone",
    "Ashford & Simpson",
    "Belle & Sebastian",
    "Big & Rich",
    "Blood, Sweat & Tears",
    "Brooks & Dunn",
    "Captain & Tennille",
    "Chas & Dave",
    "Chase & Status",
    "Coheed & Cambria",
    "Crosby, Stills & Nash",
    "Crosby, Stills, Nash & Young",
    "Dan + Shay",
    "Earth, Wind & Fire",
    "Emerson, Lake & Palmer",
    "Eric B. & Rakim",
    "Gallagher & Lyle",
    "Hall & Oates",
    "Daryl Hall & John Oates",
    "Ike & Tina Turner",
    "Iron & Wine",
    "Macklemore & Ryan Lewis",
    "Maddie & Tae",
    "Matt & Kim",
    "Medeski, Martin & Wood",
    "Mumford & Sons",
    "Nico & Vinz",
    "Of Monsters & Men",
    "Peter, Paul & Mary",
    "Peters & Lee",
    "Pete & Bas",
    "Robson & Jerome",
    "Sam & Dave",
    "Seals & Crofts",
    "She & Him",
    "Simon & Garfunkel",
    "Sly & Robbie",
    "Sonny & Cher",
    "Sam & Mark",
    "Tegan & Sara",
    "Tyler, The Creator",
    "Marvin, Welch & Farrar",
    "Zager & Evans",
    "Years & Years",
    "Ant & Dec",
    "Dave Dee, Dozy, Beaky, Mick & Tich",
    "AC/DC",
];

/// How many songs a pair needs, with neither artist credited elsewhere, to count as one band.
const BAND_SONGS: usize = 4;

/// Words after a joining character that make the whole a band: "Bob Marley & The Wailers".
const BACKING_WORDS: &[&str] = &[
    "the ", "his ", "her ", "their ", "los ", "friends", "co.", "sons",
];

/// How sure a joining character or word is to separate two artists.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Join {
    /// Never part of a name: `;`, `feat.`.
    Always,
    /// Separates artists unless the credit is one name: `&`, `,`, ` x `.
    Usually,
    /// Part of a name unless the artists are credited on their own too: ` and `, `/`, ` + `.
    Rarely,
}

/// Joining text, longest first where one begins with another. Matched against lower-case ASCII.
const JOINS: &[(&str, Join)] = &[
    (" featuring ", Join::Always),
    (" feat. ", Join::Always),
    (" feat ", Join::Always),
    (" ft. ", Join::Always),
    (" ft ", Join::Always),
    ("(featuring ", Join::Always),
    ("(feat. ", Join::Always),
    ("(feat ", Join::Always),
    ("(ft. ", Join::Always),
    ("[feat. ", Join::Always),
    (" vs. ", Join::Usually),
    (" vs ", Join::Usually),
    (" x ", Join::Usually),
    (" × ", Join::Usually),
    (" & ", Join::Usually),
    (" / ", Join::Usually),
    (", ", Join::Usually),
    (" and ", Join::Rarely),
    (" + ", Join::Rarely),
    ("/", Join::Rarely),
    (";", Join::Always),
];

/// A piece of a credit, and how it is joined to the piece before it.
struct Piece<'a> {
    start: usize,
    text: &'a str,
    join: Join,
}

/// The names a library uses, which decide how its credits are split.
#[derive(Debug, Default)]
pub struct ArtistNames {
    /// Whole credits that are one name, folded.
    bands: HashSet<String>,
    /// Artists credited on their own somewhere, folded.
    alone: HashSet<String>,
}

impl ArtistNames {
    /// Learns from the credit of every song.
    pub fn learn<'a>(credits: impl Iterator<Item = &'a str>) -> Self {
        let mut counts: HashMap<&str, usize> = HashMap::new();
        for credit in credits {
            *counts.entry(credit.trim()).or_default() += 1;
        }
        let mut names = Self {
            bands: BANDS.iter().map(|b| band_key(b)).collect(),
            alone: HashSet::new(),
        };
        for credit in counts.keys() {
            if pieces(credit).len() == 1 {
                names.alone.insert(fold_case(credit));
            }
        }
        for (credit, &count) in &counts {
            let parts = pieces(credit);
            if count >= BAND_SONGS
                && parts.len() > 1
                && parts.iter().skip(1).all(|p| p.join != Join::Always)
                && !parts.iter().any(|p| names.is_alone(p.text))
            {
                names.bands.insert(band_key(credit));
            }
        }
        names
    }

    /// The artists a credit names, in order, each once.
    pub fn split<'a>(&self, credit: &'a str) -> Vec<&'a str> {
        let credit = credit.trim();
        let parts = pieces(credit);
        let mut out: Vec<&str> = Vec::new();
        let mut i = 0;
        while i < parts.len() {
            // The longest run of pieces that is one name, so "Earth, Wind & Fire, Dua Lipa" is two.
            let mut end = i + 1;
            for j in (i + 1..parts.len()).rev() {
                let run = trim_name(&credit[parts[i].start..parts[j].start + parts[j].text.len()]);
                if parts[i + 1..=j].iter().all(|p| p.join != Join::Always)
                    && self.is_one_name(run, &parts[i..=j])
                {
                    end = j + 1;
                    break;
                }
            }
            let last = &parts[end - 1];
            let name = trim_name(&credit[parts[i].start..last.start + last.text.len()]);
            if !name.is_empty() && !out.iter().any(|n| fold_case(n) == fold_case(name)) {
                out.push(name);
            }
            i = end;
        }
        out
    }

    /// Whether a credit is by `artist` (folded), as one of its artists or as the whole credit.
    pub fn credits(&self, credit: &str, artist: &str) -> bool {
        fold_case(credit.trim()) == artist
            || self.split(credit).iter().any(|n| fold_case(n) == artist)
    }

    fn is_alone(&self, name: &str) -> bool {
        self.alone.contains(&fold_case(trim_name(name)))
    }

    fn is_one_name(&self, run: &str, parts: &[Piece<'_>]) -> bool {
        if self.bands.contains(&band_key(run)) {
            return true;
        }
        let [_, second] = parts else {
            return false;
        };
        let lower = second.text.trim().to_ascii_lowercase();
        match second.join {
            Join::Always => false,
            // A band's backing group, unless that group is an artist in its own right.
            Join::Usually => {
                BACKING_WORDS.iter().any(|w| lower.starts_with(w)) && !self.is_alone(second.text)
            }
            Join::Rarely => !parts.iter().all(|p| self.is_alone(p.text)),
        }
    }
}

/// What follows "feat." in a title, up to the bracket that closes it or a version such as "- Live".
static GUESTS: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"(?i)[\s(\[](?:feat\.?|ft\.?|featuring)\s+(.+?)\s*(?:\s-\s|[()\[\]]|$)")
        .expect("a valid pattern")
});

/// The credit in the title of a song: "Hall of Fame (feat. will.i.am)" gives "will.i.am".
pub fn guests_in_title(title: &str) -> Option<&str> {
    Some(GUESTS.captures(title)?.get(1)?.as_str())
}

/// "Simon and Garfunkel" and "Simon & Garfunkel" are the same band.
fn band_key(name: &str) -> String {
    fold_case(name).replace(" AND ", " & ")
}

/// Takes off what a split leaves behind: spaces, a stray comma, the bracket that closed "(feat. …)".
fn trim_name(name: &str) -> &str {
    let mut name = name.trim_matches(|c: char| c.is_whitespace() || c == ',');
    for (open, close) in [('(', ')'), ('[', ']')] {
        if name.ends_with(close) && !name.contains(open) {
            name = name[..name.len() - 1].trim_end();
        }
    }
    name
}

fn pieces(credit: &str) -> Vec<Piece<'_>> {
    // ASCII lower case keeps every byte position, so matches line up with the credit.
    let lower = credit.to_ascii_lowercase();
    let mut out = Vec::new();
    let (mut start, mut at, mut join) = (0, 0, Join::Always);
    while at < credit.len() {
        let found = lower.is_char_boundary(at).then(|| {
            JOINS
                .iter()
                .find(|(text, _)| at > start && lower[at..].starts_with(text))
        });
        if let Some(Some((text, kind))) = found {
            out.push(Piece {
                start,
                text: &credit[start..at],
                join,
            });
            at += text.len();
            start = at;
            join = *kind;
        } else {
            at += 1;
        }
    }
    out.push(Piece {
        start,
        text: &credit[start..],
        join,
    });
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    fn split(credits: &[&str], credit: &str) -> Vec<String> {
        let names = ArtistNames::learn(credits.iter().copied());
        names.split(credit).into_iter().map(str::to_owned).collect()
    }

    #[test]
    fn a_credit_becomes_its_artists() {
        for (credit, expected) in [
            ("Anne-Marie & Little Mix", vec!["Anne-Marie", "Little Mix"]),
            ("Ana", vec!["Ana"]),
            ("A, B & C", vec!["A", "B", "C"]),
            (
                "Calvin Harris feat. Rihanna",
                vec!["Calvin Harris", "Rihanna"],
            ),
            (
                "Calvin Harris (feat. Rihanna)",
                vec!["Calvin Harris", "Rihanna"],
            ),
            ("A;B; C", vec!["A", "B", "C"]),
            ("Marshmello x Bastille", vec!["Marshmello", "Bastille"]),
            ("A & a", vec!["A"]),
            ("Beyoncé, Shakira", vec!["Beyoncé", "Shakira"]),
            ("", vec![]),
        ] {
            assert_eq!(split(&[], credit), expected, "{credit}");
        }
    }

    #[test]
    fn a_title_names_its_guests() {
        for (title, expected) in [
            ("Hall of Fame (feat. will.i.am)", Some("will.i.am")),
            ("Song [Ft. A & B] [Remastered]", Some("A & B")),
            ("Song featuring A, B - Radio Edit", Some("A, B")),
            ("Song feat. Jay-Z", Some("Jay-Z")),
            ("Song (Live) (feat. A)", Some("A")),
            ("Featuring", None),
            ("Defeat the Odds", None),
            ("Soft Landing", None),
        ] {
            assert_eq!(guests_in_title(title), expected, "{title}");
        }
    }

    #[test]
    fn band_names_stay_whole() {
        for band in [
            "Simon & Garfunkel",
            "simon and garfunkel",
            "Earth, Wind & Fire",
            "Tyler, The Creator",
            "Florence + The Machine",
            "Florence & The Machine",
            "Bob Marley & The Wailers",
            "AC/DC",
            "Florence and the Something",
            "Lil Nas X",
        ] {
            assert_eq!(split(&[], band), [band]);
        }
        assert_eq!(
            split(&[], "Earth, Wind & Fire, Dua Lipa"),
            ["Earth, Wind & Fire", "Dua Lipa"]
        );
    }

    #[test]
    fn the_library_decides_what_the_text_cannot() {
        // Many songs by the pair and none by either alone: a duo.
        assert_eq!(split(&["Kit & Kat"; 4], "Kit & Kat"), ["Kit & Kat"]);
        // One of them has songs of their own: two artists.
        assert_eq!(
            split(
                &["Kit & Kat", "Kit & Kat", "Kit & Kat", "Kit & Kat", "Kat"],
                "Kit & Kat"
            ),
            ["Kit", "Kat"]
        );
        // "and" splits only between artists who are credited alone.
        assert_eq!(split(&["Kit", "Kat"], "Kit and Kat"), ["Kit", "Kat"]);
        assert_eq!(split(&["Kit"], "Kit and Kat"), ["Kit and Kat"]);
    }

    #[test]
    fn a_credit_matches_each_artist_and_itself() {
        let names = ArtistNames::learn(std::iter::empty());
        for artist in ["ana", "ben", "ana & ben"] {
            assert!(names.credits("Ana & Ben", &fold_case(artist)));
        }
        assert!(!names.credits("Ana & Ben", &fold_case("Cy")));
    }
}
