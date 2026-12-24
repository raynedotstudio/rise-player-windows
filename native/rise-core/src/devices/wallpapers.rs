//! Which of the wallpapers a shell brings goes behind a device. They are named by the version of
//! iOS they came with, and by the kind of device when it had one for each: `17.png`, `18pad.png`,
//! `18phonetouch.png`.

/// The number a name or version starts with, and what follows it.
fn split(name: &str) -> Option<(u32, &str)> {
    let end = name.find(|c: char| !c.is_ascii_digit());
    let (number, rest) = name.split_at(end.unwrap_or(name.len()));
    Some((number.parse().ok()?, rest))
}

/// The wallpaper of this version, or of the newest before it that has one: iOS 19 to 25 never were.
/// A device that does not say is taken to be new, and one older than all of them gets the oldest.
pub fn pick<'a>(names: &'a [String], version: &str, is_pad: bool) -> Option<&'a str> {
    let kind = if is_pad { "pad" } else { "phonetouch" };
    let version = version.split('.').next().and_then(|v| v.parse().ok());
    let version = version.unwrap_or(u32::MAX);
    let known: Vec<_> = names
        .iter()
        .filter_map(|name| {
            let stem = name.rsplit_once('.').map_or(name.as_str(), |parts| parts.0);
            let (number, of) = split(stem)?;
            let is_own = of.eq_ignore_ascii_case(kind);
            (of.is_empty() || is_own).then_some((number, is_own, name.as_str()))
        })
        .collect();
    let fitting = known.iter().filter(|w| w.0 <= version);
    let best = fitting.max_by_key(|w| (w.0, w.1));
    best.or_else(|| known.iter().min_by_key(|w| (w.0, !w.1)))
        .map(|w| w.2)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_wallpaper_of_the_version_or_the_one_before_it_is_used() {
        let names = [
            "12.png",
            "17.png",
            "18pad.png",
            "18phonetouch.png",
            "26.png",
            "notes.txt",
        ];
        let names = names.map(str::to_owned);
        for (version, is_pad, name) in [
            ("17.5.1", false, "17.png"),
            ("18.1", true, "18pad.png"),
            ("18.1", false, "18phonetouch.png"),
            ("20.0", true, "18pad.png"),
            ("9.3", false, "12.png"),
            ("", false, "26.png"),
        ] {
            assert_eq!(pick(&names, version, is_pad), Some(name), "{version}");
        }
        assert_eq!(pick(&[], "17", true), None);
    }
}
