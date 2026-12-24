//! The web player's scripts, read for the hashes that name its queries, which change when Spotify
//! updates a query. The main script defines most of them; the rest are in smaller scripts loaded
//! with the page that uses them.

use std::collections::BTreeMap;
use std::sync::LazyLock;

use regex::Regex;

use crate::text::pattern;

const SCRIPT_FOLDER: &str = "https://open.spotifycdn.com/cdn/build/web-player/";

/// The address of the main script in the web player's page.
pub fn find_main_script(html: &str) -> Option<&str> {
    static MAIN: LazyLock<Regex> = LazyLock::new(|| {
        pattern(r#"https://open\.spotifycdn\.com/cdn/build/web-player/web-player\.[^"'\s]+\.js"#)
    });
    MAIN.find(html).map(|found| found.as_str())
}

/// The addresses of the named page scripts. The main script lists every page script's name, then
/// every one's version, each by the script's number. One it does not list is left out.
pub fn find_page_scripts(main_script: &str, names: &[String]) -> Vec<String> {
    static LIST: LazyLock<Regex> = LazyLock::new(|| pattern(r"[0-9A-Za-z_]\.u=[0-9A-Za-z_]+=>"));
    for start in LIST.find_iter(main_script) {
        let rest = &main_script[start.start()..];
        let (Some(middle), Some(stop)) = (rest.find("+\".\"+"), rest.find("+\".js\"")) else {
            continue;
        };
        if middle > stop {
            continue;
        }
        let versions: BTreeMap<&str, &str> = numbered(&rest[middle..stop]).collect();
        // A number listed twice keeps its last name, in its first place.
        let mut scripts: Vec<(&str, &str)> = Vec::new();
        for (number, name) in numbered(&rest[..middle]) {
            match scripts.iter_mut().find(|(known, _)| *known == number) {
                Some(script) => script.1 = name,
                None => scripts.push((number, name)),
            }
        }
        return scripts
            .into_iter()
            .filter(|(_, name)| names.iter().any(|wanted| wanted == name))
            .filter_map(|(number, name)| {
                Some(format!(
                    "{SCRIPT_FOLDER}{name}.{}.js",
                    versions.get(number)?
                ))
            })
            .collect();
    }
    Vec::new()
}

fn numbered(text: &str) -> impl Iterator<Item = (&str, &str)> {
    static PAIR: LazyLock<Regex> = LazyLock::new(|| pattern(r#"([0-9]+):"([0-9A-Za-z_.-]+)""#));
    PAIR.captures_iter(text).map(|pair| {
        let (_, [number, name]) = pair.extract();
        (number, name)
    })
}

/// The hash of each query a script defines, by the query's name.
pub fn read_query_hashes(script: &str) -> BTreeMap<String, String> {
    static QUERY: LazyLock<Regex> =
        LazyLock::new(|| pattern(r#""([0-9A-Za-z_]+)","(?:query|mutation)","([0-9a-f]{64})""#));
    QUERY
        .captures_iter(script)
        .map(|query| (query[1].to_owned(), query[2].to_owned()))
        .collect()
}
