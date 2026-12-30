//! What of the core an extension may use by name. The rest is the player's own, and may change with
//! any version.

const AREAS: [&str; 7] = [
    "lyrics.",
    "devices.",
    "fonts.",
    "tags.",
    "tracks.",
    "convert.",
    "visualiser.",
];

pub fn is_open(method: &str) -> bool {
    AREAS.iter().any(|area| method.starts_with(area))
}

#[cfg(test)]
mod tests {
    use super::is_open;

    #[test]
    fn only_whole_areas_are_open() {
        assert!(is_open("tags.read"));
        assert!(!is_open("tags"));
        assert!(!is_open("settings.area"));
        assert!(!is_open("extensions.remove"));
    }
}
