//! What an iPhone, iPad or iPod touch says about its storage, battery and apps. The shell has the
//! connection to the device; what it answers, as property lists, is read here.

use serde::{Deserialize, Serialize};

use super::plist::{self, Element, Values};
use crate::text::is_blank;

/// The kinds of media that are video. All others count as audio.
const VIDEO_KINDS: [&str; 6] = [
    "Movie",
    "TVEpisode",
    "MusicVideo",
    "VideoPodcast",
    "HomeVideo",
    "ITunesUVideo",
];

/// The answers of a device. Any of them can be missing.
#[derive(Debug, Default, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct Answers {
    /// The `AssetMetrics` message of the service iTunes syncs through.
    pub metrics: Option<String>,
    /// The device's own estimate, for one that does not send the message.
    pub disk_usage: Option<String>,
    pub battery: Option<String>,
    pub apps: Option<String>,
    /// How much is in the media folders, measured when there is only an estimate.
    pub media_audio_bytes: i64,
    pub media_video_bytes: i64,
}

#[derive(Debug, Default, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Telemetry {
    pub storage: Option<Storage>,
    pub battery: Option<Battery>,
    pub apps: Vec<App>,
}

/// How a device's storage is used, measured the way iTunes and Finder measure it.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Storage {
    pub total_bytes: i64,
    pub free_bytes: i64,
    pub audio_bytes: i64,
    pub video_bytes: i64,
    pub photo_bytes: i64,
    pub app_bytes: i64,
    pub documents_bytes: i64,
    pub book_bytes: i64,
    /// What no category accounts for: the system, logs and caches.
    pub other_bytes: i64,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Battery {
    pub level_percent: i32,
    pub is_charging: bool,
    pub external_connected: bool,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct App {
    pub name: String,
    pub bundle_id: String,
    pub version: String,
    /// Whether it shares its documents with computers.
    pub shares_files: bool,
}

/// How much room the apps take: themselves, and what they keep.
#[derive(Default)]
struct AppSizes {
    apps: i64,
    documents: i64,
}

fn text(answer: Option<&String>) -> &str {
    answer.map_or("", String::as_str)
}

/// Reads what a device answered.
pub fn read(answers: &Answers) -> Telemetry {
    let (apps, sizes) = read_apps(text(answers.apps.as_ref()));
    let storage = read_metrics(text(answers.metrics.as_ref())).or_else(|| {
        let report = read_disk_usage(&plist::values(text(answers.disk_usage.as_ref())))?;
        Some(report.completed(&sizes, answers.media_audio_bytes, answers.media_video_bytes))
    });
    Telemetry {
        storage,
        battery: read_battery(&plist::values(text(answers.battery.as_ref()))),
        apps,
    }
}

impl Storage {
    fn categories(&self) -> i64 {
        [
            self.audio_bytes,
            self.video_bytes,
            self.photo_bytes,
            self.app_bytes,
            self.documents_bytes,
            self.book_bytes,
        ]
        .into_iter()
        .fold(0, i64::saturating_add)
    }

    /// Whatever is in use that no category has.
    fn unaccounted(&self) -> i64 {
        let used = self.total_bytes.saturating_sub(self.free_bytes).max(0);
        used.saturating_sub(self.categories()).max(0)
    }

    /// Fills in what the device's own estimate leaves out, from its apps and media folders.
    fn completed(mut self, sizes: &AppSizes, audio: i64, video: i64) -> Self {
        for (category, measured) in [
            (&mut self.audio_bytes, audio),
            (&mut self.video_bytes, video),
            (&mut self.app_bytes, sizes.apps),
        ] {
            if measured > 0 {
                *category = measured;
            }
        }
        self.documents_bytes = sizes.documents.min(self.unaccounted());
        self.other_bytes = self.unaccounted();
        self
    }
}

/// Each category is its size less what the device can do without, such as photos that are in iCloud
/// and streamed music. All of that counts as free.
fn read_metrics(xml: &str) -> Option<Storage> {
    let list = Element::parse(xml)?;
    let metrics = list.child("dict")?.entry("Params")?;
    let total_bytes = metrics.size("_PhysicalSize");
    if total_bytes == 0 {
        return None;
    }
    let free = metrics.size("_FreeSize");
    let free = free.saturating_add(metrics.size("_PurgeableSize"));
    let of = |category: &str| metrics.entry(category).map_or(0, retained);
    let mut storage = Storage {
        total_bytes,
        free_bytes: free.min(total_bytes),
        audio_bytes: of("Ringtone"),
        photo_bytes: of("Photo"),
        app_bytes: of("Application"),
        documents_bytes: of("UserData"),
        book_bytes: of("Book"),
        ..Storage::default()
    };
    for (kind, value) in metrics
        .entry("Media")
        .iter()
        .flat_map(|media| media.entries())
    {
        let is_video = VIDEO_KINDS.iter().any(|v| kind.eq_ignore_ascii_case(v));
        let category = if is_video {
            &mut storage.video_bytes
        } else {
            &mut storage.audio_bytes
        };
        *category = category.saturating_add(retained(value));
    }
    storage.other_bytes = storage.unaccounted();
    Some(storage)
}

/// A category is measured itself, or split into kinds that are added up.
fn retained(category: &Element) -> i64 {
    if category.entry("_PhysicalSize").is_some() {
        let kept = category.size("_PhysicalSize") - category.size("_PurgeableSize");
        return kept.max(0);
    }
    let kinds = category.entries().map(|(_, kind)| retained(kind));
    kinds.fold(0, i64::saturating_add)
}

fn read_disk_usage(report: &Values) -> Option<Storage> {
    let first = |keys: &[&str]| {
        let mut sizes = keys.iter().map(|key| report.size(key));
        sizes.find(|size| *size > 0).unwrap_or(0)
    };
    let (data, system) = (
        report.size("TotalDataCapacity"),
        report.size("TotalSystemCapacity"),
    );
    let total_bytes = if data > 0 && system > 0 {
        data.saturating_add(system)
    } else {
        first(&["TotalDiskCapacity", "TotalDataCapacity"])
    };
    if total_bytes == 0 {
        return None;
    }
    // Nothing here says what the device can do without, so what a restore would leave is free.
    let free = first(&[
        "AmountRestoreAvailable",
        "AmountDataAvailable",
        "TotalDataAvailable",
    ]);
    let video_bytes = report.size("VideoUsage");
    let audio_bytes = match report.size("AudioUsage") {
        0 if video_bytes == 0 => report.size("MediaUsage"),
        audio => audio,
    };
    Some(Storage {
        total_bytes,
        free_bytes: free.min(total_bytes),
        audio_bytes,
        video_bytes,
        photo_bytes: report.size("PhotoUsage"),
        app_bytes: report.size("MobileApplicationUsage"),
        ..Storage::default()
    })
}

fn read_battery(answer: &Values) -> Option<Battery> {
    let level: i32 = answer.text("BatteryCurrentCapacity").parse().ok()?;
    Some(Battery {
        level_percent: level.clamp(0, 100),
        is_charging: answer.is_true("BatteryIsCharging"),
        external_connected: answer.is_true("ExternalConnected"),
    })
}

fn read_apps(xml: &str) -> (Vec<App>, AppSizes) {
    let list = Element::parse(xml);
    let array = list.as_ref().and_then(|list| list.child("array"));
    let mut apps = Vec::new();
    let mut sizes = AppSizes::default();
    for about in array.iter().flat_map(|array| array.elements("dict")) {
        let about = about.values();
        sizes.apps = sizes.apps.saturating_add(about.size("StaticDiskUsage"));
        let kept = about.size("DynamicDiskUsage");
        sizes.documents = sizes.documents.saturating_add(kept);
        let first = |keys: &[&str]| {
            let mut values = keys.iter().map(|key| about.text(key));
            let filled = values.find(|value| !is_blank(value));
            filled.unwrap_or_default().to_owned()
        };
        let bundle_id = about.text("CFBundleIdentifier").to_owned();
        let name = first(&["CFBundleDisplayName", "CFBundleName", "CFBundleIdentifier"]);
        if !name.is_empty() {
            apps.push(App {
                name,
                bundle_id,
                version: first(&["CFBundleShortVersionString", "CFBundleVersion"]),
                shares_files: about.is_true("UIFileSharingEnabled"),
            });
        }
    }
    (apps, sizes)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn dict(values: &[(&str, i64)]) -> String {
        let values = values
            .iter()
            .map(|(k, v)| format!("<key>{k}</key><integer>{v}</integer>"));
        format!("<dict>{}</dict>", values.collect::<String>())
    }

    #[test]
    fn storage_leaves_out_what_the_device_can_do_without() {
        let media = format!(
            "<dict><key>Music</key>{}<key>Movie</key>{}</dict>",
            dict(&[("_PhysicalSize", 100), ("_PurgeableSize", 40)]),
            dict(&[("_PhysicalSize", 50)])
        );
        let photo = format!(
            "<dict><key>CameraRoll</key>{}</dict>",
            dict(&[("_PhysicalSize", 30), ("_PurgeableSize", 10)])
        );
        let metrics = format!(
            "<plist><dict><key>Command</key><string>AssetMetrics</string><key>Params</key><dict>\
             <key>_PhysicalSize</key><integer>1000</integer><key>_FreeSize</key><integer>300</integer>\
             <key>_PurgeableSize</key><integer>100</integer><key>Media</key>{media}\
             <key>Photo</key>{photo}</dict></dict></plist>"
        );
        let telemetry = read(&Answers {
            metrics: Some(metrics),
            ..Answers::default()
        });
        let expected = Storage {
            total_bytes: 1000,
            free_bytes: 400,
            audio_bytes: 60,
            video_bytes: 50,
            photo_bytes: 20,
            other_bytes: 470,
            ..Storage::default()
        };
        assert_eq!(telemetry.storage, Some(expected));
        assert_eq!(telemetry.battery, None);
    }

    #[test]
    fn an_estimate_is_completed_by_what_was_measured() {
        let usage = dict(&[
            ("TotalDataCapacity", 900),
            ("TotalSystemCapacity", 100),
            ("AmountDataAvailable", 400),
            ("PhotoUsage", 100),
        ]);
        let apps = "<plist><array><dict><key>CFBundleIdentifier</key><string>com.a</string>\
             <key>CFBundleName</key><string>A</string><key>CFBundleVersion</key><string>2</string>\
             <key>StaticDiskUsage</key><integer>200</integer><key>DynamicDiskUsage</key><integer>900</integer>\
             <key>UIFileSharingEnabled</key><true/></dict></array></plist>";
        let battery = "<plist><dict><key>BatteryCurrentCapacity</key><integer>81</integer>\
             <key>BatteryIsCharging</key><true/></dict></plist>";
        let telemetry = read(&Answers {
            disk_usage: Some(format!("<plist>{usage}</plist>")),
            battery: Some(battery.into()),
            apps: Some(apps.into()),
            media_audio_bytes: 50,
            ..Answers::default()
        });
        let storage = telemetry.storage.expect("storage");
        assert_eq!((storage.total_bytes, storage.free_bytes), (1000, 400));
        assert_eq!((storage.audio_bytes, storage.app_bytes), (50, 200));
        assert_eq!((storage.documents_bytes, storage.other_bytes), (250, 0));
        let battery = telemetry.battery.expect("battery");
        assert_eq!((battery.level_percent, battery.is_charging), (81, true));
        assert!(!battery.external_connected);
        let app = &telemetry.apps[0];
        assert_eq!((app.name.as_str(), app.version.as_str()), ("A", "2"));
        assert!(app.shares_files);
    }

    #[test]
    fn a_device_that_says_nothing_has_nothing() {
        let telemetry = read(&Answers::default());
        assert!(telemetry.storage.is_none() && telemetry.apps.is_empty());
    }
}
