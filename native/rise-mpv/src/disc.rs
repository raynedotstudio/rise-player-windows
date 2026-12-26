//! What is on the DVD or Blu-ray that is open: its titles and its menu.

use serde::{Deserialize, Serialize};

/// Shorter titles are the logos and blank pictures that menus are made of.
const SHORTEST_TITLE_MS: i64 = 10_000;

/// Whether mpv opens this address as a video disc.
pub(crate) fn is_disc(url: &str) -> bool {
    ["dvd://", "dvdnav://", "bd://", "bluray://"]
        .iter()
        .any(|scheme| url.starts_with(scheme))
}

/// A video disc, as a shell shows it.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Disc {
    pub titles: Vec<Title>,
    /// The number of the title that is playing. `None` in the menu.
    pub title: Option<u32>,
    /// The menu is on screen, and takes keys and clicks.
    pub in_menu: bool,
    pub has_menu: bool,
}

/// A film or an extra on a disc.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Title {
    /// Counts from 1, as on the box.
    pub number: u32,
    pub duration_ms: i64,
}

/// mpv lists the titles as editions, with the menu as the last one.
#[derive(Deserialize)]
struct Edition {
    id: u32,
    #[serde(default)]
    title: String,
}

impl Disc {
    pub(crate) fn read(editions: &str, current: Option<u32>, in_menu: bool) -> Self {
        let editions: Vec<Edition> = serde_json::from_str(editions).unwrap_or_default();
        let current = current.filter(|_| !in_menu).map(|id| id + 1);
        let titles = editions.iter().filter_map(|edition| {
            Some(Title {
                number: edition.id + 1,
                duration_ms: length_of(&edition.title)?,
            })
        });
        Self {
            titles: titles
                .filter(|title| {
                    title.duration_ms >= SHORTEST_TITLE_MS || Some(title.number) == current
                })
                .collect(),
            title: current,
            in_menu,
            has_menu: editions.iter().any(|edition| edition.title == "Disc Menu"),
        }
    }
}

/// The length at the end of `title: 1 (01:42:10.000)`, in milliseconds.
fn length_of(title: &str) -> Option<i64> {
    let (_, length) = title.strip_suffix(')')?.rsplit_once('(')?;
    let seconds = length.split(':').try_fold(0.0, |sum, part| {
        part.parse::<f64>().ok().map(|part| sum * 60.0 + part)
    })?;
    Some((seconds * 1000.0) as i64)
}

/// Turns a place in the view into one in the picture, both from 0 to 1. `side` is the view's length
/// and the bars before and after the picture, which are negative where the picture is cut off. mpv
/// gives a length of 0 while it draws to nothing, and then the picture counts as the whole view.
pub(crate) fn place_in_picture(place: f64, side: (f64, f64, f64)) -> Option<f64> {
    let (length, before, after) = side;
    let picture = length - before - after;
    let place = if picture > 0.0 {
        (place * length - before) / picture
    } else {
        place
    };
    (0.0..=1.0).contains(&place).then_some(place)
}

#[cfg(test)]
mod tests {
    use super::*;

    const EDITIONS: &str = r#"[{"id":0,"title":"title: 1 (01:42:10.500)","default":false},
        {"id":1,"title":"title: 2 (00:00:02.000)"}, {"id":2,"title":"title: 3 (00:20:00.000)"},
        {"id":3,"title":"Disc Menu"}]"#;

    #[test]
    fn a_disc_has_titles_and_a_menu() {
        let disc = Disc::read(EDITIONS, Some(2), false);
        let titles: Vec<_> = disc
            .titles
            .iter()
            .map(|t| (t.number, t.duration_ms))
            .collect();
        assert_eq!(titles, [(1, 6_130_500), (3, 1_200_000)]);
        assert_eq!(
            (disc.title, disc.in_menu, disc.has_menu),
            (Some(3), false, true)
        );
        // A short one is listed while it plays.
        assert_eq!(Disc::read(EDITIONS, Some(1), false).titles.len(), 3);
        assert_eq!(Disc::read(EDITIONS, Some(3), true).title, None);
        assert_eq!(Disc::read("", None, false), Disc::default());
    }

    #[test]
    fn a_click_is_placed_in_the_picture() {
        // Bars of 100 on both sides of a picture of 800.
        let side = (1000.0, 100.0, 100.0);
        assert_eq!(place_in_picture(0.5, side), Some(0.5));
        assert_eq!(place_in_picture(0.1, side), Some(0.0));
        assert_eq!(place_in_picture(0.05, side), None);
        // The picture is wider than the view.
        assert_eq!(place_in_picture(0.0, (800.0, -100.0, -100.0)), Some(0.1));
        assert_eq!(place_in_picture(0.5, (0.0, 0.0, 0.0)), Some(0.5));
    }

    #[test]
    fn a_disc_is_known_by_its_address() {
        assert!(is_disc("dvd://") && is_disc("bd://menu"));
        assert!(!is_disc("cdda://") && !is_disc("C:\\dvd.mkv"));
    }
}
