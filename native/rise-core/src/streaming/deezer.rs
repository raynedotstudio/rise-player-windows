//! Finds the Deezer page of a song, album or artist through Deezer's search, which needs no account.

use serde::Deserialize;
use url::Url;

use super::albums;
use super::node::read_or_default;
use crate::text::{encode_component, is_blank, same_ignoring_case};

#[derive(Debug, Clone, Copy, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum DeezerKind {
    Track,
    Album,
    Artist,
}

/// The search that finds an item.
pub fn api_url(kind: DeezerKind, title: &str, artist: &str) -> String {
    let name = match kind {
        DeezerKind::Track => "track",
        DeezerKind::Album => "album",
        DeezerKind::Artist => "artist",
    };
    // Quotes hold a name together in the search, so a name cannot contain them.
    let quoted = |text: &str| format!("\"{}\"", text.replace('"', " ").trim());
    let query = if kind == DeezerKind::Artist {
        title.trim().to_owned()
    } else if is_blank(artist) {
        format!("{name}:{}", quoted(title))
    } else {
        let main = albums::artist_names(artist)
            .first()
            .copied()
            .unwrap_or(artist);
        format!("artist:{} {name}:{}", quoted(main), quoted(title))
    };
    format!(
        "https://api.deezer.com/search/{name}?q={}&limit=10",
        encode_component(&query)
    )
}

/// Deezer's own search page, for when the item itself is not found.
pub fn search_page(query: &str) -> String {
    format!(
        "https://www.deezer.com/search/{}",
        encode_component(query.trim())
    )
}

/// The link of the first result that is the item asked for.
pub fn find(json: &[u8], kind: DeezerKind, title: &str, artist: &str) -> Option<String> {
    read_or_default(json, |root| {
        root.list("data")
            .filter(|item| is_deezer_page(item.text("link")))
            .find(|item| {
                if kind == DeezerKind::Artist {
                    same_ignoring_case(item.text("name").trim(), title.trim())
                } else {
                    albums::is_album(
                        item.text("title"),
                        item.object("artist").text("name"),
                        title,
                        artist,
                    )
                }
            })
            .map(|item| item.text("link").to_owned())
    })
}

fn is_deezer_page(link: &str) -> bool {
    Url::parse(link).is_ok_and(|url| {
        url.scheme() == "https" && matches!(url.host_str(), Some("www.deezer.com" | "deezer.com"))
    })
}
