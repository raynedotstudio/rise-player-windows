//! Recognising portable media devices (iPods, Zunes, phones, DAPs) from what the platform's
//! device enumeration reports about them, and what is on Apple's.

pub mod apple;
mod apple_looks;
mod apple_models;
pub mod details;
pub mod firmware;
pub mod ipod;
pub mod itunes_db;
pub mod plist;
pub mod portable;
pub mod sidebar;
pub mod telemetry;
pub mod usbmux;
pub mod wallpapers;

use serde::{Deserialize, Serialize};

use crate::text::is_blank;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum MediaDeviceKind {
    MediaPlayer,
    AppleDevice,
    Zune,
    Phone,
    Camera,
    AudioRecorder,
}

const WPD_TYPE_CAMERA: u32 = 1;
const WPD_TYPE_MEDIA_PLAYER: u32 = 2;
const WPD_TYPE_PHONE: u32 = 3;
const WPD_TYPE_VIDEO: u32 = 4;
const WPD_TYPE_AUDIO_RECORDER: u32 = 6;

const ZUNE_MARKERS: [&str; 4] = [
    "vid_045e&pid_0710",
    "vid_045e&pid_063e",
    "vid_045e&pid_063f",
    "vid_045e&pid_0640",
];

const APPLE_MARKERS: [&str; 6] = [
    "ipod",
    "iphone",
    "ipad",
    "vid_05ac",
    "ven_apple",
    "prod_ipod",
];

const MEDIA_PLAYER_KEYWORDS: [&str; 14] = [
    "ipod",
    "zune",
    "walkman",
    "sansa",
    "cowon",
    "fiio",
    "hidizs",
    "shanling",
    "astell",
    "hiby",
    "iriver",
    "archos",
    "mp3 player",
    "media player",
];

const PHONE_KEYWORDS: [&str; 12] = [
    "iphone",
    "ipad",
    "phone",
    "galaxy",
    "pixel",
    "xperia",
    "oneplus",
    "xiaomi",
    "redmi",
    "poco",
    "fairphone",
    "surface duo",
];

/// What the hardware of a player that shows up as a drive says.
const PLAYER_DRIVES: [&str; 5] = ["ven_apple", "prod_ipod", "zune", "walkman", "sansa"];
/// Windows has these for anything that gives its media to a computer.
const TRANSFERS_MEDIA: [&str; 2] = ["ms_comp_mtp", "usb\\class_06"];

/// Whether `text` has one of these lowercase words.
fn contains_any(text: &str, words: &[&str]) -> bool {
    let text = text.to_lowercase();
    words.iter().any(|word| text.contains(word))
}

/// What the platform knows about a connected device.
#[derive(Debug, Clone, Default, PartialEq, Eq, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct DeviceDescriptor {
    pub id: String,
    pub name: String,
    pub manufacturer: String,
    pub model: String,
    pub hardware_ids: Vec<String>,
    pub compatible_ids: Vec<String>,
    /// The Windows Portable Devices `WPD_DEVICE_TYPE`, when the device exposes one.
    pub wpd_device_type: Option<u32>,
    pub is_mass_storage: bool,
    /// The volume has an `iPod_Control` folder.
    pub has_ipod_control: bool,
}

/// What kind of media device this is; `None` when it is not one, such as a plain drive.
pub fn classify(device: &DeviceDescriptor) -> Option<MediaDeviceKind> {
    device.is_media_device().then(|| device.kind())
}

impl DeviceDescriptor {
    /// Whether it calls itself one of these.
    fn is_called(&self, words: &[&str]) -> bool {
        contains_any(&self.name, words) || contains_any(&self.model, words)
    }

    fn has_hardware(&self, markers: &[&str]) -> bool {
        self.hardware_ids.iter().any(|id| contains_any(id, markers))
    }

    fn is_media_device(&self) -> bool {
        if is_blank(&self.id) {
            return false;
        }
        if self.has_ipod_control {
            return true;
        }
        let is_usb_drive = self.is_mass_storage || contains_any(&self.id, &["usbstor"]);
        if !is_usb_drive && contains_any(&self.id, &["storage#volume#"]) {
            return false;
        }
        if matches!(
            self.wpd_device_type,
            Some(WPD_TYPE_MEDIA_PLAYER | WPD_TYPE_PHONE | WPD_TYPE_VIDEO | WPD_TYPE_AUDIO_RECORDER)
        ) || self.has_hardware(&ZUNE_MARKERS)
            || self.is_called(&MEDIA_PLAYER_KEYWORDS)
        {
            return true;
        }
        if is_usb_drive {
            return self.has_hardware(&PLAYER_DRIVES);
        }
        let compatible = &self.compatible_ids;
        self.wpd_device_type == Some(WPD_TYPE_CAMERA)
            || compatible
                .iter()
                .any(|id| contains_any(id, &TRANSFERS_MEDIA))
            || self.has_hardware(&["vid_05ac", "mtp"])
            || self.is_called(&PHONE_KEYWORDS)
    }

    fn kind(&self) -> MediaDeviceKind {
        if self.has_ipod_control
            || self.is_called(&APPLE_MARKERS)
            || contains_any(&self.manufacturer, &["apple"])
            || self.has_hardware(&APPLE_MARKERS)
        {
            return MediaDeviceKind::AppleDevice;
        }
        if self.is_called(&["zune"]) || self.has_hardware(&ZUNE_MARKERS) {
            return MediaDeviceKind::Zune;
        }
        match self.wpd_device_type {
            Some(WPD_TYPE_PHONE) => MediaDeviceKind::Phone,
            _ if self.is_called(&PHONE_KEYWORDS) => MediaDeviceKind::Phone,
            Some(WPD_TYPE_AUDIO_RECORDER) => MediaDeviceKind::AudioRecorder,
            Some(WPD_TYPE_CAMERA) => MediaDeviceKind::Camera,
            _ => MediaDeviceKind::MediaPlayer,
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn device(id: &str, name: &str) -> DeviceDescriptor {
        DeviceDescriptor {
            id: id.into(),
            name: name.into(),
            ..DeviceDescriptor::default()
        }
    }

    #[test]
    fn classifies_apple_zune_and_rejects_plain_volume() {
        assert_eq!(classify(&device("STORAGE#Volume#123", "Local Disk")), None);
        let ipod = DeviceDescriptor {
            has_ipod_control: true,
            ..device("USB\\VID_05AC&PID_1290", "iPod")
        };
        assert_eq!(classify(&ipod), Some(MediaDeviceKind::AppleDevice));
        let zune = DeviceDescriptor {
            wpd_device_type: Some(WPD_TYPE_MEDIA_PLAYER),
            ..device("USB\\VID_045E&PID_0710", "Zune HD")
        };
        assert_eq!(classify(&zune), Some(MediaDeviceKind::Zune));
    }

    #[test]
    fn zune_is_recognised_from_hardware_ids_alone() {
        let zune = DeviceDescriptor {
            hardware_ids: vec!["USB\\VID_045E&PID_063E&REV_0100".into()],
            ..device("SWD\\WPDBUSENUM\\{abc}", "Portable device")
        };
        assert_eq!(classify(&zune), Some(MediaDeviceKind::Zune));
    }

    #[test]
    fn only_drives_of_players_are_media_devices() {
        let drive = |name: &str, hardware: &str| DeviceDescriptor {
            is_mass_storage: true,
            hardware_ids: vec![hardware.into()],
            ..device("USBSTOR\\DISK", name)
        };
        let disk = drive("USB DISK 3.0", "USBSTOR\\DiskVendorCo");
        assert_eq!(classify(&disk), None);
        let ipod = drive("Drive", "USBSTOR\\DiskVEN_APPLE&PROD_IPOD");
        assert_eq!(classify(&ipod), Some(MediaDeviceKind::AppleDevice));
        // The word is in the hardware of the drive, not in its name.
        let other = drive("Drive", "USBSTOR\\GALAXY");
        assert_eq!(classify(&other), None);
    }

    #[test]
    fn a_phone_is_known_by_its_type_or_name() {
        let by_type = DeviceDescriptor {
            wpd_device_type: Some(WPD_TYPE_PHONE),
            ..device("USB\\X", "SM-S921B")
        };
        assert_eq!(classify(&by_type), Some(MediaDeviceKind::Phone));
        let by_name = device("USB\\X", "Pixel 9");
        assert_eq!(classify(&by_name), Some(MediaDeviceKind::Phone));
        assert_eq!(classify(&device("USB\\X", "Printer")), None);
        assert_eq!(classify(&device(" ", "iPod")), None);
    }
}
