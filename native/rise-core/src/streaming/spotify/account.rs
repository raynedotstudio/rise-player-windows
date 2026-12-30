//! The plan an account is on.

use serde::Serialize;

use crate::streaming::node::read_or_default;
use crate::text::{contains_ignoring_case, is_blank};

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum Plan {
    /// Spotify did not say.
    #[default]
    Unknown,
    /// Any plan without on-demand playback.
    Free,
    Premium,
}

/// The plan a Spotify product string names (`premium`, `PREMIUM`, `free`, `open`).
pub fn plan_of(product: &str) -> Plan {
    if is_blank(product) {
        Plan::Unknown
    } else if contains_ignoring_case(product, "premium") {
        Plan::Premium
    } else {
        Plan::Free
    }
}

/// The country in either answer that [`parse_plan`] reads, as `gb`.
pub fn parse_country(json: &[u8]) -> Option<String> {
    read_or_default(json, |root| {
        let country = root.text("country");
        let is_code = country.len() == 2 && country.bytes().all(|b| b.is_ascii_alphabetic());
        is_code.then(|| country.to_ascii_lowercase())
    })
}

/// The plan in `/v1/me`, or in the product state Spotify's own clients load.
pub fn parse_plan(json: &[u8], is_product_state: bool) -> Plan {
    let names: &[&str] = if is_product_state {
        &["product", "type", "catalogue"]
    } else {
        &["product"]
    };
    read_or_default(json, |root| {
        names
            .iter()
            .map(|name| plan_of(root.text(name)))
            .find(|plan| *plan != Plan::Unknown)
            .unwrap_or_default()
    })
}
