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

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_result_with_the_same_title_and_artist_is_taken() {
        let songs = br#"{"data":[
            {"title":"Levitating (Remix)","link":"https://www.deezer.com/track/1","artist":{"name":"Dua Lipa"}},
            {"title":"Levitating","link":"https://www.deezer.com/track/2","artist":{"name":"Someone Else"}},
            {"title":"Levitating","link":"https://elsewhere.example/track/3","artist":{"name":"Dua Lipa"}},
            {"title":"levitating","link":"https://www.deezer.com/track/4","artist":{"name":"Dua Lipa"}}]}"#;
        let song = |title| find(songs, DeezerKind::Track, title, "Dua Lipa feat. DaBaby");
        assert_eq!(
            song("Levitating").as_deref(),
            Some("https://www.deezer.com/track/4")
        );
        assert_eq!(song("Physical"), None);
        let artists = br#"{"data":[{"name":"Dua Lipa","link":"https://www.deezer.com/artist/5"}]}"#;
        assert_eq!(
            find(artists, DeezerKind::Artist, "dua lipa", "").as_deref(),
            Some("https://www.deezer.com/artist/5")
        );
        let error = br#"{"error":{"code":4}}"#;
        assert_eq!(find(error, DeezerKind::Artist, "Dua Lipa", ""), None);
    }

    #[test]
    fn a_search_page_has_the_words_escaped() {
        assert_eq!(
            search_page(" a & b "),
            "https://www.deezer.com/search/a%20%26%20b"
        );
    }
}
