//! The menu items that native extensions add, which they describe in JSON.

use serde::{Deserialize, Serialize};

use super::manifest::glyph;

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct MenuItem {
    pub title: String,
    /// The request that the item makes.
    pub command: String,
    pub glyph: Option<char>,
    pub shortcut: Option<Shortcut>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Shortcut {
    pub key: String,
    pub ctrl: bool,
    pub shift: bool,
}

/// As an extension wrote it. What has another type than it should counts as left out.
#[derive(Debug, Default, Deserialize)]
#[serde(default)]
struct Written {
    title: serde_json::Value,
    command: serde_json::Value,
    glyph: serde_json::Value,
    shortcut: serde_json::Value,
}

/// Reads an item. `None` when it has no title or does nothing.
pub fn item_of(json: &str) -> Option<MenuItem> {
    let written: Written = serde_json::from_str(json).ok()?;
    let text = |value: &serde_json::Value| {
        let text = value.as_str().unwrap_or_default();
        Some(text.to_owned()).filter(|text| !text.trim().is_empty())
    };
    let is_on = |name: &str| written.shortcut[name] == true;
    let shortcut = text(&written.shortcut["key"]).map(|key| Shortcut {
        key,
        ctrl: is_on("ctrl"),
        shift: is_on("shift"),
    });
    Some(MenuItem {
        title: text(&written.title)?,
        command: text(&written.command)?,
        glyph: written.glyph.as_str().and_then(glyph),
        shortcut,
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn an_item_needs_a_title_and_a_command() {
        let whole =
            r#"{"title":"Info","command":"a.b","glyph":"E8D6","shortcut":{"key":"I","ctrl":true}}"#;
        let item = item_of(whole).expect("item");
        assert_eq!(
            (item.title.as_str(), item.command.as_str()),
            ("Info", "a.b")
        );
        assert_eq!(item.glyph, Some('\u{E8D6}'));
        let shortcut = item.shortcut.expect("shortcut");
        assert!(shortcut.key == "I" && shortcut.ctrl && !shortcut.shift);

        let odd = item_of(r#"{"title":"Info","command":"a.b","glyph":5,"shortcut":"I"}"#);
        let odd = odd.expect("item");
        assert!(odd.glyph.is_none() && odd.shortcut.is_none());
        for none in [
            r#"{"title":"Info"}"#,
            r#"{"title":" ","command":"a"}"#,
            "[]",
            "no",
        ] {
            assert_eq!(item_of(none), None, "{none}");
        }
    }
}
