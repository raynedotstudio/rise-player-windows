//! Everyone who made a song: who performs it, who wrote it, and who produced and engineered it.

use std::collections::HashSet;
use std::sync::LazyLock;

use regex::Regex;
use serde::Serialize;
use unicode_normalization::char::is_combining_mark;
use unicode_normalization::UnicodeNormalization;

use crate::text::{is_blank, pattern, same_ignoring_case};

/// The groups credits are shown in.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Section {
    Performers,
    Writers,
    Production,
}

/// One person's part in a song.
#[derive(Debug, Clone, PartialEq, Eq)]
struct Entry {
    section: Section,
    name: String,
    /// A word the shell translates ("Producer"), or an instrument's own name.
    role: String,
}

/// A person or group and everything they did, within one section.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Person {
    pub name: String,
    pub roles: Vec<String>,
}

/// What is known about who made a song.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct Credits {
    entries: Vec<Entry>,
    /// Whether MusicBrainz supplied any of them, which is then said under them.
    pub from_music_brainz: bool,
}

/// The credits as they are shown: each person once in a section, in the order they are credited.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct People {
    pub performers: Vec<Person>,
    pub writers: Vec<Person>,
    pub production: Vec<Person>,
    pub from_music_brainz: bool,
}

impl Credits {
    pub fn add(&mut self, section: Section, name: &str, role: &str) {
        if !is_blank(name) {
            self.entries.push(Entry {
                section,
                name: name.trim().to_owned(),
                role: role.to_owned(),
            });
        }
    }

    pub fn is_empty(&self) -> bool {
        self.entries.is_empty()
    }

    pub fn has(&self, section: Section) -> bool {
        self.entries.iter().any(|entry| entry.section == section)
    }

    /// These credits, with the ones only `other` knows added.
    pub fn with(mut self, other: Self) -> Self {
        self.entries.extend(other.entries);
        self.from_music_brainz |= other.from_music_brainz;
        self
    }

    pub fn people(&self) -> People {
        People {
            performers: self.of(Section::Performers),
            writers: self.of(Section::Writers),
            production: self.of(Section::Production),
            from_music_brainz: self.from_music_brainz && !self.is_empty(),
        }
    }

    fn of(&self, section: Section) -> Vec<Person> {
        let mut people: Vec<(String, Person)> = Vec::new();
        for entry in self.entries.iter().filter(|e| e.section == section) {
            let key = key(&entry.name);
            let place = people.iter().position(|(known, _)| *known == key);
            let place = place.unwrap_or_else(|| {
                let person = Person {
                    name: entry.name.clone(),
                    roles: Vec::new(),
                };
                people.push((key, person));
                people.len() - 1
            });
            let roles = &mut people[place].1.roles;
            if !roles.iter().any(|r| same_ignoring_case(r, &entry.role)) {
                roles.push(entry.role.clone());
            }
        }
        let credited: HashSet<String> = people.iter().map(|(key, _)| key.clone()).collect();
        let people = people.into_iter().map(|(_, person)| person);
        people
            .filter(|person| !only_joins(&person.name, &credited))
            .collect()
    }
}

static BETWEEN_NAMES: LazyLock<Regex> =
    LazyLock::new(|| pattern(r"(?i)[,;&/]|\s(?:and|with|x|feat\.?|ft\.?|featuring)\s"));

/// A file often names everyone in one go ("Clean Bandit, Sean Paul & Anne-Marie"), which says
/// nothing new once each of them is credited. "Simon & Garfunkel" stays, as neither half is
/// credited alone.
fn only_joins(name: &str, credited: &HashSet<String>) -> bool {
    let parts = BETWEEN_NAMES.split(name).filter(|part| !is_blank(part));
    let parts: Vec<String> = parts.map(key).collect();
    parts.len() > 1 && parts.iter().all(|part| credited.contains(part))
}

/// "Anne-Marie" is written with different hyphens in different places, and names with and without
/// their accents.
fn key(name: &str) -> String {
    let letters = name
        .nfd()
        .filter(|&c| c.is_alphanumeric() && !is_combining_mark(c));
    let key: String = letters.flat_map(char::to_uppercase).collect();
    if key.is_empty() {
        name.to_owned()
    } else {
        key
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn performers(names: &[&str]) -> Credits {
        let mut credits = Credits::default();
        for name in names {
            credits.add(Section::Performers, name, "Performer");
        }
        credits
    }

    #[test]
    fn a_name_that_only_joins_others_is_left_out() {
        let together = performers(&["Clean Bandit, Sean Paul & Anne-Marie", "Simon & Garfunkel"]);
        assert_eq!(together.people().performers.len(), 2);
        let apart = performers(&["Clean Bandit", "Sean Paul", "Anne‐Marie"]);
        let people = together.with(apart).people().performers;
        let names: Vec<&str> = people.iter().map(|p| p.name.as_str()).collect();
        assert_eq!(
            names,
            [
                "Simon & Garfunkel",
                "Clean Bandit",
                "Sean Paul",
                "Anne‐Marie"
            ]
        );
    }

    #[test]
    fn the_same_person_from_two_sources_is_one() {
        let mut file = Credits::default();
        file.add(Section::Writers, "Beyoncé", "Composer");
        let mut online = Credits {
            from_music_brainz: true,
            ..Credits::default()
        };
        online.add(Section::Writers, "BEYONCE", "Lyricist");
        online.add(Section::Writers, " Beyoncé ", "composer");
        online.add(Section::Writers, " ", "Composer");

        assert!(!file.people().from_music_brainz);
        let people = file.with(online).people();
        assert!(people.from_music_brainz);
        assert_eq!(people.writers.len(), 1);
        assert_eq!(people.writers[0].name, "Beyoncé");
        assert_eq!(people.writers[0].roles, ["Composer", "Lyricist"]);
    }
}
