//! Portable media devices: what the system and the devices themselves say about them. Telling them
//! apart is in `rise_core::devices`.

pub mod apple;
pub mod files;
mod pictures;
pub mod watch;

use std::path::{Path, PathBuf};

use rise_core::devices::apple::{identify, Clues, Hardware};
use rise_core::devices::{ipod, usbmux, DeviceDescriptor, MediaDeviceKind};
use rise_core::{CoreError, CoreResult};
use serde::{Deserialize, Serialize};

/// The longest name a drive can have, on the file systems of iPods.
const LONGEST_LABEL: usize = 11;

/// What a shell knows of an Apple device from finding it. Any of it can be missing.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct Found {
    /// What the system knows the device by. Windows: the path of its interface. Linux: its folder
    /// under `/sys`, or its drive. macOS: its serial number, or its disk.
    pub id: String,
    /// Where its drive is, for one that shows up as a drive.
    pub root: Option<String>,
    pub name: String,
    pub model: String,
    pub model_number: String,
    pub firmware: String,
    pub serial: String,
    pub hardware_ids: Vec<String>,
}

/// What an Apple device is.
#[derive(Debug, Default, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Description {
    pub name: String,
    pub hardware: Hardware,
    /// `None` when the device does not say.
    pub total_bytes: Option<i64>,
    pub free_bytes: Option<i64>,
}

/// A device that is plugged in, before anything is asked of it.
#[derive(Debug, Clone, PartialEq, Eq)]
struct Seen {
    id: String,
    /// Where its files are, for a drive that can be read now.
    root: Option<PathBuf>,
    is_drive: bool,
}

/// What the system knows of a device.
#[derive(Debug, Default)]
struct About {
    device: DeviceDescriptor,
    /// What it calls itself, when that is not the name the system has for it.
    own_name: String,
    model_number: String,
    firmware: String,
    serial: String,
    /// All its space, and what is free of it, for one that is no drive.
    space: Option<(u64, u64)>,
}

/// What a device says about itself over the system's protocol for portable devices.
#[derive(Debug, Default)]
struct Portable {
    name: String,
    model: String,
    firmware: String,
    serial: String,
    #[cfg_attr(not(windows), allow(dead_code))]
    manufacturer: String,
    #[cfg_attr(not(windows), allow(dead_code))]
    kind: Option<u32>,
    #[cfg_attr(not(windows), allow(dead_code))]
    space: Option<(u64, u64)>,
}

/// What is on the chip of a drive.
#[derive(Debug, Default, PartialEq, Eq)]
struct Disk {
    serial: String,
    revision: String,
}

/// The first that says anything, trimmed.
fn first<'a>(values: impl IntoIterator<Item = &'a str>) -> String {
    let filled = values.into_iter().map(str::trim).find(|v| !v.is_empty());
    filled.unwrap_or_default().to_owned()
}

/// Describes an Apple device from everything that knows something about it: the device itself, its
/// drive, its USB connection and the system. `libraries` is where those of libimobiledevice are.
/// It takes a few seconds with a device that does not answer.
pub fn describe(found: &Found, libraries: &Path) -> Description {
    let usb = sys::usb_identity(&found.id).unwrap_or_default();
    let Some(root) = found.root.as_deref().map(Path::new) else {
        return describe_phone(found, &usb, libraries);
    };
    let disk = sys::disk(root).unwrap_or_default();
    let own_name = name(root).unwrap_or_default();
    let name = first([&*own_name, &found.name, &found.model, "Apple Device"]);
    let hardware = identify(&Clues {
        root_path: found.root.clone(),
        name: Some(name.clone()),
        model: Some(found.model.clone()),
        usb_product: Some(usb.product),
        serial: Some(first([&*disk.serial, &found.serial])),
        disk_revision: Some(disk.revision),
        firmware: Some(first([
            &*found.firmware,
            &hardware_revision(&found.hardware_ids),
        ])),
        model_number: Some(found.model_number.clone()),
        udid: Some(usb.serial),
        ..Clues::default()
    });
    Description {
        name,
        hardware,
        ..Description::default()
    }
}

fn describe_phone(found: &Found, usb: &UsbIdentity, libraries: &Path) -> Description {
    let portable = sys::portable(&found.id).unwrap_or_default();
    let said = usbmux::ask(&usb.serial).unwrap_or_default();
    let name = first([&*said.device_name, &portable.name, &found.name]);
    let hardware = identify(&Clues {
        name: Some(name.clone()),
        model: Some(first([&*said.device_class, &portable.model, &found.model])),
        usb_product: Some(usb.product.clone()),
        serial: Some(first([
            &*portable.serial,
            &said.serial_number,
            &found.serial,
        ])),
        firmware: Some(first([
            &*said.product_version,
            &portable.firmware,
            &found.firmware,
            &hardware_revision(&found.hardware_ids),
        ])),
        model_number: Some(first([
            &*said.product_type,
            &portable.model,
            &found.model_number,
            &said.model_number,
        ])),
        udid: Some(first([&*said.unique_device_id, &usb.serial])),
        colour: Some(first([&*said.device_enclosure_color, &said.device_color])),
        hardware_model: Some(said.hardware_model),
        ..Clues::default()
    });
    let storage = apple::storage(libraries, &hardware.udid);
    Description {
        name,
        hardware,
        total_bytes: storage.as_ref().map(|storage| storage.total_bytes),
        free_bytes: storage.as_ref().map(|storage| storage.free_bytes),
    }
}

/// The name an iPod gives itself, or else its drive's.
pub fn name(root: &Path) -> Option<String> {
    ipod::name(root).or_else(|| sys::label(root))
}

/// What is on an iPod, with the name of its drive when it gives itself none.
pub fn library(root: &Path) -> ipod::Library {
    let mut library = ipod::library(root);
    if library.name.trim().is_empty() {
        library.name = sys::label(root).unwrap_or_default();
    }
    library
}

/// Gives an iPod another name, in its own files and on its drive. False when neither took it.
pub fn rename(root: &Path, name: &str) -> CoreResult<bool> {
    let name = name.trim();
    if name.is_empty() {
        return Ok(false);
    }
    let in_files = ipod::rename(root, name);
    let on_drive = name.encode_utf16().count() <= LONGEST_LABEL && sys::set_label(root, name);
    if on_drive {
        Ok(true)
    } else {
        in_files
    }
}

/// Makes a device safe to unplug. False when something still uses it.
pub fn eject(id: &str, root: Option<&Path>) -> bool {
    sys::eject(id, root)
}

/// The system's picture for a kind of device, kept in a folder; `None` when it has none. Only
/// Windows has such files: apps for Linux and macOS draw the system's own symbols.
pub fn icon(kind: MediaDeviceKind, folder: &Path) -> CoreResult<Option<PathBuf>> {
    // As the groups are numbered in `ddores.dll`.
    let number = match kind {
        MediaDeviceKind::Phone => 2035,
        MediaDeviceKind::Camera => 2555,
        MediaDeviceKind::AudioRecorder => 2014,
        MediaDeviceKind::Zune | MediaDeviceKind::MediaPlayer => 2018,
        MediaDeviceKind::AppleDevice => 2001,
    };
    let path = folder.join(format!("ddores-{number}.png"));
    if path.is_file() {
        return Ok(Some(path));
    }
    match sys::icon(number) {
        Some(png) => write_whole(&path, &png).map(|()| Some(path)),
        None => Ok(None),
    }
}

/// A number that differs when what it is made from does.
#[cfg_attr(
    not(any(windows, target_os = "linux", target_os = "macos")),
    allow(dead_code)
)]
fn signs_of(what: &impl std::hash::Hash) -> u64 {
    use std::hash::{DefaultHasher, Hasher};
    let mut hasher = DefaultHasher::new();
    what.hash(&mut hasher);
    hasher.finish()
}

/// Writes a file so that nobody reads one half written, making its folder if needed.
fn write_whole(path: &Path, bytes: &[u8]) -> CoreResult<()> {
    rise_core::files::write_whole(path, bytes).map_err(|error| CoreError::io(path, error))
}

/// What the USB connection of a device says.
#[derive(Debug, Default, PartialEq, Eq)]
struct UsbIdentity {
    /// Four hexadecimal digits.
    product: String,
    /// The serial number, which is the identifier of an iPhone or iPad.
    serial: String,
}

/// Reads an instance such as `USB\VID_05AC&PID_12A8\0000802700112233`. `None` for one that is not
/// a whole USB device.
#[cfg_attr(not(windows), allow(dead_code))]
fn usb_identity_in(instance: &str) -> Option<UsbIdentity> {
    // Windows compares these without regard to case, but gives them in capitals.
    let plain = instance.to_ascii_uppercase();
    let at = plain.find("PID_").filter(|_| !plain.contains("&MI_"))? + 4;
    let product = instance.get(at..at + 4)?.to_owned();
    let serial = instance[at + 4..].split_once('\\');
    let serial = serial.map_or("", |(_, serial)| serial);
    let serial = match serial.split_once('&') {
        // One that starts so was made up by Windows.
        Some(("", _)) | None => serial,
        Some((serial, _)) => serial,
    };
    Some(UsbIdentity {
        product,
        serial: serial.to_owned(),
    })
}

/// The version in a hardware identifier such as `USB\VID_05AC&PID_1261&REV_0130`: 1.30.
fn hardware_revision(ids: &[String]) -> String {
    let version = ids.iter().find_map(|id| {
        let at = id.to_ascii_uppercase().find("REV_")? + 4;
        let (major, minor) = (id.get(at..at + 2)?, id.get(at + 2..at + 4)?);
        let (major, minor): (u8, u8) = (major.parse().ok()?, minor.parse().ok()?);
        Some(format!("{major}.{minor}"))
    });
    version.unwrap_or_default()
}

/// Reads a `STORAGE_DEVICE_DESCRIPTOR`, in which the texts are named by where they start.
#[cfg_attr(not(windows), allow(dead_code))]
fn disk_in(descriptor: &[u8]) -> Option<Disk> {
    let text = |place: usize| {
        let offset: [u8; 4] = descriptor.get(place..place + 4)?.try_into().ok()?;
        let offset = u32::from_le_bytes(offset) as usize;
        let text = descriptor.get(offset..).filter(|_| offset > 0)?;
        let text = text.split(|byte| *byte == 0).next()?;
        Some(String::from_utf8_lossy(text).trim().to_owned())
    };
    (descriptor.len() >= 28).then(|| Disk {
        revision: text(20).unwrap_or_default(),
        serial: text(24).unwrap_or_default(),
    })
}

#[cfg(windows)]
#[path = "windows.rs"]
mod sys;

#[cfg(target_os = "linux")]
#[path = "linux.rs"]
mod sys;

#[cfg(target_os = "macos")]
#[path = "macos.rs"]
mod sys;

#[cfg(not(any(windows, target_os = "linux", target_os = "macos")))]
#[path = "none.rs"]
mod sys;

#[cfg(test)]
mod tests {
    use std::fs;

    use super::*;

    #[test]
    fn the_usb_connection_is_read() {
        let identity = |product: &str, serial: &str| {
            Some(UsbIdentity {
                product: product.into(),
                serial: serial.into(),
            })
        };
        for (instance, expected) in [
            (
                r"USB\VID_05AC&PID_12A8\0000802700112233",
                identity("12A8", "0000802700112233"),
            ),
            (
                r"usb\vid_05ac&pid_1261\000a27001234&0",
                identity("1261", "000a27001234"),
            ),
            (r"USB\VID_05AC&PID_12A8", identity("12A8", "")),
            (r"USB\VID_05AC&PID_12A8&MI_00\6&1234", None),
            (r"USB\ROOT_HUB30\4&1", None),
            ("PID_1é", None),
        ] {
            assert_eq!(usb_identity_in(instance), expected, "{instance}");
        }
    }

    #[test]
    fn the_revision_is_a_version() {
        let ids = [r"USB\VID_05AC", r"USB\VID_05AC&PID_1261&REV_0130"].map(str::to_owned);
        assert_eq!(hardware_revision(&ids), "1.30");
        assert_eq!(hardware_revision(&["REV_01".to_owned()]), "");
        assert_eq!(hardware_revision(&["REV_AB10".to_owned()]), "");
    }

    #[test]
    fn a_disk_descriptor_is_read() {
        let mut descriptor = vec![0; 28];
        descriptor[20] = 28;
        descriptor[24] = 33;
        descriptor.extend(b"1.62\0 000A2700 \0");
        let disk = disk_in(&descriptor).expect("disk");
        assert_eq!((&*disk.revision, &*disk.serial), ("1.62", "000A2700"));
        descriptor[24] = 200;
        assert_eq!(disk_in(&descriptor).expect("disk").serial, "");
        assert_eq!(disk_in(&descriptor[..20]), None);
    }

    #[test]
    fn an_ipod_is_described_and_renamed() {
        let root = std::env::temp_dir().join(format!("rise-ipod-{}", std::process::id()));
        fs::create_dir_all(root.join("iPod_Control").join("iTunes")).expect("folder");
        let found = Found {
            root: Some(root.to_string_lossy().into_owned()),
            name: "USB drive".into(),
            model: "iPod".into(),
            ..Found::default()
        };
        assert_eq!(name(&root), None);
        assert_eq!(describe(&found, Path::new("")).name, "USB drive");
        assert!(!rename(&root, " ").expect("rename"));
        assert!(rename(&root, " Kitchen ").expect("rename"));
        let ipod = describe(&found, Path::new(""));
        assert_eq!((&*ipod.name, ipod.total_bytes), ("Kitchen", None));
        assert_eq!(library(&root).name, "Kitchen");
        fs::remove_dir_all(&root).expect("remove");
    }

    #[test]
    fn a_device_that_is_gone_is_described_by_what_was_found() {
        let found = Found {
            id: r"\\?\usb#vid_05ac&pid_12a8#gone#{6ac27878-a6fa-4155-ba85-f98f491d4f33}".into(),
            name: "Ana's iPhone".into(),
            model: "Apple iPhone".into(),
            ..Found::default()
        };
        let usb = UsbIdentity::default();
        assert_eq!(sys::usb_identity(&found.id), None);
        assert!(!eject(&found.id, None));
        // With a real phone plugged in, this would describe that.
        if usbmux::ask("").is_none() {
            let phone = describe_phone(&found, &usb, Path::new(""));
            assert_eq!(phone.name, "Ana's iPhone");
            assert_eq!(phone.hardware.device_type, "iPhone");
            assert_eq!(phone.total_bytes, None);
        }
    }

    #[cfg(windows)]
    #[test]
    fn the_system_has_pictures() {
        let folder = std::env::temp_dir().join(format!("rise-icons-{}", std::process::id()));
        for kind in [
            MediaDeviceKind::Phone,
            MediaDeviceKind::Camera,
            MediaDeviceKind::AudioRecorder,
            MediaDeviceKind::MediaPlayer,
            MediaDeviceKind::AppleDevice,
        ] {
            let path = icon(kind, &folder).expect("write").expect("a picture");
            let png = fs::read(&path).expect("read");
            assert!(png.starts_with(b"\x89PNG"), "{kind:?}");
            assert_eq!(icon(kind, &folder).expect("kept"), Some(path));
        }
        fs::remove_dir_all(&folder).expect("remove");
    }

    #[cfg(windows)]
    #[test]
    fn folders_have_no_labels() {
        assert_eq!(sys::label(Path::new(r"C:\Windows")), None);
        assert!(!sys::set_label(Path::new(r"C:\Windows"), "Rise"));
    }
}
