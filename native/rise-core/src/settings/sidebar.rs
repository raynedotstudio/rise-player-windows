//! The sidebar's sections and items: what they are by default, and reconciling a stored layout
//! with them.

use serde::{Deserialize, Serialize};

/// Every section with its items, in the default order.
const SECTIONS: [(&str, &[&str]); 3] = [
    (
        "general",
        &[
            "home",
            "playlists",
            "devices",
            "network",
            "cd",
            "dvd",
            "search",
        ],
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
fn normalise(stored: &[SidebarSection]) -> Vec<SidebarSection> {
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

/// How a layout is kept in the settings. Earlier builds wrote these names, so they must not change.
#[derive(Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
struct KeptItem {
    id: Option<String>,
    #[serde(default = "is_shown")]
    visible: bool,
}

#[derive(Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
struct KeptSection {
    id: Option<String>,
    #[serde(default = "is_shown")]
    visible: bool,
    #[serde(default = "is_shown")]
    show_header: bool,
    items: Option<Vec<Option<KeptItem>>>,
}

const fn is_shown() -> bool {
    true
}

/// Reads the layout from the settings: the default one when there is none, or it is damaged. A
/// damaged part is passed over.
pub fn read(text: &str) -> Vec<SidebarSection> {
    let kept: Vec<Option<KeptSection>> = serde_json::from_str(text).unwrap_or_default();
    let sections = kept.into_iter().flatten().filter_map(|section| {
        let items = section.items.unwrap_or_default().into_iter().flatten();
        Some(SidebarSection {
            id: section.id?,
            visible: section.visible,
            show_header: section.show_header,
            items: items
                .filter_map(|item| {
                    Some(SidebarItem {
                        id: item.id?,
                        visible: item.visible,
                    })
                })
                .collect(),
        })
    });
    normalise(&sections.collect::<Vec<_>>())
}

/// The layout as the settings keep it.
pub fn format(layout: &[SidebarSection]) -> String {
    let kept = layout.iter().map(|section| KeptSection {
        id: Some(section.id.clone()),
        visible: section.visible,
        show_header: section.show_header,
        items: Some(
            section
                .items
                .iter()
                .map(|item| {
                    Some(KeptItem {
                        id: Some(item.id.clone()),
                        visible: item.visible,
                    })
                })
                .collect(),
        ),
    });
    serde_json::to_string(&kept.collect::<Vec<_>>()).unwrap_or_default()
}

/// Something the user does to a sidebar.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Edit {
    /// Moves the item within its section.
    Top,
    Up,
    Down,
    Bottom,
    HideItem,
    /// Hides the whole section, whichever item was asked about.
    HideSection,
}

/// The layout after an edit. `None` when it has no such section or item.
pub fn edit(
    mut layout: Vec<SidebarSection>,
    section: &str,
    item: &str,
    edit: Edit,
) -> Option<Vec<SidebarSection>> {
    let section = layout.iter_mut().find(|own| own.id == section)?;
    if edit == Edit::HideSection {
        section.visible = false;
        return Some(layout);
    }
    let from = section.items.iter().position(|own| own.id == item)?;
    let last = section.items.len() - 1;
    let to = match edit {
        Edit::Top => 0,
        Edit::Up => from.saturating_sub(1),
        Edit::Down => last.min(from + 1),
        Edit::Bottom => last,
        Edit::HideItem | Edit::HideSection => {
            section.items[from].visible = false;
            from
        }
    };
    let moved = section.items.remove(from);
    section.items.insert(to, moved);
    Some(layout)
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

    #[test]
    fn a_layout_is_kept_as_earlier_builds_wrote_it() {
        let text = r#"[null,{"Id":"music","Visible":false,"ShowHeader":false,
            "Items":[{"Id":"songs","Visible":false},null,{"Id":null},{"Id":"albums"}]},{"Id":"videos"}]"#;
        let layout = read(text);
        assert_eq!(layout[0].id, "music");
        assert!(!layout[0].visible && !layout[0].show_header);
        let songs = layout[0].items.iter().find(|item| item.id == "songs");
        assert!(songs.is_some_and(|songs| !songs.visible));
        assert!(layout[1].visible && layout[1].show_header);
        let kept = format(&layout);
        assert!(kept.starts_with(
            r#"[{"Id":"music","Visible":false,"ShowHeader":false,"Items":[{"Id":"explore","Visible":true}"#
        ));
        assert_eq!(read(&kept), layout);
        for damaged in ["", "null", "[", r#"{"Id":"music"}"#] {
            assert_eq!(read(damaged), default_layout(), "{damaged}");
        }
    }

    #[test]
    fn items_move_within_their_section() {
        let music = |item: &str, change| -> Option<Vec<String>> {
            let layout = edit(default_layout(), "music", item, change)?;
            Some(layout[1].items.iter().map(|own| own.id.clone()).collect())
        };
        let order = |ids: [&str; 4]| Some(ids.map(str::to_owned).to_vec());
        let same = order(["explore", "songs", "albums", "artists"]);
        assert_eq!(
            music("artists", Edit::Top),
            order(["artists", "explore", "songs", "albums"])
        );
        assert_eq!(
            music("artists", Edit::Up),
            order(["explore", "songs", "artists", "albums"])
        );
        assert_eq!(
            music("songs", Edit::Down),
            order(["explore", "albums", "songs", "artists"])
        );
        assert_eq!(
            music("songs", Edit::Bottom),
            order(["explore", "albums", "artists", "songs"])
        );
        assert_eq!(music("explore", Edit::Up), same);
        assert_eq!(music("artists", Edit::Down), same);
        assert_eq!(music("gone", Edit::Top), None);
        assert_eq!(edit(default_layout(), "gone", "songs", Edit::Top), None);
    }

    #[test]
    fn what_is_hidden_keeps_its_place() {
        let layout = edit(default_layout(), "music", "songs", Edit::HideItem).expect("an item");
        assert!(layout[1].visible);
        assert_eq!(layout[1].items[1].id, "songs");
        assert!(!layout[1].items[1].visible);
        let layout = edit(layout, "music", "", Edit::HideSection).expect("a section");
        assert!(!layout[1].visible && layout[0].visible);
    }
}
