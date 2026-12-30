//! The shelves of a public Apple Music page (New, Radio or Concerts).

use std::collections::HashSet;

use serde::Deserialize;

use super::page::server_data;
use crate::streaming::model::{CardSize, Item, ItemKind, Provider, Section, SectionLayout};
use crate::streaming::node::{read_or_default, Node};
use crate::text::{filled, is_blank};

/// Names for shelves whose own are missing or meant for people without a subscription.
#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ShelfTitles {
    pub featured: String,
    pub live_radio: String,
    pub radio_episodes: String,
}

/// The shelves in Apple's order. Shelves that hold nothing the app can open are left out.
pub fn parse_shelves(html: &[u8], titles: &ShelfTitles) -> Vec<Section> {
    server_data(html).map_or_else(Vec::new, |data| {
        read_or_default(data, |root| {
            root.list("data")
                .flat_map(|page| page.object("data").list("sections"))
                .filter_map(|shelf| read_shelf(shelf, titles))
                .collect()
        })
    })
}

fn read_shelf(shelf: Node<'_>, titles: &ShelfTitles) -> Option<Section> {
    let kind = shelf.text("itemKind");
    let mut title = shelf.path(&["header", "item", "titleLink"]).text("title");
    if kind == "flowcaseLockup" && is_blank(title) {
        title = &titles.featured;
    } else if kind == "liveRadioGridLockup" {
        title = &titles.live_radio;
    }
    filled(title)?;

    // A shelf can list the same item twice under different pictures.
    let mut seen = HashSet::new();
    let items: Vec<Item> = shelf
        .list("items")
        .filter_map(read_item)
        .filter(|item| seen.insert(item.external_url.clone()))
        .collect();
    if items.is_empty() {
        return None;
    }
    if kind == "horizontalLockup" && items.iter().all(|item| item.kind == ItemKind::Station) {
        title = &titles.radio_episodes;
    }

    let (mut layout, card_size) = match kind {
        "trackLockup" => (SectionLayout::TrackList, CardSize::Small),
        "flowcaseLockup" | "liveRadioGridLockup" => {
            (SectionLayout::HorizontalCards, CardSize::Large)
        }
        _ => (SectionLayout::HorizontalCards, CardSize::Medium),
    };
    // A song in a shelf of covers still shows as a cover; a song list holds nothing but songs.
    if items.iter().any(|item| item.kind != ItemKind::Track) {
        layout = SectionLayout::HorizontalCards;
    }
    Some(Section {
        title: title.to_owned(),
        subtitle: None,
        layout,
        items,
        card_size,
    })
}

fn read_item(item: Node<'_>) -> Option<Item> {
    let content = item.object("contentDescriptor");
    let kind = match content.text("kind") {
        "album" => ItemKind::Album,
        "playlist" => ItemKind::Playlist,
        "song" => ItemKind::Track,
        "radioStation" => ItemKind::Station,
        "musicVideo" => ItemKind::MusicVideo,
        "artist" => ItemKind::Artist,
        "concert" => ItemKind::Concert,
        _ => return None,
    };
    let id = content.object("identifiers").filled("storeAdamID")?;
    let url = content.filled("url")?;
    let title = first_filled([
        item.text("title"),
        &link_text(item, "titleLinks"),
        item.text("accessibilityLabel"),
    ]);
    if title.is_empty() {
        return None;
    }
    let is_song = kind == ItemKind::Track;
    let (width, height) = if kind == ItemKind::MusicVideo {
        (640, 360)
    } else {
        (600, 600)
    };
    let mut subtitle = first_filled([
        item.text("artistName"),
        &link_text(item, "subtitleLinks"),
        item.text("subtitle"),
    ]);
    // A concert says when it is above where it is.
    if kind == ItemKind::Concert {
        let lines = [item.text("tertiaryText").trim(), &subtitle];
        subtitle = lines
            .into_iter()
            .filter(|line| !line.is_empty())
            .collect::<Vec<_>>()
            .join("\n");
    }
    Some(Item {
        id: id.to_owned(),
        title,
        subtitle,
        artwork_url: filled(item.path(&["artwork", "dictionary"]).text("url"))
            // "cc" crops to the shape asked for, so a wide banner still fills a square card.
            .map(|template| super::page::fill_template(template, width, height, "cc", "jpg")),
        external_url: Some(url.to_owned()),
        preview_url: None,
        duration: i64::from(item.count("duration")),
        track_count: if is_song { 1 } else { item.count("trackCount") },
        year: 0,
        kind,
        provider: Provider::AppleMusic,
        album: if is_song {
            link_text(item, "tertiaryLinks")
        } else {
            String::new()
        },
    })
}

fn link_text(item: Node<'_>, name: &str) -> String {
    item.list(name)
        .map(|link| link.text("title"))
        .filter(|text| !text.is_empty())
        .collect::<Vec<_>>()
        .join(", ")
}

fn first_filled<const N: usize>(texts: [&str; N]) -> String {
    texts
        .into_iter()
        .find_map(filled)
        .unwrap_or("")
        .trim()
        .to_owned()
}
