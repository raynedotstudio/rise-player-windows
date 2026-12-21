#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub enum MediaDeviceKind {
    MediaPlayer = 0,
    AppleDevice = 1,
    Zune = 2,
    Phone = 3,
    Camera = 4,
    AudioRecorder = 5,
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
    "ipod", "iphone", "ipad", "vid_05ac", "ven_apple", "prod_ipod",
];

const MEDIA_PLAYER_KEYWORDS: [&str; 14] = [
    "ipod", "zune", "walkman", "sansa", "cowon", "fiio",
    "hidizs", "shanling", "astell", "hiby", "iriver", "archos",
    "mp3 player", "media player",
];

const PHONE_KEYWORDS: [&str; 12] = [
    "iphone", "ipad", "phone", "galaxy", "pixel", "xperia",
    "oneplus", "xiaomi", "redmi", "poco", "fairphone", "surface duo",
];

fn contains_any_ascii_lower(haystack_lower: &str, markers: &[&str]) -> bool {
    markers.iter().any(|m| haystack_lower.contains(m))
}

pub fn classify_media_device(
    id: &str,
    name: &str,
    manufacturer: &str,
    model: &str,
    hardware_ids: &[&str],
    compatible_ids: &[&str],
    wpd_device_type: Option<u32>,
    is_mass_storage: bool,
    has_ipod_control: bool,
) -> Option<MediaDeviceKind> {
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

    #[test]
    fn classifies_apple_zune_and_rejects_plain_volume() {
        assert_eq!(
            classify_media_device("STORAGE#Volume#123", "Local Disk", "", "", &[], &[], None, false, false),
            None
        );
        assert_eq!(
            classify_media_device("USB\\VID_05AC&PID_1290", "iPod", "Apple", "iPod", &[], &[], None, false, true),
            Some(MediaDeviceKind::AppleDevice)
        );
        assert_eq!(
            classify_media_device("USB\\VID_045E&PID_0710", "Zune HD", "Microsoft", "Zune", &[], &[], Some(WPD_TYPE_MEDIA_PLAYER), false, false),
            Some(MediaDeviceKind::Zune)
        );
    }
}
