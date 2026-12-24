//! What Linux says about a device that is plugged in. The kernel shows its devices as folders; the
//! rest is asked of UDisks, which the desktops use for drives.

use std::fs;
use std::path::{Path, PathBuf};
use std::time::Duration;

use rise_core::devices::DeviceDescriptor;

use super::files::Files;
use super::{signs_of, About, Disk, Portable, Seen, UsbIdentity};
use crate::unix::{device_of, mounts, run};

const APPLE: &str = "05ac";
/// As USB numbers the kinds of devices.
const HUB: &str = "09";
const DRIVE: &str = "08";
const USB: &str = "/sys/bus/usb/devices";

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

/// Differs once a device or a drive has come or gone.
pub fn signs() -> u64 {
    let names = fs::read_dir(USB).into_iter().flatten();
    let names = names.filter_map(|entry| Some(entry.ok()?.file_name()));
    let mut names: Vec<_> = names.collect();
    names.sort();
    signs_of(&(names, mounts()))
}

pub fn present() -> Option<Vec<Seen>> {
    let folders = fs::read_dir(USB).ok()?;
    let folders = folders.filter_map(|entry| fs::canonicalize(entry.ok()?.path()).ok());
    let folders: Vec<_> = folders.collect();
    Some(present_in(&folders, &drives()))
}

/// The drives that can be read now, with the USB devices they are of.
fn drives() -> Vec<(PathBuf, String, PathBuf)> {
    let drive = |(device, root): (String, PathBuf)| {
        let name = device.strip_prefix("/dev/")?;
        let block = fs::canonicalize(Path::new("/sys/class/block").join(name)).ok()?;
        Some((usb_folder_above(&block)?, device, root))
    };
    mounts().into_iter().filter_map(drive).collect()
}

fn present_in(folders: &[PathBuf], drives: &[(PathBuf, String, PathBuf)]) -> Vec<Seen> {
    let mut all = Vec::new();
    for folder in folders {
        // The parts of a device are in the list too.
        if !folder.join("idProduct").is_file() || said(folder, "bDeviceClass") == HUB {
            continue;
        }
        if said(folder, "idVendor") == APPLE && !is_apple_player(&said(folder, "idProduct")) {
            continue;
        }
        let of_it = drives.iter().filter(|(usb, _, _)| usb == folder);
        let mut of_it: Vec<_> = of_it
            .map(|(_, device, root)| Seen {
                id: device.clone(),
                root: Some(root.clone()),
                is_drive: true,
            })
            .collect();
        // The same drive can be in several places.
        of_it.dedup_by(|a, b| a.id == b.id);
        if of_it.is_empty() {
            of_it.push(Seen {
                id: folder.to_string_lossy().into_owned(),
                root: None,
                is_drive: parts(folder).any(|part| said(&part, "bInterfaceClass") == DRIVE),
            });
        }
        all.append(&mut of_it);
    }
    all
}

/// The folders of what a device can do, which are inside its own.
fn parts(folder: &Path) -> impl Iterator<Item = PathBuf> {
    let entries = fs::read_dir(folder).into_iter().flatten();
    let paths = entries.filter_map(|entry| Some(entry.ok()?.path()));
    paths.filter(|path| path.join("bInterfaceClass").is_file())
}

pub fn about(seen: &Seen) -> About {
    let Some(folder) = usb_folder(&seen.id) else {
        return About::default();
    };
    let mut about = about_in(&folder);
    // What its chip says, which can be more than the USB connection does.
    let chip = seen.id.strip_prefix("/dev/").and_then(|name| {
        let drive = fs::canonicalize(Path::new("/sys/class/block").join(name)).ok()?;
        let mut chips = drive.ancestors().map(|folder| folder.join("device"));
        chips.find(|folder| folder.join("rev").is_file())
    });
    if let Some(chip) = chip {
        let (vendor, model) = (said(&chip, "vendor"), said(&chip, "model"));
        let id = format!(r"USBSTOR\DISK&VEN_{vendor}&PROD_{model}");
        about.device.hardware_ids.push(id);
    }
    about.device.id.clone_from(&seen.id);
    about.device.is_mass_storage = seen.is_drive;
    about
}

/// Says it the way Windows does, whose words the rules for telling devices apart are about.
fn about_in(folder: &Path) -> About {
    let name = said(folder, "product");
    let hardware = format!(
        r"USB\VID_{}&PID_{}&REV_{}",
        said(folder, "idVendor"),
        said(folder, "idProduct"),
        said(folder, "bcdDevice")
    );
    let kinds = parts(folder).map(|part| {
        if said(&part, "interface") == "MTP" {
            r"USB\MS_COMP_MTP".to_owned()
        } else {
            format!(r"USB\Class_{}", said(&part, "bInterfaceClass"))
        }
    });
    About {
        device: DeviceDescriptor {
            manufacturer: said(folder, "manufacturer"),
            model: name.clone(),
            name,
            hardware_ids: vec![hardware],
            compatible_ids: kinds.collect(),
            ..DeviceDescriptor::default()
        },
        serial: portable_in(folder).serial,
        ..About::default()
    }
}

/// The folder of the USB device that something belongs to. `id` is such a folder, the name of one
/// (`1-4`), or a drive (`/dev/sdb1`).
fn usb_folder(id: &str) -> Option<PathBuf> {
    let start = if let Some(name) = id.strip_prefix("/dev/") {
        Path::new("/sys/class/block").join(name)
    } else if id.starts_with("/sys/") {
        id.into()
    } else if !id.is_empty() && !id.contains(['/', '\\']) && !id.starts_with('.') {
        Path::new("/sys/bus/usb/devices").join(id)
    } else {
        return None;
    };
    usb_folder_above(&fs::canonicalize(start).ok()?)
}

/// The nearest folder of a USB device, from the inside out.
fn usb_folder_above(start: &Path) -> Option<PathBuf> {
    let found = start.ancestors().find(|f| f.join("idProduct").is_file());
    found.map(Path::to_path_buf)
}

/// What a device says, which the kernel keeps in small files.
fn said(folder: &Path, name: &str) -> String {
    let text = fs::read(folder.join(name)).unwrap_or_default();
    String::from_utf8_lossy(&text).trim().to_owned()
}

pub fn usb_identity(id: &str) -> Option<UsbIdentity> {
    usb_folder(id).map(|folder| identity_in(&folder))
}

fn identity_in(folder: &Path) -> UsbIdentity {
    UsbIdentity {
        product: said(folder, "idProduct").to_ascii_uppercase(),
        serial: said(folder, "serial"),
    }
}

pub fn disk(root: &Path) -> Option<Disk> {
    let device = device_of(root)?;
    let name = device.strip_prefix("/dev/")?;
    let drive = fs::canonicalize(Path::new("/sys/class/block").join(name)).ok()?;
    // The drive itself is above its parts, and says what its chip does.
    let chip = drive.ancestors().map(|folder| folder.join("device"));
    let chip = chip.into_iter().find(|folder| folder.join("rev").is_file());
    Some(Disk {
        serial: usb_folder_above(&drive)
            .map(|usb| said(&usb, "serial"))
            .unwrap_or_default(),
        revision: chip.map(|chip| said(&chip, "rev")).unwrap_or_default(),
    })
}

pub fn portable(id: &str) -> Option<Portable> {
    usb_folder(id).map(|folder| portable_in(&folder))
}

fn portable_in(folder: &Path) -> Portable {
    let name = said(folder, "product");
    // What an iPhone gives here is its identifier, and no version of its software.
    let is_apple = said(folder, "idVendor") == APPLE;
    Portable {
        model: name.clone(),
        name,
        firmware: String::new(),
        serial: if is_apple {
            String::new()
        } else {
            said(folder, "serial")
        },
        ..Portable::default()
    }
}

pub fn label(root: &Path) -> Option<String> {
    let device = fs::canonicalize(device_of(root)?).ok()?;
    // Links to the drives, named by their labels.
    let links = fs::read_dir("/dev/disk/by-label")
        .ok()?
        .filter_map(Result::ok);
    let link = links
        .into_iter()
        .find(|link| fs::canonicalize(link.path()).is_ok_and(|to| to == device))?;
    Some(label_in(&link.file_name().to_string_lossy()))
}

/// The label in the name of a link, in which `\x20` is a space.
fn label_in(name: &str) -> String {
    let mut plain = Vec::with_capacity(name.len());
    let mut rest = name;
    while let Some(at) = rest.find("\\x") {
        plain.extend(&rest.as_bytes()[..at]);
        let code = rest.get(at + 2..at + 4);
        match code.and_then(|code| u8::from_str_radix(code, 16).ok()) {
            Some(code) => {
                plain.push(code);
                rest = &rest[at + 4..];
            }
            None => {
                plain.extend(b"\\x");
                rest = &rest[at + 2..];
            }
        }
    }
    plain.extend(rest.as_bytes());
    String::from_utf8_lossy(&plain).into_owned()
}

pub fn set_label(root: &Path, label: &str) -> bool {
    let Some(device) = device_of(root) else {
        return false;
    };
    let name = device.trim_start_matches("/dev/");
    // As UDisks writes names: what is no letter or digit as `_` and its number.
    let name: String = name
        .bytes()
        .map(|byte| match byte {
            byte if byte.is_ascii_alphanumeric() => char::from(byte).to_string(),
            byte => format!("_{byte:02x}"),
        })
        .collect();
    let object = format!("/org/freedesktop/UDisks2/block_devices/{name}");
    let service = "org.freedesktop.UDisks2";
    let interface = "org.freedesktop.UDisks2.Filesystem";
    let arguments = [
        "call", service, &object, interface, "SetLabel", "sa{sv}", label, "0",
    ];
    run("busctl", &arguments).is_some()
}

pub fn eject(id: &str, root: Option<&Path>) -> bool {
    let from_id = || id.starts_with("/dev/").then(|| id.to_owned());
    let Some(device) = root.and_then(device_of).or_else(from_id) else {
        return false;
    };
    // It cannot be turned off while it is in use, so the first need not be asked how it went.
    run("udisksctl", &["unmount", "--block-device", &device]);
    run("udisksctl", &["power-off", "--block-device", &device]).is_some()
}

/// The desktops have pictures of their own for devices.
pub fn icon(_number: u16) -> Option<Vec<u8>> {
    None
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_usb_device_is_read_from_its_folder() {
        let top = std::env::temp_dir().join(format!("rise-usb-{}", std::process::id()));
        let usb = top.join("usb1/1-4");
        let part = usb.join("1-4:1.0/host4/block/sdb/sdb1");
        fs::create_dir_all(&part).expect("folders");
        for (name, text) in [
            ("idVendor", "05ac\n"),
            ("idProduct", "12a8\n"),
            ("serial", "0000802700112233\n"),
            ("product", "iPhone\n"),
        ] {
            fs::write(usb.join(name), text).expect("write");
        }
        assert_eq!(usb_folder_above(&part).as_ref(), Some(&usb));
        let identity = identity_in(&usb);
        assert_eq!(
            (&*identity.product, &*identity.serial),
            ("12A8", "0000802700112233")
        );
        let portable = portable_in(&usb);
        assert_eq!((&*portable.name, &*portable.serial), ("iPhone", ""));
        fs::write(usb.join("idVendor"), "04e8").expect("write");
        assert_eq!(portable_in(&usb).serial, "0000802700112233");
        fs::remove_dir_all(&top).expect("remove");
        assert_eq!(usb_folder_above(&part), None);
    }

    #[test]
    fn what_is_plugged_in_is_listed() {
        let top = std::env::temp_dir().join(format!("rise-usb-list-{}", std::process::id()));
        let device = |name: &str, files: &[(&str, &str)], kind: &str| {
            let folder = top.join(name);
            let part = folder.join(format!("{name}:1.0"));
            fs::create_dir_all(&part).expect("folders");
            fs::write(part.join("bInterfaceClass"), kind).expect("write");
            for (name, text) in files {
                fs::write(folder.join(name), text).expect("write");
            }
            folder
        };
        let ids = |vendor, product| [("idVendor", vendor), ("idProduct", product)];
        let hub = [("bDeviceClass", "09"), ("idProduct", "0002")];
        let folders = [
            device("1-1", &hub, "09"),
            device("1-2", &ids("05ac", "024f"), "03"),
            device("1-3", &ids("05ac", "12a8"), "06"),
            device("1-4", &ids("05ac", "1261"), "08"),
            device("1-5", &ids("0781", "5567"), "08"),
        ];
        let root = PathBuf::from("/media/iPod");
        let drives = [(folders[3].clone(), "/dev/sdb2".to_owned(), root.clone())];
        let seen = present_in(&folders, &drives);
        let seen: Vec<_> = seen
            .iter()
            .map(|s| (s.id.rsplit('/').next().unwrap_or(""), &s.root, s.is_drive))
            .collect();
        assert_eq!(
            seen,
            [
                ("1-3", &None, false),
                ("sdb2", &Some(root), true),
                ("1-5", &None, true)
            ]
        );
        let phone = about_in(&folders[2]).device;
        assert_eq!(phone.compatible_ids, [r"USB\Class_06"]);
        let phone = DeviceDescriptor {
            id: "1-3".into(),
            ..phone
        };
        assert_eq!(
            rise_core::devices::classify(&phone),
            Some(rise_core::devices::MediaDeviceKind::AppleDevice)
        );
        fs::remove_dir_all(&top).expect("remove");
        assert_eq!(signs(), signs());
    }

    #[test]
    fn labels_are_read() {
        assert_eq!(label_in(r"Ana\x27s\x20iPod"), "Ana's iPod");
        assert_eq!(label_in(r"\xc3\xa9\xZZ\x2"), r"é\xZZ\x2");
    }

    #[test]
    fn what_is_not_there_is_not_found() {
        for id in ["", "..", "9-9", "/dev/none", "/sys/none", r"\\?\usb#vid"] {
            assert_eq!(usb_identity(id), None, "{id}");
        }
        assert!(!set_label(Path::new("/no such folder"), "a"));
        assert!(!eject("", None));
    }
}
