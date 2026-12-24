//! Which software a device could be updated to.

use serde::Serialize;

use crate::error::CoreResult;
use crate::streaming::node;
use crate::text::{encode_component, is_blank};

/// The newest software Apple still signs for a device.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Update {
    pub latest_version: String,
    pub build_id: String,
    pub download_url: String,
    pub file_size_bytes: i64,
    pub is_update_available: bool,
}

/// Where what there is for a device such as `iPhone15,2` is listed.
pub fn url(product_type: &str) -> String {
    let product = encode_component(product_type.trim());
    format!("https://api.ipsw.me/v4/device/{product}?type=ipsw")
}

/// A version of two to four numbers. A name after it is passed over.
fn version(raw: &str) -> Option<Vec<u32>> {
    let raw = raw.split_whitespace().next()?;
    let parts = raw.split('.').map(|part| part.parse().ok());
    let mut version = parts.collect::<Option<Vec<u32>>>()?;
    if version.len() == 1 {
        version.push(0);
    }
    (version.len() <= 4).then_some(version)
}

/// Reads the list for a device that has `current`.
pub fn read(body: &[u8], current: &str) -> CoreResult<Option<Update>> {
    let list = node::parse(body)?;
    let list = node::Node::of(&list);
    let signed = list.list("firmwares").filter(|f| f.is_true("signed"));
    let known = signed.filter_map(|f| Some((version(f.text("version"))?, f)));
    // Of the same version, the first listed.
    let newest = known.reduce(|best, next| if next.0 > best.0 { next } else { best });
    Ok(newest.and_then(|(number, firmware)| {
        let url = firmware.text("url");
        (!is_blank(url)).then(|| Update {
            latest_version: firmware.text("version").to_owned(),
            build_id: firmware.text("buildid").to_owned(),
            download_url: url.to_owned(),
            file_size_bytes: firmware.long("filesize").unwrap_or(0),
            is_update_available: version(current).map_or(true, |current| number > current),
        })
    }))
}

#[cfg(test)]
mod tests {
    use super::*;

    const LIST: &[u8] = br#"{"firmwares":[
        {"signed":true,"version":"9.3.6","buildid":"13G37","url":"https://a/1","filesize":5},
        {"signed":false,"version":"18.9","buildid":"X","url":"https://a/2","filesize":6},
        {"signed":true,"version":"10.2","buildid":"14C","url":"https://a/3","filesize":7}]}"#;

    #[test]
    fn the_newest_signed_software_is_offered() {
        let update = read(LIST, "10.1.1").expect("readable").expect("an update");
        assert_eq!(update.latest_version, "10.2");
        assert_eq!(update.file_size_bytes, 7);
        assert!(update.is_update_available);
        for (current, is_newer) in [
            ("10.2", false),
            ("10.2 (14C)", false),
            ("11", false),
            ("", true),
        ] {
            let update = read(LIST, current).expect("readable").expect("an update");
            assert_eq!(update.is_update_available, is_newer, "{current}");
        }
        assert_eq!(read(br#"{"firmwares":[]}"#, "1").expect("readable"), None);
        assert!(read(b"<html>", "1").is_err());
    }

    #[test]
    fn a_product_is_part_of_the_address() {
        assert!(url(" iPhone15,2 ").contains("/iPhone15%2C2?"));
    }
}
