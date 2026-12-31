//! The sidebar: its pages, the groups they are in, and reconciling a stored layout with them.

use std::collections::HashSet;

use serde::{Deserialize, Serialize};

/// What the sidebar has by default.
enum Known {
    Page(&'static str),
    Group {
        id: &'static str,
        collapsible: bool,
        items: &'static [Known],
    },
}

const DEFAULT: &[Known] = &[
    Known::Page("home"),
    Known::Page("explore"),
    Known::Page("search"),
    Known::Page("playlists"),
    Known::Group {
        id: "group:devices",
        collapsible: false,
        items: &[
            Known::Page("devices"),
            Known::Page("cd"),
            Known::Page("dvd"),
        ],
    },
    Known::Group {
        id: "group:library",
        collapsible: false,
        items: &[
            Known::Group {
                id: "group:music",
                collapsible: true,
                items: &[
                    Known::Page("songs"),
                    Known::Page("artists"),
                    Known::Page("albums"),
                ],
            },
            Known::Group {
                id: "group:videos",
                collapsible: true,
                items: &[Known::Page("videos")],
            },
        ],
    },
];

/// What the identifiers of the groups the user added begin with.
const ADDED: &str = "added:";

/// How many groups can be inside each other.
const DEPTH: usize = 2;

/// The form in which a layout is kept. The one before had no groups inside others.
const VERSION: u32 = 2;

/// A page of the sidebar, or a group of them.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Entry {
    pub id: String,
    #[serde(default = "yes")]
    pub visible: bool,
    #[serde(default)]
    pub group: Option<Group>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Group {
    #[serde(default = "yes")]
    pub show_header: bool,
    /// Whether it can be folded away under its title, which it then always has.
    #[serde(default)]
    pub collapsible: bool,
    /// Whether it is open. Only matters while it can be folded away.
    #[serde(default = "yes")]
    pub expanded: bool,
    /// What the user called a group they added. The others have none.
    #[serde(default)]
    pub name: Option<String>,
    #[serde(default)]
    pub items: Vec<Entry>,
}

const fn yes() -> bool {
    true
}

impl Known {
    const fn id(&self) -> &'static str {
        match self {
            Self::Page(id) | Self::Group { id, .. } => id,
        }
    }

    const fn items(&self) -> &'static [Self] {
        match self {
            Self::Page(_) => &[],
            Self::Group { items, .. } => items,
        }
    }

    fn find(id: &str, within: &'static [Self]) -> Option<&'static Self> {
        within.iter().find_map(|known| {
            if known.id() == id {
                Some(known)
            } else {
                Self::find(id, known.items())
            }
        })
    }

    /// As an entry with nothing in it yet.
    fn entry(&self) -> Entry {
        let group = match self {
            Self::Page(_) => None,
            Self::Group { collapsible, .. } => Some(Group {
                show_header: true,
                collapsible: *collapsible,
                expanded: true,
                name: None,
                items: Vec::new(),
            }),
        };
        Entry {
            id: self.id().to_owned(),
            visible: true,
            group,
        }
    }
}

impl Entry {
    /// How many groups deep it is, itself included.
    fn depth(&self) -> usize {
        self.group.as_ref().map_or(0, |group| {
            1 + group.items.iter().map(Self::depth).max().unwrap_or(0)
        })
    }
}

/// The name of an added group, if it can be one.
fn name_of(text: &str) -> Option<String> {
    let name = text.trim();
    (!name.is_empty()).then(|| name.to_owned())
}

fn find_mut<'a>(entries: &'a mut [Entry], id: &str) -> Option<&'a mut Entry> {
    for entry in entries {
        if entry.id == id {
            return Some(entry);
        }
        if let Some(group) = &mut entry.group {
            if let Some(found) = find_mut(&mut group.items, id) {
                return Some(found);
            }
        }
    }
    None
}

/// What a group holds; no name is the sidebar itself.
fn items_mut<'a>(layout: &'a mut Vec<Entry>, group: &str) -> Option<&'a mut Vec<Entry>> {
    if group.is_empty() {
        return Some(layout);
    }
    let group = find_mut(layout, group)?.group.as_mut()?;
    Some(&mut group.items)
}

/// The entries an entry stands among, and its place there.
fn among<'a>(entries: &'a mut Vec<Entry>, id: &str) -> Option<(&'a mut Vec<Entry>, usize)> {
    if let Some(at) = entries.iter().position(|entry| entry.id == id) {
        return Some((entries, at));
    }
    entries
        .iter_mut()
        .filter_map(|entry| entry.group.as_mut())
        .find_map(|group| among(&mut group.items, id))
}

/// How many more groups can go inside this one.
fn room_in(entries: &[Entry], group: &str, room: usize) -> Option<usize> {
    if group.is_empty() {
        return Some(room);
    }
    entries.iter().find_map(|entry| {
        let own = entry.group.as_ref()?;
        if entry.id == group {
            Some(room.saturating_sub(1))
        } else {
            room_in(&own.items, group, room.saturating_sub(1))
        }
    })
}

pub fn default_layout() -> Vec<Entry> {
    normalise(&[])
}

/// Reconciles a stored layout with what is known: drops unknown and repeated entries, and adds
/// missing ones where they belong. Anything can have been moved anywhere.
fn normalise(stored: &[Entry]) -> Vec<Entry> {
    let mut placed = HashSet::new();
    let mut layout = keep(stored, DEPTH, &mut placed);
    fill(&mut layout, "", DEFAULT, &mut placed);
    layout
}

fn keep(stored: &[Entry], room: usize, placed: &mut HashSet<String>) -> Vec<Entry> {
    let mut kept = Vec::new();
    for entry in stored {
        let known = Known::find(&entry.id, DEFAULT);
        let (group, name) = match (known, &entry.group) {
            (Some(Known::Page(_)), _) => (None, None),
            (Some(Known::Group { .. }), Some(group)) => (Some(group), None),
            (None, Some(group)) if entry.id.starts_with(ADDED) => {
                let Some(name) = group.name.as_deref().and_then(name_of) else {
                    continue;
                };
                (Some(group), Some(name))
            }
            _ => continue,
        };
        if (group.is_some() && room == 0) || !placed.insert(entry.id.clone()) {
            continue;
        }
        kept.push(Entry {
            group: group.map(|group| Group {
                name,
                items: keep(&group.items, room - 1, placed),
                ..group.clone()
            }),
            ..entry.clone()
        });
    }
    kept
}

/// An entry newer than the stored layout goes after the one it follows by default, or first when it
/// leads.
fn fill(layout: &mut Vec<Entry>, group: &str, known: &[Known], placed: &mut HashSet<String>) {
    let Some(items) = items_mut(layout, group) else {
        return;
    };
    let mut place = 0;
    for own in known {
        if let Some(at) = items.iter().position(|entry| entry.id == own.id()) {
            place = at + 1;
        } else if placed.insert(own.id().to_owned()) {
            items.insert(place, own.entry());
            place += 1;
        }
    }
    for own in known {
        fill(layout, own.id(), own.items(), placed);
    }
}

#[derive(Serialize, Deserialize)]
struct Kept {
    version: u32,
    items: Vec<Entry>,
}

/// How earlier builds kept a layout.
#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct OldItem {
    id: Option<String>,
    #[serde(default = "yes")]
    visible: bool,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct OldSection {
    id: Option<String>,
    #[serde(default = "yes")]
    visible: bool,
    items: Option<Vec<Option<OldItem>>>,
}

/// Reads the layout from the settings: the default one when there is none, or it is damaged.
pub fn read(text: &str) -> Vec<Entry> {
    if let Ok(kept) = serde_json::from_str::<Kept>(text) {
        return normalise(&kept.items);
    }
    from_old(serde_json::from_str(text).unwrap_or_default())
}

/// The sidebar was arranged anew since, so of a layout from before only what was hidden is kept.
fn from_old(sections: Vec<Option<OldSection>>) -> Vec<Entry> {
    let mut layout = default_layout();
    let mut hide = |id: &str| {
        if let Some(entry) = find_mut(&mut layout, id) {
            entry.visible = false;
        }
    };
    for section in sections.into_iter().flatten() {
        let group = match section.id.as_deref() {
            Some("music") => Some("group:music"),
            Some("videos") => Some("group:videos"),
            _ => None,
        };
        if let (false, Some(group)) = (section.visible, group) {
            hide(group);
        }
        // The pages of the first section are in no group now.
        let are_hidden = !section.visible && group.is_none();
        for item in section.items.into_iter().flatten().flatten() {
            if let (true, Some(id)) = (are_hidden || !item.visible, item.id) {
                hide(&id);
            }
        }
    }
    layout
}

/// The layout as the settings keep it.
pub fn format(layout: &[Entry]) -> String {
    let kept = Kept {
        version: VERSION,
        items: layout.to_vec(),
    };
    serde_json::to_string(&kept).unwrap_or_default()
}

/// Something the user does to a page or a group.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Edit {
    /// Moves it among those it stands with.
    Top,
    Up,
    Down,
    Bottom,
    Hide,
}

/// The layout after an edit. `None` when it has no such entry.
pub fn edit(mut layout: Vec<Entry>, id: &str, edit: Edit) -> Option<Vec<Entry>> {
    let (entries, from) = among(&mut layout, id)?;
    let last = entries.len() - 1;
    let to = match edit {
        Edit::Top => 0,
        Edit::Up => from.saturating_sub(1),
        Edit::Down => last.min(from + 1),
        Edit::Bottom => last,
        Edit::Hide => {
            entries[from].visible = false;
            from
        }
    };
    let moved = entries.remove(from);
    entries.insert(to, moved);
    Some(layout)
}

/// Puts a page or a group in a group, or in the sidebar itself when that has no name, ahead of
/// another entry there or at the end. `None` when the layout has no such entry or group, or the
/// groups would be too deep inside each other.
pub fn place(
    mut layout: Vec<Entry>,
    id: &str,
    group: &str,
    before: Option<&str>,
) -> Option<Vec<Entry>> {
    if before == Some(id) {
        return Some(layout);
    }
    let (entries, from) = among(&mut layout, id)?;
    let moved = entries.remove(from);
    // A group cannot be put inside itself: it is not there any more.
    if moved.depth() > room_in(&layout, group, DEPTH)? {
        return None;
    }
    let items = items_mut(&mut layout, group)?;
    let to = before
        .and_then(|before| items.iter().position(|own| own.id == before))
        .unwrap_or(items.len());
    items.insert(to, moved);
    Some(layout)
}

/// Adds an empty group at the end. `None` without a name.
pub fn add_group(mut layout: Vec<Entry>, name: &str) -> Option<Vec<Entry>> {
    fn last(entries: &[Entry]) -> u32 {
        let of = |entry: &Entry| {
            let own = entry.id.strip_prefix(ADDED).and_then(|id| id.parse().ok());
            let inside = entry.group.as_ref().map_or(0, |group| last(&group.items));
            inside.max(own.unwrap_or(0))
        };
        entries.iter().map(of).max().unwrap_or(0)
    }
    let name = name_of(name)?;
    layout.push(Entry {
        id: format!("{ADDED}{}", last(&layout).saturating_add(1)),
        visible: true,
        group: Some(Group {
            show_header: true,
            collapsible: false,
            expanded: true,
            name: Some(name),
            items: Vec::new(),
        }),
    });
    Some(layout)
}

/// Renames a group the user added. `None` when there is no such group, or no name.
pub fn rename_group(mut layout: Vec<Entry>, id: &str, name: &str) -> Option<Vec<Entry>> {
    let own = &mut find_mut(&mut layout, id)?.group.as_mut()?.name;
    own.as_ref()?;
    *own = Some(name_of(name)?);
    Some(layout)
}

/// Removes a group the user added. Its pages go back to where they are by default, and stay shown or
/// hidden; the groups in it take its place. `None` when there is no such group.
pub fn remove_group(mut layout: Vec<Entry>, id: &str) -> Option<Vec<Entry>> {
    let (entries, at) = among(&mut layout, id)?;
    entries[at].group.as_ref()?.name.as_ref()?;
    let (groups, pages): (Vec<_>, Vec<_>) = entries
        .remove(at)
        .group?
        .items
        .into_iter()
        .partition(|entry| entry.group.is_some());
    entries.splice(at..at, groups);
    let mut layout = normalise(&layout);
    for page in pages {
        if let Some(own) = find_mut(&mut layout, &page.id) {
            own.visible = page.visible;
        }
    }
    Some(layout)
}

#[cfg(test)]
mod tests {
    use super::*;

    /// The layout in one line, as `home library[songs videos]`.
    fn told(entries: &[Entry]) -> String {
        let tell = |entry: &Entry| match &entry.group {
            Some(group) => format!("{}[{}]", entry.id, told(&group.items)),
            None => entry.id.clone(),
        };
        entries.iter().map(tell).collect::<Vec<_>>().join(" ")
    }

    fn is_visible(layout: &mut [Entry], id: &str) -> bool {
        find_mut(layout, id).expect("an entry").visible
    }

    const ALL: &str = "home explore search playlists group:devices[devices cd dvd] \
        group:library[group:music[songs artists albums] group:videos[videos]]";

    #[test]
    fn the_default_is_in_groups() {
        let mut layout = default_layout();
        assert_eq!(told(&layout), ALL);
        for (id, collapsible) in [
            ("group:devices", false),
            ("group:library", false),
            ("group:music", true),
            ("group:videos", true),
        ] {
            let group = find_mut(&mut layout, id).and_then(|own| own.group.as_ref());
            assert_eq!(group.map(|group| group.collapsible), Some(collapsible));
        }
        assert_eq!(read(&format(&layout)), layout);
    }

    #[test]
    fn stored_order_is_kept_and_gaps_are_filled() {
        let layout = read(
            r#"{"version":2,"items":[{"id":"network"},{"id":"songs","visible":false},{"id":"home"},{"id":"songs"},
            {"id":"added:1","group":{"items":[]}},
            {"id":"group:library","group":{"collapsible":true,"expanded":false,"items":[{"id":"explore"}]}}]}"#,
        );
        assert_eq!(
            told(&layout),
            "songs home search playlists group:devices[devices cd dvd] \
            group:library[group:music[artists albums] group:videos[videos] explore]"
        );
        assert!(!layout[0].visible);
        let library = layout[5].group.as_ref().expect("a group");
        assert!(library.collapsible && !library.expanded && library.show_header);
        assert_eq!(read(&format(&layout)), layout);
    }

    #[test]
    fn a_layout_from_before_keeps_what_was_hidden() {
        let mut layout = read(
            r#"[null,{"Id":"videos","Visible":false,"Items":[{"Id":"videos"}]},
            {"Id":"music","Items":[{"Id":"songs","Visible":false},null,{"Id":null},{"Id":"albums"}]},
            {"Id":"general","Items":[{"Id":"search","Visible":false},{"Id":"network","Visible":false}]}]"#,
        );
        assert_eq!(told(&layout), ALL);
        for id in ["group:videos", "songs", "search"] {
            assert!(!is_visible(&mut layout, id), "{id}");
        }
        for id in ["group:music", "albums", "videos", "home"] {
            assert!(is_visible(&mut layout, id), "{id}");
        }
        let mut layout = read(r#"[{"Id":"general","Visible":false,"Items":[{"Id":"home"}]}]"#);
        assert!(!is_visible(&mut layout, "home"));
        for damaged in ["", "null", "[", r#"{"Id":"music"}"#, r#"{"version":2}"#] {
            assert_eq!(read(damaged), default_layout(), "{damaged}");
        }
    }

    #[test]
    fn an_entry_moves_among_those_it_stands_with() {
        let after = |id: &str, change| Some(told(&edit(default_layout(), id, change)?));
        let music = |order: &str| Some(ALL.replace("songs artists albums", order));
        assert_eq!(after("albums", Edit::Top), music("albums songs artists"));
        assert_eq!(after("albums", Edit::Up), music("songs albums artists"));
        assert_eq!(after("songs", Edit::Down), music("artists songs albums"));
        assert_eq!(after("songs", Edit::Bottom), music("artists albums songs"));
        assert_eq!(after("songs", Edit::Up), Some(ALL.to_owned()));
        assert_eq!(after("group:library", Edit::Down), Some(ALL.to_owned()));
        assert_eq!(after("gone", Edit::Top), None);

        let mut layout = edit(default_layout(), "group:music", Edit::Hide).expect("a group");
        assert_eq!(told(&layout), ALL);
        assert!(!is_visible(&mut layout, "group:music") && is_visible(&mut layout, "songs"));
    }

    #[test]
    fn anything_can_go_between_the_groups_or_into_them() {
        let put = |layout: Vec<Entry>, id: &str, group: &str, before| {
            let layout = place(layout, id, group, before)?;
            assert_eq!(read(&format(&layout)), layout);
            Some(layout)
        };
        let layout = put(default_layout(), "songs", "", Some("group:library")).expect("both");
        let layout = put(layout, "group:videos", "", Some("home")).expect("both");
        let layout = put(layout, "home", "group:music", None).expect("both");
        assert_eq!(
            told(&layout),
            "group:videos[videos] explore search playlists group:devices[devices cd dvd] songs \
            group:library[group:music[artists albums home]]"
        );
        assert_eq!(
            put(layout.clone(), "home", "group:music", Some("home")),
            Some(layout.clone())
        );
        assert_eq!(put(layout.clone(), "gone", "", None), None);
        assert_eq!(put(layout.clone(), "home", "gone", None), None);
        assert_eq!(put(layout, "home", "playlists", None), None);
    }

    #[test]
    fn groups_are_only_so_deep() {
        let layout = default_layout();
        let into = |id: &str, group: &str| place(layout.clone(), id, group, None).is_some();
        assert!(into("group:devices", "group:library"));
        assert!(!into("group:devices", "group:music"));
        assert!(!into("group:library", "group:devices"));
        assert!(!into("group:library", "group:library"));
        assert!(!into("group:library", "group:music"));
        assert!(into("group:music", ""));
    }

    #[test]
    fn a_group_can_be_added_and_removed() {
        let layout = add_group(default_layout(), " Mine ").expect("a name");
        let layout = add_group(layout, "Other").expect("a name");
        let mine = layout[6].id.clone();
        assert_ne!(mine, layout[7].id);
        let layout = place(layout, "songs", &mine, None).expect("both");
        let layout = place(layout, "group:videos", &mine, None).expect("both");
        let layout = edit(layout, "songs", Edit::Hide).expect("a page");
        let layout = rename_group(layout, &mine, "Favourites").expect("a group");
        let name = layout[6].group.as_ref().and_then(|own| own.name.as_deref());
        assert_eq!(name, Some("Favourites"));
        assert_eq!(read(&format(&layout)), layout);

        let mut layout = remove_group(layout, &mine).expect("a group");
        assert_eq!(
            told(&layout),
            "home explore search playlists group:devices[devices cd dvd] \
            group:library[group:music[songs artists albums]] group:videos[videos] added:2[]"
        );
        assert!(!is_visible(&mut layout, "songs"));

        // Only what the user added can go or be renamed, and every one needs a name.
        assert_eq!(remove_group(layout.clone(), "group:music"), None);
        assert_eq!(remove_group(layout.clone(), "songs"), None);
        assert_eq!(rename_group(layout.clone(), "group:music", "Tunes"), None);
        assert_eq!(rename_group(layout.clone(), "added:2", " "), None);
        assert_eq!(add_group(layout, ""), None);
    }
}
