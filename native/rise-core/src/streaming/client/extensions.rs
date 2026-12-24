//! The extensions that can be downloaded: the packages of the catalogue's releases.

use std::collections::HashSet;
use std::io::Cursor;

use serde::{Deserialize, Serialize};

use super::net::Request;
use super::{Client, Failure};
use crate::error::CoreError;
use crate::extensions::package::Package;
use crate::extensions::store::{Listing, Store};
use crate::files::is_newer;
use crate::tasks::lock;
use crate::text::case_key;

const RELEASES: &str =
    "https://api.github.com/repos/raynedotstudio/risems-core-extensions/releases";
/// Many times the largest package there is.
const MOST_BYTES: usize = 512 * 1024 * 1024;

/// A package the catalogue has.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Offered {
    pub url: String,
    #[serde(flatten)]
    pub listing: Listing,
}

#[derive(Deserialize)]
struct Release {
    draft: bool,
    #[serde(default)]
    assets: Vec<Asset>,
}

#[derive(Deserialize)]
struct Asset {
    name: String,
    browser_download_url: String,
}

/// Where the newest package of each name is. The newest release comes first.
fn newest_packages(releases: &[u8]) -> Vec<String> {
    let releases: Vec<Release> = serde_json::from_slice(releases).unwrap_or_default();
    let mut seen = HashSet::new();
    let assets = releases.into_iter().filter(|r| !r.draft);
    assets
        .flat_map(|release| release.assets)
        .filter(|asset| {
            let name = case_key(&asset.name);
            name.ends_with(".RMPX") && seen.insert(name)
        })
        .map(|asset| asset.browser_download_url)
        .collect()
}

impl Client {
    /// The newest package of every extension in the catalogue; none when it cannot be reached.
    /// Each is downloaded once a session, to read what it is.
    pub async fn offered_extensions(&self, store: &Store) -> Vec<Offered> {
        let mut request = Request::get(RELEASES)
            .header("User-Agent", "RiseMediaPlayer")
            .header("Accept", "application/vnd.github+json")
            .at_most(8 * 1024 * 1024);
        request.is_extra = true;
        let releases = self.net.public(request).await.unwrap_or_default();
        let mut offered = Vec::new();
        // One after another: a package can be tens of megabytes.
        for url in newest_packages(&releases) {
            let known = lock(&self.offered).get(&url).cloned();
            let listing = match known {
                Some(listing) => Some(listing),
                None => self
                    .package(&url)
                    .await
                    .and_then(|bytes| Package::read(Cursor::new(bytes)).ok())
                    .and_then(|mut package| store.read_offered(&mut package)),
            };
            if let Some(listing) = listing {
                lock(&self.offered).insert(url.clone(), listing.clone());
                offered.push(Offered { url, listing });
            }
        }
        offered
    }

    /// The catalogue's packages that are newer than what is installed, or are not installed when
    /// `with_missing` is set.
    pub async fn newer_extensions(&self, store: &Store, with_missing: bool) -> Vec<Offered> {
        let mut offered = self.offered_extensions(store).await;
        let installed = store.installed();
        offered.retain(|offer| {
            let id = case_key(&offer.listing.id);
            match installed.iter().find(|known| case_key(&known.id) == id) {
                Some(known) => is_newer(&offer.listing.version, &known.version),
                None => with_missing,
            }
        });
        offered
    }

    /// Downloads a package and installs it.
    pub async fn install_extension(&self, mut store: Store, url: &str) -> Result<Listing, Failure> {
        let Some(bytes) = self.package(url).await else {
            return Err(Failure::Unreadable(
                "The extension could not be downloaded.".into(),
            ));
        };
        let installed = Package::read(Cursor::new(bytes)).and_then(|mut p| store.install(&mut p));
        for line in store.take_log() {
            self.net.log(line);
        }
        installed.map_err(|error: CoreError| error.into())
    }

    async fn package(&self, url: &str) -> Option<Vec<u8>> {
        self.net.public(Request::get(url).at_most(MOST_BYTES)).await
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_newest_package_of_each_name_is_taken() {
        let json = br#"[
            {"draft":true,"assets":[{"name":"a.rmpx","browser_download_url":"draft"}]},
            {"draft":false,"assets":[
                {"name":"a.rmpx","browser_download_url":"a2"},
                {"name":"notes.txt","browser_download_url":"n"}]},
            {"draft":false,"assets":[
                {"name":"A.RMPX","browser_download_url":"a1"},
                {"name":"b.rmpx","browser_download_url":"b1"}]}
        ]"#;
        assert_eq!(newest_packages(json), ["a2", "b1"]);
        assert!(newest_packages(b"{}").is_empty());
    }
}
