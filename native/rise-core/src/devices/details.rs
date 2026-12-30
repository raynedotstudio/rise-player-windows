//! What the page of an Apple device shows, put together from what its drive or the device itself says.

use std::path::PathBuf;

use serde::Serialize;

use super::apple::Hardware;
use super::itunes_db::Category;
use super::telemetry::{App, Battery, Storage, Telemetry};
use super::{ipod, portable};

/// The least a part of the bar takes up, in percent, so that it can be seen.
const LEAST_PERCENT: f64 = 0.1;

/// A song, video or photo. It has a path on this computer, or else an id the device knows it by.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Item {
    pub title: String,
    pub subtitle: String,
    pub duration_ms: u64,
    pub path: Option<PathBuf>,
    pub id: Option<String>,
    /// Its file's name, with the extension, for one that has an id.
    pub name: String,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum PartKind {
    Audio,
    Video,
    Photos,
    Apps,
    Books,
    Documents,
    Other,
    Free,
}

/// A part of the storage bar.
#[derive(Debug, Clone, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Part {
    pub kind: PartKind,
    pub bytes: i64,
    pub percent: f64,
}

/// What kind of Apple device it is.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct About {
    /// What it is, such as "iPhone 15 Pro".
    pub model: String,
    /// "iPhone", "iPad" or "iPod"; empty for anything else.
    pub family: &'static str,
    /// An iPhone, iPad or iPod touch, and not an iPod with buttons.
    pub is_ios: bool,
    pub is_pad: bool,
    /// What its software is called; empty for an iPod with buttons.
    pub platform: &'static str,
}

/// How much there is on a device, and how much of that is free, in bytes.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
pub struct Space {
    pub total: i64,
    pub free: i64,
}

/// What the page of a device shows.
#[derive(Debug, Clone, Default, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Details {
    pub name: String,
    pub build: String,
    /// A picture file.
    pub wallpaper: Option<PathBuf>,
    pub music: Vec<Item>,
    pub movies: Vec<Item>,
    pub tv_shows: Vec<Item>,
    pub photos: Vec<Item>,
    /// Those that share files are first, as they are the ones that open.
    pub apps: Vec<App>,
    pub battery: Option<Battery>,
    /// When the device says it more exactly than the system.
    pub space: Option<Space>,
    pub storage: Vec<Part>,
}

/// What the media take up, before it is known how much there is.
#[derive(Debug, Clone, Copy, Default)]
struct Used {
    audio: i64,
    video: i64,
    photos: i64,
    apps: i64,
    books: i64,
    documents: i64,
}

impl About {
    pub fn of(hardware: &Hardware) -> Self {
        let model = model_of(hardware);
        let names = [model, &hardware.device_type].map(str::to_lowercase);
        let is = |what: &str| names.iter().any(|name| name.contains(what));
        let is_pad = is("ipad");
        let is_ios = is_pad || is("iphone") || is("touch");
        let version = hardware.software_version.split('.').next();
        let version: u32 = version.and_then(|v| v.parse().ok()).unwrap_or(0);
        Self {
            model: model.to_owned(),
            family: match () {
                () if names.iter().any(|name| name.starts_with("ipod")) => "iPod",
                () if is_pad => "iPad",
                () if is("iphone") => "iPhone",
                () => "",
            },
            is_ios,
            is_pad,
            platform: match (is_ios, is_pad && version >= 13) {
                (false, _) => "",
                (true, true) => "iPadOS",
                (true, false) => "iOS",
            },
        }
    }
}

/// A device goes by its generation when that names the product ("iPhone 15 Pro"), and by its type
/// otherwise.
fn model_of(hardware: &Hardware) -> &str {
    let (kind, generation) = (&hardware.device_type, &hardware.generation);
    if generation.to_lowercase().starts_with(&kind.to_lowercase()) {
        generation
    } else {
        kind
    }
}

impl Details {
    /// What is known of a device without asking it.
    pub fn of(name: &str, hardware: &Hardware, space: Option<Space>) -> Self {
        let mut names = [name, &hardware.device_type].into_iter();
        let name = names.find(|name| !name.trim().is_empty());
        let mut details = Self {
            name: name.unwrap_or_default().to_owned(),
            ..Self::default()
        };
        details.divide(space, Used::default());
        details
    }

    /// Adds what is on the drive of an iPod.
    #[must_use]
    pub fn with_library(mut self, library: ipod::Library, space: Option<Space>) -> Self {
        if !library.name.trim().is_empty() {
            self.name = library.name;
        }
        for media in library.media {
            let item = Item {
                title: media.title,
                subtitle: media.subtitle,
                duration_ms: media.duration_ms,
                path: Some(media.path),
                ..Item::default()
            };
            self.list(media.category).push(item);
        }
        let photos = library.photos.into_iter().map(|photo| Item {
            title: photo.name,
            path: Some(photo.path),
            ..Item::default()
        });
        self.photos = photos.collect();
        let bytes = |count: u64| i64::try_from(count).unwrap_or(i64::MAX);
        let used = Used {
            audio: bytes(library.audio_bytes),
            video: bytes(library.video_bytes),
            photos: bytes(library.photo_bytes),
            ..Used::default()
        };
        self.divide(space, used);
        self
    }

    /// Adds the files that were found on a device that is no drive.
    #[must_use]
    pub fn with_files(mut self, found: portable::Found) -> Self {
        for media in found.media {
            let item = Item {
                title: media.title,
                subtitle: media.subtitle,
                id: Some(media.id),
                name: media.name,
                ..Item::default()
            };
            self.list(media.category).push(item);
        }
        let photos = found.photos.into_iter().map(|photo| Item {
            title: photo.name.clone(),
            id: Some(photo.id),
            name: photo.name,
            ..Item::default()
        });
        self.photos = photos.collect();
        self
    }

    /// Adds what the device says about itself.
    #[must_use]
    pub fn with_telemetry(mut self, telemetry: Telemetry, space: Option<Space>) -> Self {
        self.apps = telemetry.apps;
        self.apps
            .sort_by_cached_key(|app| (!app.shares_files, app.name.to_lowercase()));
        self.battery = telemetry.battery;
        let disk: Storage = telemetry.storage.unwrap_or_default();
        if disk.total_bytes > 0 && disk.free_bytes >= 0 {
            self.space = Some(Space {
                total: disk.total_bytes,
                free: disk.free_bytes,
            });
        }
        let used = Used {
            audio: disk.audio_bytes,
            video: disk.video_bytes,
            photos: disk.photo_bytes,
            apps: disk.app_bytes,
            books: disk.book_bytes,
            documents: disk.documents_bytes,
        };
        self.divide(self.space.or(space), used);
        self
    }

    fn list(&mut self, category: Category) -> &mut Vec<Item> {
        match category {
            Category::Music => &mut self.music,
            Category::Movie => &mut self.movies,
            Category::TvShow => &mut self.tv_shows,
        }
    }

    /// Divides the bar. What the device says does not always add up, so nothing takes more than what is
    /// left of the space that is used.
    fn divide(&mut self, space: Option<Space>, used: Used) {
        self.storage.clear();
        let Some(Space { total, free }) = space.filter(|space| space.total > 0) else {
            return;
        };
        let free = free.clamp(0, total);
        let mut left = total - free;
        let known = [
            (PartKind::Audio, used.audio),
            (PartKind::Video, used.video),
            (PartKind::Photos, used.photos),
            (PartKind::Apps, used.apps),
            (PartKind::Books, used.books),
            (PartKind::Documents, used.documents),
            (PartKind::Other, i64::MAX),
        ];
        let known = known.into_iter().map(|(kind, bytes)| {
            let bytes = bytes.clamp(0, left);
            left -= bytes;
            (kind, bytes)
        });
        let mut parts: Vec<_> = known.collect();
        parts.push((PartKind::Free, free));
        let parts = parts.into_iter().filter(|(_, bytes)| *bytes > 0);
        #[allow(clippy::cast_precision_loss)] // Only a part of it is shown.
        let percent = |bytes: i64| (bytes as f64 * 100.0 / total as f64).max(LEAST_PERCENT);
        let parts = parts.map(|(kind, bytes)| Part {
            kind,
            bytes,
            percent: percent(bytes),
        });
        self.storage = parts.collect();
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn hardware(device_type: &str, generation: &str, version: &str) -> Hardware {
        Hardware {
            device_type: device_type.to_owned(),
            generation: generation.to_owned(),
            software_version: version.to_owned(),
            ..Hardware::default()
        }
    }

    fn app(name: &str, shares_files: bool) -> App {
        App {
            name: name.to_owned(),
            bundle_id: String::new(),
            version: String::new(),
            shares_files,
        }
    }

    fn space(total: i64, free: i64) -> Option<Space> {
        Some(Space { total, free })
    }

    #[test]
    fn a_device_is_called_after_what_it_is() {
        let of = |kind, generation, version| {
            let it = About::of(&hardware(kind, generation, version));
            (it.model, it.family, it.platform)
        };
        let named = |name: &str, family, platform| (name.to_owned(), family, platform);
        let phone = of("iPhone", "iPhone 15 Pro", "18.1");
        assert_eq!(phone, named("iPhone 15 Pro", "iPhone", "iOS"));
        assert_eq!(
            of("iPad", "4th generation", "13.0"),
            named("iPad", "iPad", "iPadOS")
        );
        assert_eq!(of("iPad", "4th generation", "10.3").2, "iOS");
        let touch = of("iPod touch", "7th generation", "15.1");
        assert_eq!(touch, named("iPod touch", "iPod", "iOS"));
        let classic = of("iPod classic", "6th generation", "1.1");
        assert_eq!(classic, named("iPod classic", "iPod", ""));
        let nameless = Details::of(" ", &hardware("iPod", "", ""), None);
        assert_eq!(nameless.name, "iPod");
    }

    #[test]
    fn the_parts_never_take_more_than_is_used() {
        let telemetry = Telemetry {
            storage: Some(Storage {
                total_bytes: 1000,
                free_bytes: 400,
                audio_bytes: 100,
                app_bytes: 450,
                book_bytes: 200,
                documents_bytes: 5,
                ..Storage::default()
            }),
            ..Telemetry::default()
        };
        let details = Details::of("a", &Hardware::default(), None);
        assert!(details.storage.is_empty());
        let details = details.with_telemetry(telemetry, space(5, 5));
        assert_eq!(details.space, space(1000, 400));
        let parts: Vec<_> = details.storage.iter().map(|p| (p.kind, p.bytes)).collect();
        assert_eq!(
            parts,
            [
                (PartKind::Audio, 100),
                (PartKind::Apps, 450),
                (PartKind::Books, 50),
                (PartKind::Free, 400)
            ]
        );
        assert!((details.storage[0].percent - 10.0).abs() < 1e-9);
    }

    #[test]
    fn apps_that_share_files_are_first() {
        let telemetry = Telemetry {
            apps: vec![
                app("b", false),
                app("VLC", true),
                app("A", false),
                app("doc", true),
            ],
            ..Telemetry::default()
        };
        let details = Details::of("a", &Hardware::default(), space(100, 0));
        let details = details.with_telemetry(telemetry, space(100, 0));
        let names: Vec<_> = details.apps.iter().map(|app| app.name.as_str()).collect();
        assert_eq!(names, ["doc", "VLC", "A", "b"]);
        assert_eq!(details.storage.len(), 1, "all of it is something else");
    }

    #[test]
    fn a_drive_and_a_phone_fill_the_same_lists() {
        let library = ipod::Library {
            name: "Kitchen".to_owned(),
            media: vec![ipod::Media {
                title: "Pilot".to_owned(),
                subtitle: String::new(),
                duration_ms: 5,
                path: "a.mkv".into(),
                category: Category::TvShow,
            }],
            audio_bytes: 10,
            ..ipod::Library::default()
        };
        let player = Details::of("Drive", &Hardware::default(), None);
        let player = player.with_library(library, space(100, 50));
        assert_eq!(player.name, "Kitchen");
        assert_eq!(player.tv_shows[0].path, Some("a.mkv".into()));
        assert_eq!(player.storage.len(), 3);

        let found = portable::Found {
            media: Vec::new(),
            photos: vec![portable::Photo {
                id: "o1".to_owned(),
                name: "a.jpg".to_owned(),
            }],
        };
        let phone = Details::of("P", &Hardware::default(), None).with_files(found);
        assert_eq!(phone.photos[0].id.as_deref(), Some("o1"));
    }
}
