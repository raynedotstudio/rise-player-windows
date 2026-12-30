//! The separate values of a field that can have several, as the properties windows edit them.

use serde::Deserialize;

use super::album::{Replace, ValueChange};
use super::{split, BETWEEN};

/// The values in the text of a field. Text that is still as `saved` came from the file, where only
/// `;` separates; otherwise the user may have typed commas.
pub fn values_in(text: &str, saved: &str) -> Vec<String> {
    if text != saved {
        return split(text);
    }
    let parts = text.split(';').map(str::trim);
    parts
        .filter(|part| !part.is_empty())
        .map(str::to_owned)
        .collect()
}

/// The text of a field with these values.
pub fn text_of(values: &[String]) -> String {
    let values = values.iter().map(|value| value.trim());
    let values: Vec<&str> = values.filter(|value| !value.is_empty()).collect();
    let mut text = values.join(BETWEEN);
    // Otherwise the comma would make it two.
    if values.len() == 1 && text.contains(',') && !text.contains(';') {
        text.push(';');
    }
    text
}

/// A value in the list of all the songs of an album have.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct Row {
    /// What the songs have. None for one the user added.
    pub original: Option<String>,
    pub text: String,
    /// Whether it also goes to the songs that do not have it.
    pub is_for_all: bool,
}

/// What to do with the values the songs `had`, from what the list has become. None when nothing.
pub fn change_of(had: &[String], rows: &[Row]) -> Option<ValueChange> {
    let becomes = |value: &String| {
        let row = rows.iter().find(|row| row.original.as_ref() == Some(value));
        row.map_or("", |row| row.text.trim()).to_owned()
    };
    let replace: Vec<Replace> = had
        .iter()
        .map(|from| Replace {
            from: from.clone(),
            to: becomes(from),
        })
        .filter(|value| value.from != value.to)
        .collect();
    let add: Vec<String> = rows
        .iter()
        .filter(|row| row.is_for_all)
        .map(|row| row.text.trim().to_owned())
        .filter(|text| !text.is_empty())
        .collect();
    (!replace.is_empty() || !add.is_empty()).then_some(ValueChange { replace, add })
}

#[cfg(test)]
mod tests {
    use super::*;

    fn all(values: &[&str]) -> Vec<String> {
        values.iter().map(|&value| value.to_owned()).collect()
    }

    #[test]
    fn a_comma_only_separates_what_was_typed() {
        assert_eq!(values_in("Earth, Wind", "Earth, Wind"), ["Earth, Wind"]);
        assert_eq!(values_in("Pop, Rock", ""), ["Pop", "Rock"]);
        assert_eq!(values_in("Pop; Rock, old;", ""), ["Pop", "Rock, old"]);
        assert!(values_in(" ", "").is_empty());
    }

    #[test]
    fn values_come_back_out_of_their_text() {
        for values in [&["Earth, Wind"][..], &["Pop", "Rock, old"], &["Pop"], &[]] {
            assert_eq!(values_in(&text_of(&all(values)), ""), all(values));
        }
        assert_eq!(text_of(&all(&[" Pop ", ""])), "Pop");
    }

    #[test]
    fn a_change_has_what_was_renamed_taken_away_and_added() {
        let row = |original: Option<&str>, text: &str, is_for_all| Row {
            original: original.map(str::to_owned),
            text: text.to_owned(),
            is_for_all,
        };
        let had = all(&["Pop", "Rock", "Jazz"]);
        let same = [
            row(Some("Pop"), "Pop", false),
            row(Some("Rock"), "Rock", false),
            row(Some("Jazz"), " Jazz", false),
        ];
        assert_eq!(change_of(&had, &same), None);
        let rows = [
            row(Some("Pop"), "Pop", true),
            row(Some("Jazz"), "Swing", false),
            row(None, " Folk ", true),
            row(None, " ", true),
        ];
        let change = change_of(&had, &rows).expect("a change");
        let to: Vec<_> = change.replace.iter().map(|r| (&*r.from, &*r.to)).collect();
        assert_eq!(to, [("Rock", ""), ("Jazz", "Swing")]);
        assert_eq!(change.add, ["Pop", "Folk"]);
    }
}
