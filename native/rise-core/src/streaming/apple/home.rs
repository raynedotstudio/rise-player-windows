//! The signed-in home page: profile, storefront, recommendations and charts.

use super::resource::{cover, read_item, scale_square};
use super::COVER_SIZE;
use crate::error::CoreResult;
use crate::streaming::model::{
    AccountProfile, CardSize, Item, ItemKind, Provider, Section, SectionLayout,
};
use crate::streaming::node::{parse, Node};
use crate::text::{contains_ignoring_case, owned, year_of};

/// The profile a listener made in Apple Music.
pub fn parse_profile(json: &[u8]) -> Option<AccountProfile> {
    let root = parse(json).ok()?;
    let profile = Node::of(&root).list("data").next()?.object("attributes");
    Some(AccountProfile {
        name: profile.filled("name")?.to_owned(),
        handle: owned(profile.text("handle")),
        avatar_url: cover(profile),
    })
}

pub fn parse_recommendations(json: &[u8], storefront: &str) -> CoreResult<Vec<Section>> {
    let root = parse(json)?;
    let mut sections = Vec::new();
    for group in Node::of(&root).list("data") {
        let attributes = group.object("attributes");
        let Some(title) = attributes.object("title").filled("stringForDisplay") else {
            continue;
        };
        let items: Vec<Item> = group
            .path(&["relationships", "contents"])
            .list("data")
            .filter_map(|resource| read_item(resource, None, storefront))
            .collect();
        if items.is_empty() {
            continue;
        }
        let kinds: Vec<ItemKind> = items.iter().map(|item| item.kind).collect();
        let (layout, card_size) = shelf_layout(
            attributes.object("display").text("kind"),
            &kinds,
            sections.len(),
        );
        sections.push(Section {
            title: title.to_owned(),
            subtitle: owned(attributes.object("reason").text("stringForDisplay")),
            layout,
            items,
            card_size,
        });
    }
    Ok(sections)
}

/// How Apple Music itself shows a shelf, from its display kind. Without one, the contents decide:
/// songs make a list, artists small cards, and Apple's first shelf is its large one.
pub fn shelf_layout(
    display_kind: &str,
    items: &[ItemKind],
    index: usize,
) -> (SectionLayout, CardSize) {
    use CardSize::{Large, Medium, Small};
    use SectionLayout::{Grid, HorizontalCards, TrackList};

    let has = |part: &str| contains_ignoring_case(display_kind, part);
    let all = |kind: ItemKind| items.iter().all(|item| *item == kind);
    if has("Track") || has("Song") {
        (TrackList, Small)
    } else if has("Hero") {
        (HorizontalCards, Large)
    } else if has("Grid") {
        (Grid, Medium)
    } else if has("Circle") || has("Artist") {
        (HorizontalCards, Small)
    } else if !display_kind.is_empty() {
        (HorizontalCards, Medium)
    } else if all(ItemKind::Track) {
        (TrackList, Small)
    } else if all(ItemKind::Artist) {
        (HorizontalCards, Small)
    } else {
        (HorizontalCards, if index == 0 { Large } else { Medium })
    }
}

/// Every named resource in a list. `fallback` is the kind of a list that holds one kind only.
pub fn parse_resources(
    json: &[u8],
    fallback: Option<ItemKind>,
    storefront: &str,
) -> CoreResult<Vec<Item>> {
    let root = parse(json)?;
    Ok(Node::of(&root)
        .list("data")
        .filter_map(|resource| read_item(resource, fallback, storefront))
        .collect())
}

/// A public RSS chart.
pub fn parse_chart(json: &[u8], kind: ItemKind) -> CoreResult<Vec<Item>> {
    let root = parse(json)?;
    Ok(Node::of(&root)
        .object("feed")
        .list("results")
        .filter_map(|entry| {
            Some(Item {
                id: entry.text("id").to_owned(),
                title: entry.filled("name")?.to_owned(),
                subtitle: entry.text("artistName").to_owned(),
                artwork_url: scale_square(entry.text("artworkUrl100"), COVER_SIZE),
                external_url: owned(entry.text("url")),
                preview_url: None,
                duration: 0,
                track_count: i32::from(kind == ItemKind::Track),
                year: year_of(entry.text("releaseDate")),
                kind,
                provider: Provider::AppleMusic,
                album: String::new(),
            })
        })
        .collect())
}
