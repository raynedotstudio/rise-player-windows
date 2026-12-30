//! The page of the hub that opens first.

/// The pages that are always there, as the sidebar names them.
const PAGES: [&str; 8] = [
    HOME,
    "search",
    "explore",
    "songs",
    "albums",
    "artists",
    "playlists",
    "videos",
];
const HOME: &str = "home";
/// The setting for the page that was open last.
const LAST: &str = "last";

/// Whether the hub can start with this page, so whether to remember it as the last one.
pub fn is_page(tag: &str) -> bool {
    PAGES.contains(&tag)
}

/// The page to go to from home, which is there first. `None` to stay.
pub fn start_page<'a>(chosen: &'a str, last: &'a str) -> Option<&'a str> {
    let page = if chosen == LAST { last } else { chosen };
    (page != HOME && is_page(page)).then_some(page)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_page_that_is_not_always_there_leaves_home_open() {
        assert_eq!(start_page("songs", "albums"), Some("songs"));
        assert_eq!(start_page("last", "albums"), Some("albums"));
        for (chosen, last) in [
            ("home", "albums"),
            ("last", "home"),
            ("last", "device:1"),
            ("", ""),
        ] {
            assert_eq!(start_page(chosen, last), None);
        }
        assert!(is_page("home") && !is_page("playlist:1"));
    }
}
