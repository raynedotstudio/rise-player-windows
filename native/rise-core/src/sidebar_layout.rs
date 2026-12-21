#[repr(u8)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum SidebarMoveKind {
    Top = 0,
    Up = 1,
    Down = 2,
    Bottom = 3,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct SidebarItem {
    pub id: String,
    pub visible: bool,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct SidebarSection {
    pub id: String,
    pub visible: bool,
    pub show_header: bool,
    pub items: Vec<SidebarItem>,
}

pub const SECTION_GENERAL: &str = "general";
pub const SECTION_MUSIC: &str = "music";
pub const SECTION_VIDEOS: &str = "videos";

fn default_items_for(section_id: &str) -> &'static [&'static str] {
    match section_id {
        SECTION_GENERAL => &["home", "playlists", "devices", "network", "cd", "search"],
        SECTION_MUSIC => &["songs", "albums", "artists"],
        SECTION_VIDEOS => &["videos"],
        _ => &[],
    }
}

fn is_default_hidden(item_id: &str) -> bool {
    matches!(item_id, "network")
}

pub fn default_sidebar_layout() -> Vec<SidebarSection> {
    [SECTION_GENERAL, SECTION_MUSIC, SECTION_VIDEOS]
        .iter()
        .map(|&id| SidebarSection {
            id: id.to_owned(),
            visible: true,
            show_header: true,
            items: default_items_for(id)
                .iter()
                .map(|&item_id| SidebarItem {
                    id: item_id.to_owned(),
                    visible: !is_default_hidden(item_id),
                })
                .collect(),
        })
        .collect()
}

pub fn normalise_sidebar_layout(stored: Option<&[SidebarSection]>) -> Vec<SidebarSection> {
    let defaults = default_sidebar_layout();
    let Some(stored) = stored else {
        return defaults;
    };

    let mut ordered: Vec<SidebarSection> = Vec::new();
    for s in stored {
        let Some(template) = defaults.iter().find(|r| r.id == s.id) else {
            continue;
        };
        if ordered.iter().any(|o| o.id == s.id) {
            continue;
        }
        let known = default_items_for(&template.id);
        let mut items: Vec<SidebarItem> = Vec::new();
        for it in &s.items {
            if !known.contains(&it.id.as_str()) || items.iter().any(|x| x.id == it.id) {
                continue;
            }
            items.push(SidebarItem {
                id: it.id.clone(),
                visible: it.visible,
            });
        }
        for &id in known {
            if !items.iter().any(|x| x.id == id) {
                items.push(SidebarItem {
                    id: id.to_owned(),
                    visible: true,
                });
            }
        }
        ordered.push(SidebarSection {
            id: template.id.clone(),
            visible: s.visible,
            show_header: s.show_header,
            items,
        });
    }

    for r in defaults {
        if !ordered.iter().any(|o| o.id == r.id) {
            ordered.push(r);
        }
    }
    ordered
}

pub fn move_sidebar_item(
    layout: &mut [SidebarSection],
    section_id: &str,
    item_id: &str,
    kind: SidebarMoveKind,
) -> bool {
    let Some(section) = layout.iter_mut().find(|s| s.id == section_id) else {
        return false;
    };
    let Some(index) = section.items.iter().position(|i| i.id == item_id) else {
        return false;
    };
    let entry = section.items.remove(index);
    let target = match kind {
        SidebarMoveKind::Top => 0,
        SidebarMoveKind::Up => index.saturating_sub(1),
        SidebarMoveKind::Down => (index + 1).min(section.items.len()),
        SidebarMoveKind::Bottom => section.items.len(),
    };
    section.items.insert(target, entry);
    true
}

pub fn hide_sidebar_item(layout: &mut [SidebarSection], section_id: &str, item_id: &str) -> bool {
    let Some(section) = layout.iter_mut().find(|s| s.id == section_id) else {
        return false;
    };
    let Some(item) = section.items.iter_mut().find(|i| i.id == item_id) else {
        return false;
    };
    item.visible = false;
    true
}

pub fn hide_sidebar_section(layout: &mut [SidebarSection], section_id: &str) -> bool {
    let Some(section) = layout.iter_mut().find(|s| s.id == section_id) else {
        return false;
    };
    section.visible = false;
    true
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn defaults_and_editor_operations() {
        let mut layout = default_sidebar_layout();
        assert_eq!(layout.len(), 3);
        assert!(move_sidebar_item(&mut layout, SECTION_MUSIC, "artists", SidebarMoveKind::Top));
        assert_eq!(layout[1].items[0].id, "artists");
        assert!(hide_sidebar_item(&mut layout, SECTION_MUSIC, "artists"));
        assert!(!layout[1].items[0].visible);
        assert!(hide_sidebar_section(&mut layout, SECTION_VIDEOS));
        assert!(!layout[2].visible);
    }
}
