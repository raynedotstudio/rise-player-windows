//! What macOS says about a device that is plugged in, asked of the system's own tools.

use std::path::{Path, PathBuf};
use std::time::Duration;

use rise_core::devices::DeviceDescriptor;
use serde_json::Value;

use super::files::Files;
use super::{signs_of, About, Disk, Portable, Seen, UsbIdentity};
use crate::unix::{mounts, run};

const APPLE: &str = "05ac";

/// Nobody tells of a change here, so it is looked for this often.
pub const REST: Duration = Duration::from_secs(2);

/// Would tell of a change at once.
pub struct Bell;

impl Bell {
    pub fn new(_ring: impl Fn() + Send + Sync + 'static) -> Self {
        Self
    }
}

pub use crate::unix::space;

/// The system has no way of its own to a device's files.
pub fn files(_id: &str) -> Option<Box<dyn Files>> {
    None
}

/// Whether an Apple product has media on it: iPods, iPhones and iPads, but no keyboards.
fn is_apple_player(product: &str) -> bool {
    let number = u16::from_str_radix(product, 16);
    number.is_ok_and(|number| (0x1200..=0x12FF).contains(&number))
}

/// Differs once a device or a drive has come or gone. The list with everything about them takes far
/// longer.
pub fn signs() -> u64 {
    signs_of(&(run("ioreg", &["-p", "IOUSB", "-w0"]), mounts()))
}

pub fn present() -> Option<Vec<Seen>> {
    let all = connected()?;
    let mut devices = Vec::new();
    list(&all, &mut devices);
    Some(devices.into_iter().filter_map(seen).collect())
}

/// Every device, and those that are plugged into it.
fn list<'a>(value: &'a Value, all: &mut Vec<&'a Value>) {
    match value {
        Value::Array(items) => items.iter().for_each(|item| list(item, all)),
        Value::Object(members) => {
            if members.contains_key("product_id") {
                all.push(value);
            }
            members.values().for_each(|item| list(item, all));
        }
        _ => {}
    }
}

/// None for what has no way to be known again, or no media.
fn seen(device: &Value) -> Option<Seen> {
    let is_apple = vendor_of(device) == APPLE;
    if is_apple && !is_apple_player(&identity_of(device).product) {
        return None;
    }
    let disk = device["Media"].as_array().and_then(|disks| disks.first());
    let serial = said(device, "serial_num");
    let id = match disk {
        Some(disk) => format!("/dev/{}", said(disk, "bsd_name")),
        None if serial.is_empty() => return None,
        None => serial.to_owned(),
    };
    Some(Seen {
        id,
        root: disk.and_then(mount_of),
        is_drive: disk.is_some(),
    })
}

/// Where a disk or the first part of it can be read.
fn mount_of(disk: &Value) -> Option<PathBuf> {
    let own = Some(said(disk, "mount_point")).filter(|mount| !mount.is_empty());
    own.map(PathBuf::from).or_else(|| {
        let parts = disk["volumes"].as_array()?;
        parts.iter().find_map(mount_of)
    })
}

/// The four digits in `0x04e8  (Samsung Electronics Co., Ltd.)`.
fn vendor_of(device: &Value) -> String {
    let vendor = said(device, "vendor_id");
    if vendor.starts_with("apple") {
        return APPLE.to_owned();
    }
    let digits = vendor.trim_start_matches("0x").split(' ').next();
    digits.unwrap_or_default().to_ascii_lowercase()
}

pub fn about(seen: &Seen) -> About {
    let all = connected().unwrap_or_default();
    let device = find(&all, &|device| is_known_by(device, &seen.id));
    let mut about = device.map(about_of).unwrap_or_default();
    about.device.id.clone_from(&seen.id);
    about.device.is_mass_storage = seen.is_drive;
    about
}

/// Says it the way Windows does, whose words the rules for telling devices apart are about.
fn about_of(device: &Value) -> About {
    let name = said(device, "_name").to_owned();
    let product = identity_of(device).product;
    let hardware = format!(r"USB\VID_{}&PID_{product}", vendor_of(device));
    let mut ids = vec![hardware];
    if !device["Media"].is_null() {
        ids.push(format!(
            r"USBSTOR\DISK&VEN_{}&PROD_{name}",
            said(device, "manufacturer")
        ));
    }
    About {
        device: DeviceDescriptor {
            manufacturer: said(device, "manufacturer").to_owned(),
            model: name.clone(),
            name,
            hardware_ids: ids,
            ..DeviceDescriptor::default()
        },
        firmware: said(device, "bcd_device").to_owned(),
        serial: said(device, "serial_num").to_owned(),
        ..About::default()
    }
}

/// Everything that is plugged in over USB.
fn connected() -> Option<Value> {
    let answer = run("system_profiler", &["-json", "SPUSBDataType"])?;
    serde_json::from_slice(&answer).ok()
}

/// The device that `is_it` is true of, among a device's own and all that are plugged into it.
fn find<'a>(value: &'a Value, is_it: &dyn Fn(&Value) -> bool) -> Option<&'a Value> {
    match value {
        Value::Array(items) => items.iter().find_map(|item| find(item, is_it)),
        Value::Object(members) => {
            // Those further in come first, as a hub is no answer.
            let inner = members.values().find_map(|item| find(item, is_it));
            inner.or_else(|| {
                let is_device = members.contains_key("product_id");
                (is_device && is_it(value)).then_some(value)
            })
        }
        _ => None,
    }
}

fn said<'a>(device: &'a Value, name: &str) -> &'a str {
    device[name].as_str().unwrap_or_default().trim()
}

/// Whether a device is the one with this identifier: its serial number, with or without the dash
/// that iOS writes, or a disk of it (`/dev/disk4`).
fn is_known_by(device: &Value, id: &str) -> bool {
    let plain = |text: &str| text.replace('-', "").to_ascii_lowercase();
    let serial = plain(said(device, "serial_num"));
    if !serial.is_empty() && serial == plain(id) {
        return true;
    }
    let disk = id.trim_start_matches("/dev/");
    disk.starts_with("disk") && has_disk(&device["Media"], "bsd_name", disk)
}

/// Whether one of the disks of a device, or a part of one, has this for a value.
fn has_disk(disks: &Value, name: &str, value: &str) -> bool {
    disks
        .as_array()
        .into_iter()
        .flatten()
        .any(|disk| said(disk, name) == value || has_disk(&disk["volumes"], name, value))
}

/// The digits of a number such as `0x12a8`.
fn identity_of(device: &Value) -> UsbIdentity {
    let product = said(device, "product_id").trim_start_matches("0x");
    UsbIdentity {
        product: product.to_ascii_uppercase(),
        serial: said(device, "serial_num").to_owned(),
    }
}

pub fn usb_identity(id: &str) -> Option<UsbIdentity> {
    if id.is_empty() {
        return None;
    }
    let all = connected()?;
    find(&all, &|device| is_known_by(device, id)).map(identity_of)
}

pub fn disk(root: &Path) -> Option<Disk> {
    let root = root.to_str()?.trim_end_matches('/');
    let all = connected()?;
    let device = find(&all, &|device| {
        !root.is_empty() && has_disk(&device["Media"], "mount_point", root)
    })?;
    Some(Disk {
        serial: said(device, "serial_num").to_owned(),
        revision: said(device, "bcd_device").to_owned(),
    })
}

pub fn portable(id: &str) -> Option<Portable> {
    if id.is_empty() {
        return None;
    }
    let all = connected()?;
    let name = said(find(&all, &|device| is_known_by(device, id))?, "_name").to_owned();
    // The serial number here is the identifier of an iPhone, which is known already.
    Some(Portable {
        model: name.clone(),
        name,
        ..Portable::default()
    })
}

pub fn label(root: &Path) -> Option<String> {
    let answer = run("diskutil", &["info", "-plist", root.to_str()?])?;
    let answer = String::from_utf8(answer).ok()?;
    // The system itself is a part of a disk, whose folders are none.
    let is_whole = text_in(&answer, "MountPoint").is_some_and(|mount| Path::new(&mount) == root);
    text_in(&answer, "VolumeName").filter(|name| is_whole && !name.trim().is_empty())
}

/// The text a property list has under a key.
fn text_in(list: &str, key: &str) -> Option<String> {
    let (_, after) = list.split_once(&format!("<key>{key}</key>"))?;
    let (text, _) = after
        .trim_start()
        .strip_prefix("<string>")?
        .split_once("</string>")?;
    // The last one makes the sign the others start with.
    let signs = [
        ("&lt;", "<"),
        ("&gt;", ">"),
        ("&quot;", "\""),
        ("&apos;", "'"),
        ("&amp;", "&"),
    ];
    Some(signs.iter().fold(text.to_owned(), |text, (code, sign)| {
        text.replace(code, sign)
    }))
}

pub fn set_label(root: &Path, name: &str) -> bool {
    // Asked first, as the tool would rename the whole disk a folder is on.
    let Some(folder) = root.to_str().filter(|_| label(root).is_some()) else {
        return false;
    };
    run("diskutil", &["rename", folder, name]).is_some()
}

pub fn eject(id: &str, root: Option<&Path>) -> bool {
    let disk = match root {
        Some(root) => root.to_str(),
        None => Some(id).filter(|id| id.starts_with("/dev/disk")),
    };
    disk.is_some_and(|disk| run("diskutil", &["eject", disk]).is_some())
}

/// The system has symbols of its own for devices, which only an app for it can draw.
pub fn icon(_number: u16) -> Option<Vec<u8>> {
    None
}

#[cfg(test)]
mod tests {
    use super::*;

    fn plugged_in() -> Value {
        serde_json::json!({ "SPUSBDataType": [{
            "_name": "USB31Bus",
            "_items": [
                { "_name": "Hub", "product_id": "0x0610", "_items": [
                    { "_name": "iPhone", "product_id": "0x12a8", "serial_num": "0000802700112233" },
                ]},
                { "_name": "iPod", "product_id": "0x1261", "bcd_device": "1.30", "serial_num": "000A2700",
                  "Media": [{ "bsd_name": "disk4", "volumes": [
                      { "bsd_name": "disk4s2", "mount_point": "/Volumes/Kitchen" } ] }] },
            ],
        }]})
    }

    #[test]
    fn a_device_is_found_among_all() {
        let all = plugged_in();
        let product = |id: &str| {
            find(&all, &|device| is_known_by(device, id)).map(|device| identity_of(device).product)
        };
        assert_eq!(product("00008027-00112233").as_deref(), Some("12A8"));
        assert_eq!(product("/dev/disk4s2").as_deref(), Some("1261"));
        assert_eq!(product("disk4").as_deref(), Some("1261"));
        assert_eq!(product("disk5"), None);
        let ipod = find(&all, &|device| {
            has_disk(&device["Media"], "mount_point", "/Volumes/Kitchen")
        });
        assert_eq!(ipod.map(|ipod| said(ipod, "bcd_device")), Some("1.30"));
    }

    #[test]
    fn what_is_plugged_in_is_listed() {
        let all = serde_json::json!({ "SPUSBDataType": [{ "_items": [
            { "_name": "Keyboard", "product_id": "0x024f", "vendor_id": "apple_vendor_id", "serial_num": "1" },
            { "_name": "iPhone", "product_id": "0x12a8", "vendor_id": "apple_vendor_id", "serial_num": "0000802700112233" },
            { "_name": "WALKMAN", "product_id": "0x0ccd", "vendor_id": "0x054c  (Sony Corp.)", "manufacturer": "Sony",
              "Media": [{ "bsd_name": "disk4", "volumes": [{ "bsd_name": "disk4s1", "mount_point": "/Volumes/WALKMAN" }] }] },
        ]}]});
        let mut devices = Vec::new();
        list(&all, &mut devices);
        let found: Vec<_> = devices.iter().filter_map(|device| seen(device)).collect();
        assert_eq!(found.len(), 2);
        assert_eq!(
            (&*found[0].id, found[0].is_drive),
            ("0000802700112233", false)
        );
        assert_eq!(found[1].id, "/dev/disk4");
        assert_eq!(found[1].root, Some("/Volumes/WALKMAN".into()));
        let player = about_of(devices[2]).device;
        assert_eq!(player.hardware_ids[0], r"USB\VID_054c&PID_0CCD");
        let player = DeviceDescriptor {
            id: found[1].id.clone(),
            is_mass_storage: true,
            ..player
        };
        assert!(rise_core::devices::classify(&player).is_some());
    }

    #[test]
    fn a_property_list_is_read() {
        let list = "<key>MountPoint</key>\n\t<string>/</string>\n\t<key>VolumeName</key>\n\t<string>Ana&apos;s &amp;lt;</string>";
        assert_eq!(text_in(list, "VolumeName").as_deref(), Some("Ana's &lt;"));
        assert_eq!(text_in(list, "Size"), None);
    }

    #[test]
    fn what_is_not_there_is_not_found() {
        assert_eq!(usb_identity(""), None);
        assert!(!eject("", None));
        let folder = std::env::temp_dir();
        assert_eq!(label(&folder), None);
        assert!(!set_label(&folder, "a"));
    }
}
