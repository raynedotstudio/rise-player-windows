//! What Linux says about a device that is plugged in. The kernel shows its devices as folders; the
//! rest is asked of UDisks, which the desktops use for drives.

use std::fs;
use std::path::{Path, PathBuf};

use super::{Disk, Portable, UsbIdentity};
use crate::unix::{device_of, run};

const APPLE: &str = "05ac";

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
