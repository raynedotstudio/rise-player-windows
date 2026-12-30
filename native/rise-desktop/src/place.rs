//! Where the listener is, as far as concerts need to know: roughly the city, and the country.

use serde::Serialize;
use std::collections::HashSet;

#[cfg(target_os = "linux")]
#[path = "place/linux.rs"]
mod sys;
#[cfg(target_os = "macos")]
#[path = "place/macos.rs"]
mod sys;
#[cfg(windows)]
#[path = "place/windows.rs"]
mod sys;

#[path = "place/cities.rs"]
mod cities;

pub use cities::{City, CITIES};
pub use sys::{access, ask, here, watch};

/// Whether the system says where the computer is.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum Access {
    Allowed,
    /// It has to be asked first, or was refused.
    NotAllowed,
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Point {
    pub latitude: f64,
    pub longitude: f64,
}

/// Four letters name an area some 40 km wide: enough for concerts, and no more than Apple's own
/// site sends.
const LETTERS: usize = 4;

/// The geohash of the area a point is in.
pub fn area_of(point: Point) -> String {
    const ALPHABET: &[u8; 32] = b"0123456789bcdefghjkmnpqrstuvwxyz";
    let (mut south, mut north) = (-90.0, 90.0);
    let (mut west, mut east) = (-180.0, 180.0);
    let mut is_east_west = true;
    (0..LETTERS)
        .map(|_| {
            let mut value = 0;
            for _ in 0..5 {
                let (low, high, at) = if is_east_west {
                    (&mut west, &mut east, point.longitude)
                } else {
                    (&mut south, &mut north, point.latitude)
                };
                let middle = (*low + *high) / 2.0;
                let is_above = at >= middle;
                *(if is_above { low } else { high }) = middle;
                value = value << 1 | usize::from(is_above);
                is_east_west = !is_east_west;
            }
            char::from(ALPHABET[value])
        })
        .collect()
}

/// Each country with all the names of its time zones, old ones too, from Unicode's list.
const ZONES: &str = include_str!("place/zones.txt");

fn zones() -> impl Iterator<Item = (&'static str, std::str::SplitAsciiWhitespace<'static>)> {
    ZONES
        .lines()
        .filter_map(|line| line.split_once(' '))
        .map(|(country, zones)| (country, zones.split_ascii_whitespace()))
}

/// The country a time zone is in, as `gb`.
pub fn country_of_zone(zone: &str) -> Option<&'static str> {
    let is_in = |zones: &mut std::str::SplitAsciiWhitespace<'_>| {
        zones.any(|known| known.eq_ignore_ascii_case(zone))
    };
    zones().find_map(|(country, mut zones)| is_in(&mut zones).then_some(country))
}

/// The country that the clock of the computer is set to. `None` when it does not say.
pub fn country_of_clock() -> Option<&'static str> {
    country_of_zone(&iana_time_zone::get_timezone().ok()?)
}

/// Where each of these is once those in a country are put first. The rest stays in its order. What
/// is given is the time zone of each, as a concert says that and not its country.
pub fn country_first(of: &[Option<String>], country: &str) -> Vec<usize> {
    let own: HashSet<String> = zones()
        .filter(|(known, _)| known.eq_ignore_ascii_case(country))
        .flat_map(|(_, zones)| zones.map(str::to_ascii_lowercase))
        .collect();
    let is_elsewhere = |&at: &usize| {
        !of[at]
            .as_ref()
            .is_some_and(|zone| own.contains(&zone.to_ascii_lowercase()))
    };
    let mut order: Vec<usize> = (0..of.len()).collect();
    order.sort_by_key(is_elsewhere);
    order
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn an_area_is_named_by_its_geohash() {
        let of = |latitude, longitude| {
            area_of(Point {
                latitude,
                longitude,
            })
        };
        assert_eq!(of(57.64911, 10.40744), "u4pr");
        assert_eq!(of(51.51, -0.13), "gcpv");
        assert_eq!(of(-33.87, 151.21), "r3gx");
    }

    #[test]
    fn every_city_is_in_a_country_with_a_clock() {
        for city in CITIES {
            assert!(
                zones().any(|(country, _)| country == city.country),
                "{city:?}"
            );
            let same = CITIES
                .iter()
                .filter(|other| (other.country, other.name) == (city.country, city.name));
            assert_eq!(same.count(), 1, "{city:?}");
        }
    }

    #[test]
    fn a_zone_is_in_one_country() {
        assert_eq!(country_of_zone("Europe/London"), Some("gb"));
        assert_eq!(country_of_zone("europe/kyiv"), Some("ua"));
        assert_eq!(country_of_zone("Europe/Kiev"), Some("ua"));
        assert_eq!(country_of_zone("Etc/UTC"), None);
        let mut seen = HashSet::new();
        assert!(zones().all(|(_, mut zones)| zones.all(|zone| seen.insert(zone))));
    }

    #[test]
    fn a_country_comes_first_and_the_rest_keeps_its_order() {
        let zones = [
            "America/New_York",
            "Europe/London",
            "",
            "GB",
            "Europe/Paris",
        ];
        let zones = zones.map(|zone| (!zone.is_empty()).then(|| zone.to_owned()));
        assert_eq!(country_first(&zones, "GB"), [1, 3, 0, 2, 4]);
        assert_eq!(country_first(&zones, "xx"), [0, 1, 2, 3, 4]);
    }
}
