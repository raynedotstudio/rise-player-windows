//! The devices in the sidebar, which the devices extension lists.

use serde::Serialize;
use serde_json::Value;

const GLYPH: &str = "\u{E88E}";

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Row {
    pub id: String,
    pub name: String,
    pub glyph: String,
    /// The file of a picture, shown instead of the glyph when it exists.
    pub icon_path: Option<String>,
}

/// Reads the extension's list. A device without an id or a name is left out.
pub fn rows(list: &Value) -> Vec<Row> {
    let row = |device: &Value| {
        let text = |name: &str| {
            let text = device[name].as_str().filter(|text| !text.trim().is_empty());
            text.map(str::to_owned)
        };
        Some(Row {
            id: text("id")?,
            name: text("name")?,
            glyph: text("glyph").unwrap_or_else(|| GLYPH.to_owned()),
            icon_path: text("iconPath"),
        })
    };
    list.as_array()
        .into_iter()
        .flatten()
        .filter_map(row)
        .collect()
}

#[cfg(test)]
mod tests {
    use serde_json::json;

    use super::*;

    #[test]
    fn a_device_needs_an_id_and_a_name() {
        let list = json!([
            { "id": "1", "name": "Phone", "glyph": "p", "iconPath": "a.png", "rootPath": "E:" },
            { "id": "2", "name": "Stick", "iconPath": "" },
            { "id": "3", "name": " " },
            { "name": "None" },
            5,
        ]);
        let rows = rows(&list);
        assert_eq!(rows.len(), 2);
        assert_eq!(
            (rows[0].glyph.as_str(), rows[0].icon_path.as_deref()),
            ("p", Some("a.png"))
        );
        assert_eq!(
            (rows[1].glyph.as_str(), rows[1].icon_path.as_deref()),
            (GLYPH, None)
        );
        assert!(super::rows(&Value::Null).is_empty());
    }
}
