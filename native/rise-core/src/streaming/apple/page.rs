//! What an artist's or album's public Apple Music page says that the app shows.

use serde::{Deserialize, Serialize};
use url::Url;

use crate::streaming::node::{parse, Node};
use crate::text::{contains_ignoring_case, same_ignoring_case};

const SIMILAR_ARTISTS: &str = "Similar Artists";

/// The page's details. `photo_template` and `logo_template` have places for size, crop and format
/// (see [`fill_template`]).
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Page {
    pub photo_template: Option<String>,
    pub logo_template: Option<String>,
    /// The HLS playlist of the motion artwork; the wide one when the page has several.
    pub video: Option<String>,
    /// Apple's background colour for the page, as 0xRRGGBB.
    pub background: Option<u32>,
    pub bio: Option<String>,
    pub album_notes: Option<String>,
    pub similar_artists: Vec<String>,
}

pub fn fill_template(template: &str, width: u32, height: u32, crop: &str, format: &str) -> String {
    template
        .replace("{w}", &width.to_string())
        .replace("{h}", &height.to_string())
        .replace("{c}", crop)
        .replace("{f}", format)
}

/// The JSON a page is drawn from.
pub(crate) fn server_data(html: &[u8]) -> Option<&[u8]> {
    const START: &[u8] = b"id=\"serialized-server-data\">";
    let find =
        |data: &[u8], part: &[u8]| data.windows(part.len()).position(|window| window == part);
    let data = &html[find(html, START)? + START.len()..];
    find(data, b"</script>").map(|end| &data[..end])
}

/// Reads a page; `None` when the HTML carries no readable data.
pub fn parse_page(html: &[u8]) -> Option<Page> {
    let root = parse(server_data(html)?).ok()?;
    let mut reader = Reader::default();
    reader.visit(Node::of(&root));
    Some(Page {
        photo_template: reader.photo,
        logo_template: reader.logo,
        video: reader.wide_video.or(reader.video),
        // The wide video's own colour matches it best.
        background: reader.wide_background.or(reader.backdrop),
        bio: reader.bio,
        album_notes: reader.notes,
        similar_artists: reader.similar,
    })
}

/// Walks the data once, keeping the first of each thing. Apple moves these around between page
/// versions, so they are found by name wherever they are.
#[derive(Default)]
struct Reader {
    similar: Vec<String>,
    photo: Option<String>,
    logo: Option<String>,
    bio: Option<String>,
    notes: Option<String>,
    wide_video: Option<String>,
    video: Option<String>,
    wide_background: Option<u32>,
    backdrop: Option<u32>,
}

impl Reader {
    fn visit(&mut self, node: Node<'_>) {
        for element in node.elements() {
            self.visit(element);
        }
        for (name, value) in node.members() {
            self.take(name, value);
        }
        if self.similar.is_empty() && is_similar_artists_shelf(node) {
            for name in node.list("items").filter_map(title_of) {
                if !self.similar.iter().any(|known| known == name) {
                    self.similar.push(name.to_owned());
                }
            }
        }
        for (_, value) in node.members() {
            self.visit(value);
        }
    }

    fn take(&mut self, name: &str, value: Node<'_>) {
        fn keep<T>(slot: &mut Option<T>, read: impl FnOnce() -> Option<T>) {
            if slot.is_none() {
                *slot = read();
            }
        }
        let template = || text(value.object("dictionary"), "url").map(str::to_owned);
        let words = || {
            value
                .as_text()
                .filter(|text| !text.is_empty())
                .map(str::to_owned)
        };
        match name {
            "circleArtwork" => keep(&mut self.photo, template),
            "artistLogo" => keep(&mut self.logo, template),
            "bio" => keep(&mut self.bio, words),
            "paragraphText" => keep(&mut self.notes, words),
            "videoArtwork" => keep(&mut self.video, || playable_url(value)),
            "colorBackdropArtwork" => keep(&mut self.backdrop, || background_colour(value)),
            "wideVideoArtwork" => {
                keep(&mut self.wide_video, || playable_url(value));
                keep(&mut self.wide_background, || background_colour(value));
            }
            _ => {}
        }
    }
}

fn text<'a>(node: Node<'a>, name: &str) -> Option<&'a str> {
    Some(node.text(name)).filter(|text| !text.is_empty())
}

// The shelf's title is on its header, or on the item the header holds.
fn is_similar_artists_shelf(shelf: Node<'_>) -> bool {
    let header = shelf.object("header");
    text(header, "title")
        .or_else(|| title_of(header.object("item")))
        .is_some_and(|title| same_ignoring_case(title, SIMILAR_ARTISTS))
}

fn title_of(item: Node<'_>) -> Option<&str> {
    text(item, "title").or_else(|| text(item.object("titleLink"), "title"))
}

fn playable_url(node: Node<'_>) -> Option<String> {
    first(node, &|_, value| {
        value
            .as_text()
            .filter(|text| {
                contains_ignoring_case(text, ".m3u8") || contains_ignoring_case(text, ".mp4")
            })
            .filter(|text| Url::parse(text).is_ok_and(|url| url.scheme() == "https"))
            .map(str::to_owned)
    })
}

// Apple writes colours as six hex digits without a #.
fn background_colour(node: Node<'_>) -> Option<u32> {
    first(node, &|name, value| {
        value
            .as_text()
            .filter(|hex| {
                name == "bgColor" && hex.len() == 6 && hex.bytes().all(|b| b.is_ascii_hexdigit())
            })
            .and_then(|hex| u32::from_str_radix(hex, 16).ok())
    })
}

/// The first value beneath a node that `read` gives an answer for.
fn first<T>(node: Node<'_>, read: &dyn Fn(&str, Node<'_>) -> Option<T>) -> Option<T> {
    node.members()
        .find_map(|(name, value)| read(name, value).or_else(|| first(value, read)))
        .or_else(|| node.elements().find_map(|element| first(element, read)))
}
