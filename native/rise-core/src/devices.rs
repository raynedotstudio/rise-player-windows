//! Recognising portable media devices (iPods, Zunes, phones, DAPs) from what the platform's
//! device enumeration reports about them.

use serde::{Deserialize, Serialize};

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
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

fn contains_any_ascii_lower(haystack_lower: &str, markers: &[&str]) -> bool {
    markers.iter().any(|m| haystack_lower.contains(m))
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

/// Classifies a device, or returns `None` for things that are not media devices (plain drives).
pub fn classify_media_device(device: &DeviceDescriptor) -> Option<MediaDeviceKind> {
    let DeviceDescriptor {
        id,
        name,
        manufacturer,
        model,
        hardware_ids,
        compatible_ids,
        wpd_device_type,
        is_mass_storage,
        has_ipod_control,
    } = device;
    let (wpd_device_type, is_mass_storage, has_ipod_control) =
        (*wpd_device_type, *is_mass_storage, *has_ipod_control);
    if id.trim().is_empty() {
        return None;
    }

    let id_lower = id.to_ascii_lowercase();
    let is_storage_volume = id_lower.contains("storage#volume#");
    let is_usb_stor = is_mass_storage || id_lower.contains("usbstor");
    if !has_ipod_control && is_storage_volume && !is_usb_stor {
        return None;
    }

    let combined = format!(
        "{} {} {} {} {} {}",
        id,
        name,
        manufacturer,
        model,
        hardware_ids.join(" "),
        compatible_ids.join(" ")
    )
    .to_ascii_lowercase();

    let is_media = has_ipod_control
        || matches!(
            wpd_device_type,
            Some(WPD_TYPE_MEDIA_PLAYER | WPD_TYPE_PHONE | WPD_TYPE_VIDEO | WPD_TYPE_AUDIO_RECORDER)
        )
        || contains_any_ascii_lower(&combined, &ZUNE_MARKERS)
        || contains_any_ascii_lower(&combined, &APPLE_MARKERS)
        || contains_any_ascii_lower(&combined, &MEDIA_PLAYER_KEYWORDS)
        || contains_any_ascii_lower(&combined, &PHONE_KEYWORDS);

    if !is_media {
        return None;
    }

    if has_ipod_control || contains_any_ascii_lower(&combined, &APPLE_MARKERS) {
        return Some(MediaDeviceKind::AppleDevice);
    }
    if contains_any_ascii_lower(&combined, &ZUNE_MARKERS) || combined.contains("zune") {
        return Some(MediaDeviceKind::Zune);
    }
    match wpd_device_type {
        Some(WPD_TYPE_PHONE) => Some(MediaDeviceKind::Phone),
        Some(WPD_TYPE_CAMERA) => Some(MediaDeviceKind::Camera),
        Some(WPD_TYPE_AUDIO_RECORDER) => Some(MediaDeviceKind::AudioRecorder),
        _ if contains_any_ascii_lower(&combined, &PHONE_KEYWORDS) => Some(MediaDeviceKind::Phone),
        _ => Some(MediaDeviceKind::MediaPlayer),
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
        assert_eq!(
            classify_media_device(&device("STORAGE#Volume#123", "Local Disk")),
            None
        );
        let ipod = DeviceDescriptor {
            has_ipod_control: true,
            ..device("USB\\VID_05AC&PID_1290", "iPod")
        };
        assert_eq!(
            classify_media_device(&ipod),
            Some(MediaDeviceKind::AppleDevice)
        );
        let zune = DeviceDescriptor {
            wpd_device_type: Some(WPD_TYPE_MEDIA_PLAYER),
            ..device("USB\\VID_045E&PID_0710", "Zune HD")
        };
        assert_eq!(classify_media_device(&zune), Some(MediaDeviceKind::Zune));
    }

    #[test]
    fn zune_is_recognised_from_hardware_ids_alone() {
        let zune = DeviceDescriptor {
            hardware_ids: vec!["USB\\VID_045E&PID_063E&REV_0100".into()],
            ..device("SWD\\WPDBUSENUM\\{abc}", "Portable device")
        };
        assert_eq!(classify_media_device(&zune), Some(MediaDeviceKind::Zune));
    }
}
