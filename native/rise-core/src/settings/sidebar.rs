//! The sidebar's sections and items: what they are by default, and reconciling a stored layout
//! with them.

use serde::{Deserialize, Serialize};

/// Every section with its items, in the default order.
const SECTIONS: [(&str, &[&str]); 3] = [
    (
        "general",
        &["home", "playlists", "devices", "network", "cd", "search"],
    ),
    ("music", &["explore", "songs", "albums", "artists"]),
    ("videos", &["videos"]),
];

/// Items that start hidden; the user can turn them on in the sidebar settings.
const HIDDEN: &[&str] = &["network"];

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct SidebarItem {
    pub id: String,
    pub visible: bool,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SidebarSection {
    pub id: String,
    pub visible: bool,
    pub show_header: bool,
    pub items: Vec<SidebarItem>,
}

fn default_item(id: &str) -> SidebarItem {
    SidebarItem {
        id: id.to_owned(),
        visible: !HIDDEN.contains(&id),
    }
}

pub fn default_layout() -> Vec<SidebarSection> {
    SECTIONS
        .iter()
        .map(|(id, items)| SidebarSection {
            id: (*id).to_owned(),
            visible: true,
            show_header: true,
            items: items.iter().map(|item| default_item(item)).collect(),
        })
        .collect()
}

/// Reconciles a stored layout with the known items: drops unknown and repeated entries, and adds
/// missing ones where they belong.
pub fn normalise(stored: &[SidebarSection]) -> Vec<SidebarSection> {
    let mut layout: Vec<SidebarSection> = Vec::new();
    for section in stored {
        let Some((_, known)) = SECTIONS.iter().find(|(id, _)| *id == section.id) else {
            continue;
        };
        if layout.iter().any(|own| own.id == section.id) {
            continue;
        }
        let mut items: Vec<SidebarItem> = Vec::new();
        for item in &section.items {
            if known.contains(&item.id.as_str()) && !items.iter().any(|own| own.id == item.id) {
                items.push(item.clone());
            }
        }
        // An item newer than the stored layout goes after the item it follows by default, or first
        // when it leads.
        let mut place = 0;
        for id in *known {
            if let Some(own) = items.iter().position(|item| item.id == *id) {
                place = own + 1;
            } else {
                items.insert(place, default_item(id));
                place += 1;
            }
        }
        layout.push(SidebarSection {
            items,
            ..section.clone()
        });
    }
    for section in default_layout() {
        if !layout.iter().any(|own| own.id == section.id) {
            layout.push(section);
        }
    }
    layout
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn stored_order_is_kept_and_gaps_are_filled() {
        let stored = [
            SidebarSection {
                id: "music".into(),
                visible: false,
                show_header: false,
                items: ["albums", "songs", "gone", "songs"]
                    .map(default_item)
                    .to_vec(),
            },
            SidebarSection {
                id: "gone".into(),
                visible: true,
                show_header: true,
                items: Vec::new(),
            },
        ];
        let layout = normalise(&stored);
        let ids: Vec<_> = layout.iter().map(|section| section.id.as_str()).collect();
        assert_eq!(ids, ["music", "general", "videos"]);
        assert!(!layout[0].visible);
        let items: Vec<_> = layout[0]
            .items
            .iter()
            .map(|item| item.id.as_str())
            .collect();
        assert_eq!(items, ["explore", "albums", "artists", "songs"]);
        assert_eq!(normalise(&[]), default_layout());
    }
}
