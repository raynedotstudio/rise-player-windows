//! Concerts: their public Apple Music pages, and the lists of those near a place.

use serde::Serialize;

use super::page::{fill_template, server_data};
use super::resource::cover;
use super::COVER_SIZE;
use crate::streaming::node::{parse, read_or_default, Node};
use crate::text::filled;

#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Concert {
    pub artist: String,
    pub artist_id: Option<String>,
    pub artwork_url: Option<String>,
    /// The day and time at the venue, as Apple writes them in the language of the page.
    pub date: String,
    pub time: String,
    /// In UTC, as `2027-05-21T18:00:00Z`.
    pub starts_at: Option<String>,
    pub ends_at: Option<String>,
    pub name: String,
    pub venue: String,
    pub city: String,
    pub address: String,
    pub map_url: Option<String>,
    /// Who sells tickets, in Apple's order.
    pub tickets: Vec<TicketShop>,
    pub station_url: Option<String>,
    /// Whom the dates come from, to be named on the page.
    pub credit: String,
    /// Other concerts of the artist.
    pub upcoming: Vec<UpcomingConcert>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct TicketShop {
    /// Empty when Apple names no shop.
    pub name: String,
    pub url: String,
}

/// A concert in a list from the API.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct LocalConcert {
    pub id: String,
    pub url: String,
    /// Empty in a list of one artist's.
    pub artist: String,
    pub artwork_url: Option<String>,
    pub city: String,
    pub venue: String,
    /// In UTC, as [`Concert::starts_at`].
    pub starts_at: Option<String>,
    /// The venue's, as `Europe/London`.
    pub time_zone: Option<String>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ConcertShelf {
    pub title: String,
    pub concerts: Vec<LocalConcert>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct UpcomingConcert {
    pub id: String,
    pub url: String,
    pub city: String,
    /// The venue, day and time.
    pub details: String,
    /// In UTC, as [`Concert::starts_at`].
    pub starts_at: Option<String>,
    /// The venue's, as `Europe/London`.
    pub time_zone: Option<String>,
}

/// Reads a page; `None` when it is not that of a concert.
pub fn parse_concert(html: &[u8]) -> Option<Concert> {
    let root = parse(server_data(html)?).ok()?;
    let mut concert = Concert::default();
    let pages = Node::of(&root);
    for shelf in pages
        .list("data")
        .flat_map(|page| page.object("data").list("sections"))
    {
        match shelf.text("itemKind") {
            "concertDetailHeaderLockup" => read_header(shelf.first("items"), &mut concert),
            "concertDetailButtonSection" => read_buttons(shelf.first("items"), &mut concert),
            "concertDetailList" => {
                for list in shelf.list("items") {
                    concert.credit = list.text("attributedFooterText").to_owned();
                    list.list("items")
                        .for_each(|row| read_row(row, &mut concert));
                }
            }
            _ => {}
        }
    }
    concert.upcoming = upcoming(pages);
    (!concert.artist.is_empty()).then_some(concert)
}

/// The concerts an artist's page lists.
pub fn parse_artist_concerts(html: &[u8]) -> Vec<UpcomingConcert> {
    server_data(html).map_or_else(Vec::new, |data| read_or_default(data, upcoming))
}

/// The shelves of Apple's concerts near a place, in its order.
pub fn parse_nearby_shelves(json: &[u8]) -> Vec<ConcertShelf> {
    read_or_default(json, |root| {
        let results = root.object("results");
        let (containers, resources) = (results.object("containers"), root.object("resources"));
        let order: Vec<&str> = results
            .path(&["meta", "containers"])
            .list("order")
            .filter_map(Node::as_text)
            .collect();
        let place = |name: &str| order.iter().position(|known| *known == name);
        let mut shelves: Vec<_> = containers.members().collect();
        shelves.sort_by_key(|(name, _)| place(name).unwrap_or(usize::MAX));
        shelves
            .into_iter()
            .filter_map(|(_, shelf)| {
                let mut concerts = local_concerts(shelf, resources);
                concerts.retain(|concert| !concert.artist.is_empty());
                let title = shelf
                    .filled("title")
                    .or_else(|| shelf.object("attributes").filled("title"))?;
                (!concerts.is_empty()).then(|| ConcertShelf {
                    title: title.to_owned(),
                    concerts,
                })
            })
            .collect()
    })
}

/// The concerts near a place in the API's answer about one artist.
pub fn parse_artist_nearby(json: &[u8]) -> Vec<LocalConcert> {
    read_or_default(json, |root| {
        let resources = root.object("resources");
        let artist = full(root.first("data"), resources);
        let near = artist.path(&["views", "nearby-upcoming-concerts"]);
        local_concerts(near, resources)
    })
}

/// A resource that is only named where it is listed is written out once, in `resources`.
fn full<'a>(named: Node<'a>, resources: Node<'a>) -> Node<'a> {
    resources
        .path(&[named.text("type"), named.text("id")])
        .present()
        .unwrap_or(named)
}

fn local_concerts(list: Node<'_>, resources: Node<'_>) -> Vec<LocalConcert> {
    list.list("data")
        .filter_map(|named| {
            let concert = full(named, resources);
            let attributes = concert.object("attributes");
            let related = |name: &str| {
                let list = concert.path(&["relationships", name]);
                full(list.first("data"), resources).object("attributes")
            };
            let (artist, venue) = (related("artists"), related("venues"));
            Some(LocalConcert {
                id: owned(named.filled("id"))?,
                url: owned(attributes.filled("url"))?,
                artist: artist.text("name").to_owned(),
                artwork_url: cover(artist),
                city: venue.object("structuredAddress").text("city").to_owned(),
                venue: venue.text("name").to_owned(),
                starts_at: owned(attributes.filled("startISODateTime")),
                time_zone: owned(attributes.filled("timezone")),
            })
        })
        .collect()
}

fn upcoming(root: Node<'_>) -> Vec<UpcomingConcert> {
    root.list("data")
        .flat_map(|page| page.object("data").list("sections"))
        .filter(|shelf| shelf.text("itemKind") == "calendarEventLockup")
        .flat_map(|shelf| shelf.list("items"))
        .filter_map(read_upcoming)
        .collect()
}

/// A link to a web page. Nothing else on a concert's page is worth opening.
fn web_page(link: Node<'_>) -> Option<String> {
    let page = url::Url::parse(link.filled("url")?).ok()?;
    (page.scheme() == "https").then(|| page.into())
}

fn owned(text: Option<&str>) -> Option<String> {
    text.map(str::to_owned)
}

fn read_header(item: Node<'_>, concert: &mut Concert) {
    let link = item.object("titleLink");
    concert.artist = link.text("title").to_owned();
    let artist = link.path(&["segue", "destination", "contentDescriptor"]);
    if artist.text("kind") == "artist" {
        concert.artist_id = owned(artist.object("identifiers").filled("storeAdamID"));
    }
    concert.artwork_url = filled(item.path(&["artwork", "dictionary"]).text("url"))
        .map(|template| fill_template(template, COVER_SIZE, COVER_SIZE, "cc", "jpg"));
}

fn read_buttons(item: Node<'_>, concert: &mut Concert) {
    for name in ["leadingButton", "trailingButton"] {
        let segue = item.path(&[name, "link", "segue"]);
        match segue.text("$kind") {
            // One shop is linked to at once; several are offered in a list.
            "openExternalURLAction" => concert.tickets.extend(read_shop("", segue)),
            "concertsGetTicketAction" => concert.tickets.extend(
                segue
                    .list("ticketLinks")
                    .filter_map(|shop| read_shop(shop.text("title"), shop.object("segue"))),
            ),
            "playAction" => {
                let station = segue.first("items").object("contentDescriptor");
                concert.station_url = owned(station.filled("url"));
            }
            _ => {}
        }
    }
}

fn read_shop(name: &str, segue: Node<'_>) -> Option<TicketShop> {
    Some(TicketShop {
        name: name.to_owned(),
        url: web_page(segue)?,
    })
}

fn read_row(row: Node<'_>, concert: &mut Concert) {
    let segue = row.object("segue");
    match segue.text("$kind") {
        "addToCalendarAction" => {
            concert.date = row.text("title").to_owned();
            concert.time = row.text("subtitle").to_owned();
            concert.starts_at = owned(segue.filled("startDate"));
            concert.ends_at = owned(segue.filled("endDate"));
            concert.name = segue.text("eventName").to_owned();
            concert.address = segue.text("address").to_owned();
        }
        "openExternalURLAction" => {
            concert.venue = row.text("title").to_owned();
            concert.city = row.text("subtitle").to_owned();
            concert.map_url = web_page(segue);
        }
        _ => {}
    }
}

fn read_upcoming(item: Node<'_>) -> Option<UpcomingConcert> {
    let content = item.object("contentDescriptor");
    Some(UpcomingConcert {
        id: owned(content.object("identifiers").filled("storeAdamID"))?,
        url: owned(content.filled("url"))?,
        city: item.text("title").to_owned(),
        details: item.text("subtitle").to_owned(),
        starts_at: owned(item.object("artwork").filled("date")),
        time_zone: owned(item.object("artwork").filled("timeZone")),
    })
}
