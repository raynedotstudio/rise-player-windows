//! Which software a device could be updated to, and what `idevicerestore` says while it does that.

use serde::Serialize;

use crate::error::CoreResult;
use crate::files::safe_file_name;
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

/// What to call a downloaded file, from its address or else from what it is for.
pub fn file_name(url: &str, product_type: &str, version: &str, build: &str) -> String {
    let path = url.split(['?', '#']).next().unwrap_or_default();
    let name = safe_file_name(path.rsplit('/').next().unwrap_or_default());
    name.or_else(|| safe_file_name(&format!("{product_type}_{version}_{build}.ipsw")))
        .unwrap_or_default()
}

/// How `idevicerestore` is asked to update a device, or to erase it as well. Without a file it
/// downloads the newest software itself.
pub fn arguments(udid: &str, file: Option<&str>, is_erased: bool) -> Vec<String> {
    let mut arguments = Vec::new();
    if is_erased {
        arguments.push("-e".to_owned());
    }
    let udid = udid.trim();
    // Anything shorter is no identifier. Without one it takes the only device there is.
    if udid.chars().filter(|c| *c != '-').count() >= 20 {
        arguments.extend(["-u".to_owned(), udid.to_owned()]);
    }
    let file = file.filter(|file| !is_blank(file));
    arguments.push(file.unwrap_or("-l").to_owned());
    arguments
}

/// What `idevicerestore` has said so far.
#[derive(Debug, Default)]
pub struct Restoring {
    last: String,
    problem: String,
}

impl Restoring {
    /// Takes a line, and gives how far it is in percent when the line says. `None` for a blank one.
    pub fn read(&mut self, line: &str, is_error: bool) -> Option<(String, Option<f64>)> {
        let line = line.trim();
        if line.is_empty() {
            return None;
        }
        line.clone_into(&mut self.last);
        let starts = line.get(..6).unwrap_or_default();
        if is_error || starts.eq_ignore_ascii_case("ERROR:") {
            line.clone_into(&mut self.problem);
        }
        Some((line.to_owned(), percent(line)))
    }

    /// Why it ended with an exit code other than 0.
    pub fn failure(&self, code: Option<i32>) -> String {
        let said = [&self.problem, &self.last];
        let Some(said) = said.into_iter().find(|said| !said.is_empty()) else {
            return match code {
                Some(code) => format!("idevicerestore exited with code {code}."),
                None => "idevicerestore was ended.".to_owned(),
            };
        };
        let lower = said.to_ascii_lowercase();
        let is_unseen = [
            "unable to discover device mode",
            "unable to connect to device",
            "irecv",
        ]
        .iter()
        .any(|sign| lower.contains(sign));
        if !is_unseen {
            return said.clone();
        }
        let need = if cfg!(windows) {
            "A Recovery/DFU WinUSB or Apple Mobile Device USB driver is required once the device enters Recovery/DFU mode."
        } else {
            "Once the device enters Recovery/DFU mode, this user must be allowed to use it over USB."
        };
        format!("{said} ({need})")
    }
}

/// The first percentage in a line.
fn percent(line: &str) -> Option<f64> {
    line.match_indices('%').find_map(|(at, _)| {
        let before = line[..at].trim_end();
        let is_part = |c: char| c.is_ascii_digit() || c == '.';
        let number = &before[before.trim_end_matches(is_part).len()..];
        let number: f64 = number.trim_matches('.').parse().ok()?;
        Some(number.clamp(0.0, 100.0))
    })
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
    fn a_file_has_the_name_it_has_on_the_server() {
        let name = |url| file_name(url, "iPhone15,2", "18.1", "22B83");
        assert_eq!(name("https://a/b/iPhone_18.ipsw?x=/y"), "iPhone_18.ipsw");
        assert_eq!(name("https://a/b/"), "iPhone15,2_18.1_22B83.ipsw");
        assert_eq!(name("https://a/b/..\\x.ipsw"), ".._x.ipsw");
    }

    #[test]
    fn a_restore_is_asked_for() {
        let udid = "00008110-001A2B3C4D5E6F70";
        assert_eq!(
            arguments(udid, Some("a.ipsw"), false),
            ["-u", udid, "a.ipsw"]
        );
        assert_eq!(arguments("E:", Some(" "), true), ["-e", "-l"]);
    }

    #[test]
    fn what_the_tool_says_is_understood() {
        let mut said = Restoring::default();
        assert_eq!(said.read("  ", true), None);
        assert_eq!(said.failure(Some(3)), "idevicerestore exited with code 3.");
        let read = |said: &mut Restoring, line| said.read(line, false).expect("a line").1;
        assert_eq!(
            read(&mut said, "Verifying restore: 42.5 % done"),
            Some(42.5)
        );
        assert_eq!(read(&mut said, "[====] 250%"), Some(100.0));
        assert_eq!(read(&mut said, "Extracting 100 files, % unknown"), None);
        assert!(said.failure(Some(1)).starts_with("Extracting"));
        said.read("error: Unable to discover device mode", false);
        said.read("Goodbye", false);
        let failure = said.failure(Some(1));
        assert!(failure.starts_with("error: Unable") && failure.contains("USB"));
    }

    #[test]
    fn a_product_is_part_of_the_address() {
        assert!(url(" iPhone15,2 ").contains("/iPhone15%2C2?"));
    }
}
