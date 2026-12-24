//! What an iPhone, iPad or iPod touch says to a computer it trusts, through libimobiledevice.
//! Reading its answers is in `rise_core::devices::telemetry`.

pub mod documents;
pub mod firmware;
pub(super) mod library;

use std::collections::BTreeMap;
use std::ffi::CStr;
use std::fs::{self, File};
use std::io::Cursor;
use std::path::{Path, PathBuf};
use std::thread;
use std::time::SystemTime;

use rise_core::devices::telemetry::{self, Answers, Storage, Telemetry};
use rise_core::files;
use rise_core::CoreResult;
use serde::Serialize;

use self::library::{Api, Device, Folder, Session};
use super::write_whole;

/// Where on a device its music and films are.
const MEDIA_FOLDERS: [&str; 3] = ["/iTunes_Control/Music", "/Recordings", "/Podcasts"];
const VIDEO_EXTENSIONS: [&str; 3] = ["mp4", "m4v", "mov"];
/// How many wallpapers are kept: one each for the devices that were connected last.
const WALLPAPERS_KEPT: usize = 4;

/// All that is shown about a device.
#[derive(Debug, Default, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Reading {
    #[serde(flatten)]
    pub telemetry: Telemetry,
    /// The build of its software, such as `24D60`.
    pub build: String,
    /// A picture file.
    pub wallpaper: Option<PathBuf>,
}

/// Reads a device, or the first there is when this one is not known. A wallpaper is kept in the
/// folder `wallpapers`. All is empty for a device that does not answer.
pub fn read(libraries: &Path, udid: &str, wallpapers: &Path) -> Reading {
    let Some(api) = Api::load(libraries) else {
        return Reading::default();
    };
    try_read(api, udid, wallpapers).unwrap_or_default()
}

fn try_read(api: &'static Api, udid: &str, wallpapers: &Path) -> Option<Reading> {
    let device = api.device(udid)?;
    // The owner may have to say first that the computer is to be trusted.
    let session = device
        .session()
        .or_else(|| device.pair().then(|| device.session())?)?;
    let mut answers = Answers {
        metrics: metrics(&session),
        disk_usage: disk_usage(&session),
        battery: session.domain(c"com.apple.mobile.battery"),
        ..Answers::default()
    };
    let version = session.text(c"ProductVersion").unwrap_or_default();
    let major = version.split('.').next().and_then(|v| v.parse().ok());
    let build = session.text(c"BuildVersion").unwrap_or_default();
    drop(session);

    let has_metrics = answers.metrics.is_some();
    // Each has a connection of its own.
    let (media, wallpaper) = thread::scope(|scope| {
        let media = scope.spawn(|| {
            // Only an estimate leaves these to be measured.
            let device = (!has_metrics).then(|| api.device(udid))??;
            Some(measure(&device.media()?))
        });
        let wallpaper = scope.spawn(|| wallpaper(&api.device(udid)?, major));
        answers.apps = device.apps();
        (
            media.join().ok().flatten().unwrap_or_default(),
            wallpaper.join().ok().flatten(),
        )
    });
    (answers.media_audio_bytes, answers.media_video_bytes) = media;
    Some(Reading {
        telemetry: telemetry::read(&answers),
        build,
        wallpaper: wallpaper.and_then(|png| keep_wallpaper(wallpapers, &png).ok()),
    })
}

/// Only how a device's storage is used, which is quicker than [`read`].
pub fn storage(libraries: &Path, udid: &str) -> Option<Storage> {
    let device = Api::load(libraries)?.device(udid)?;
    let session = device.session()?;
    let metrics = metrics(&session);
    let disk_usage = metrics.is_none().then(|| disk_usage(&session)).flatten();
    telemetry::read(&Answers {
        metrics,
        disk_usage,
        ..Answers::default()
    })
    .storage
}

/// Gives a device another name.
pub fn rename(libraries: &Path, udid: &str, name: &str) -> bool {
    let name = name.trim();
    let device = Api::load(libraries).and_then(|api| api.device(udid));
    let session = device.as_ref().and_then(Device::session);
    !name.is_empty() && session.is_some_and(|session| session.set_text(c"DeviceName", name))
}

/// Keeps the icons of apps in a folder. Gives those there are, by the app's identifier.
pub fn icons(
    libraries: &Path,
    udid: &str,
    apps: &[String],
    folder: &Path,
) -> CoreResult<BTreeMap<String, PathBuf>> {
    let mut icons = BTreeMap::new();
    let mut missing = Vec::new();
    for app in apps {
        let Some(name) = files::safe_file_name(app) else {
            continue;
        };
        let path = folder.join(format!("{name}.png"));
        if path.is_file() {
            icons.insert(app.clone(), path);
        } else {
            missing.push((app, path));
        }
    }
    if missing.is_empty() {
        return Ok(icons);
    }
    let device = Api::load(libraries).and_then(|api| api.device(udid));
    if let Some(screen) = device.as_ref().and_then(Device::home_screen) {
        for (app, path) in missing {
            if let Some(png) = screen.icon(app) {
                write_whole(&path, &png)?;
                icons.insert(app.clone(), path);
            }
        }
    }
    Ok(icons)
}

/// The `AssetMetrics` message, which the service iTunes syncs through sends to who connects. It is
/// only listened to, so nothing changes on the device.
fn metrics(session: &Session<'_>) -> Option<String> {
    const MOST_MESSAGES: usize = 8;
    let service = session.connect(c"com.apple.atc")?;
    let messages = std::iter::from_fn(|| service.message()).take(MOST_MESSAGES);
    let mut metrics = messages.filter(|(command, _)| command.as_deref() == Some("AssetMetrics"));
    metrics.next().map(|(_, message)| message)
}

/// The device's own estimate. One of the two has the sizes of photos and media too, but a device
/// without it can answer with an empty list.
fn disk_usage(session: &Session<'_>) -> Option<String> {
    const DETAILED: &CStr = c"com.apple.disk_usage.factory";
    let detailed = session.domain(DETAILED).filter(|l| l.contains("<key>"));
    detailed.or_else(|| session.domain(c"com.apple.disk_usage"))
}

/// The bytes of sound and of video in the media folders.
fn measure(files: &Folder) -> (i64, i64) {
    let mut sizes = (0, 0);
    let mut folders: Vec<String> = MEDIA_FOLDERS.map(str::to_owned).into();
    while let Some(folder) = folders.pop() {
        for name in files.names(&folder).unwrap_or_default() {
            let path = format!("{folder}/{name}");
            let Some(file) = documents::about(files, &path) else {
                continue;
            };
            let extension = name.rsplit_once('.').map_or("", |(_, extension)| extension);
            let is_video = VIDEO_EXTENSIONS
                .iter()
                .any(|video| extension.eq_ignore_ascii_case(video));
            if file.is_folder {
                folders.push(path);
            } else if is_video {
                sizes.1 += file.size;
            } else {
                sizes.0 += file.size;
            }
        }
    }
    sizes
}

/// The device's own wallpaper, as a PNG.
fn wallpaper(device: &Device, version: Option<u32>) -> Option<Vec<u8>> {
    // From iOS 16 on, the home screen does not say.
    if version.is_some_and(|version| version < 16) {
        device.home_screen()?.wallpaper()
    } else {
        without_clock(&device.session()?.lock_screen()?)
    }
}

/// Crops a picture of the lock screen to the part between the clock and the bar at the bottom.
fn without_clock(png: &[u8]) -> Option<Vec<u8>> {
    const TOP_PERCENT: usize = 28;
    const BOTTOM_PERCENT: usize = 96;
    let mut decoder = png::Decoder::new(Cursor::new(png));
    // Rows of whole bytes, whatever the picture has.
    decoder.set_transformations(png::Transformations::EXPAND | png::Transformations::STRIP_16);
    let mut reader = decoder.read_info().ok()?;
    let mut pixels = vec![0; reader.output_buffer_size()?];
    let picture = reader.next_frame(&mut pixels).ok()?;
    let height = picture.height as usize;
    let (top, bottom) = (height * TOP_PERCENT / 100, height * BOTTOM_PERCENT / 100);
    let rows = pixels.get(top * picture.line_size..bottom * picture.line_size)?;
    if rows.is_empty() {
        return None;
    }
    let mut cropped = Vec::new();
    let mut encoder = png::Encoder::new(&mut cropped, picture.width, (bottom - top) as u32);
    encoder.set_color(picture.color_type);
    encoder.set_depth(picture.bit_depth);
    let mut writer = encoder.write_header().ok()?;
    writer.write_image_data(rows).ok()?;
    writer.finish().ok()?;
    Some(cropped)
}

/// Keeps a wallpaper, named by what is in it: one that was changed gets another file. Drops those
/// not used lately.
fn keep_wallpaper(folder: &Path, png: &[u8]) -> CoreResult<PathBuf> {
    let path = folder.join(format!("{}.png", files::name_for_bytes(png)));
    let is_kept = File::options()
        .append(true)
        .open(&path)
        .and_then(|file| file.set_modified(SystemTime::now()));
    if is_kept.is_err() {
        write_whole(&path, png)?;
    }
    let mut others: Vec<_> = fs::read_dir(folder)
        .into_iter()
        .flatten()
        .filter_map(|entry| {
            let entry = entry.ok()?;
            let other = entry.path();
            let is_other = other != path && other.extension().is_some_and(|e| e == "png");
            is_other.then_some((entry.metadata().ok()?.modified().ok()?, other))
        })
        .collect();
    others.sort();
    let extra = others.len().saturating_sub(WALLPAPERS_KEPT - 1);
    for (_, old) in &others[..extra] {
        // One that is still shown cannot be deleted; the next time does.
        let _ = fs::remove_file(old);
    }
    Ok(path)
}

#[cfg(test)]
mod tests {
    use std::time::Duration;

    use super::*;

    fn folder(name: &str) -> PathBuf {
        let folder = std::env::temp_dir().join(format!("rise-{name}-{}", std::process::id()));
        let _ = fs::remove_dir_all(&folder);
        folder
    }

    /// A picture whose rows are filled with their number.
    fn picture(height: u8, colour: png::ColorType, bytes: usize) -> Vec<u8> {
        let mut png = Vec::new();
        let mut encoder = png::Encoder::new(&mut png, 2, height.into());
        encoder.set_color(colour);
        let rows: Vec<u8> = (0..height).flat_map(|row| vec![row; 2 * bytes]).collect();
        let mut writer = encoder.write_header().expect("header");
        writer.write_image_data(&rows).expect("rows");
        writer.finish().expect("end");
        png
    }

    #[test]
    fn the_clock_is_cropped_away() {
        for (colour, bytes) in [(png::ColorType::Rgb, 3), (png::ColorType::Rgba, 4)] {
            let cropped = without_clock(&picture(100, colour, bytes)).expect("cropped");
            let decoder = png::Decoder::new(Cursor::new(&cropped));
            let mut reader = decoder.read_info().expect("header");
            let mut pixels = vec![0; reader.output_buffer_size().expect("size")];
            let info = reader.next_frame(&mut pixels).expect("rows");
            assert_eq!((info.width, info.height, info.color_type), (2, 68, colour));
            assert_eq!((pixels[0], pixels[pixels.len() - 1]), (28, 95));
        }
        assert_eq!(without_clock(&picture(1, png::ColorType::Rgb, 3)), None);
        assert_eq!(without_clock(b"no picture"), None);
    }

    #[test]
    fn the_last_wallpapers_are_kept() {
        let folder = folder("wallpapers");
        let mut kept: Vec<PathBuf> = Vec::new();
        for number in 0..6_u8 {
            let path = keep_wallpaper(&folder, &[number]).expect("keep");
            assert_eq!(fs::read(&path).expect("read"), [number]);
            // The first is used again and again.
            if number > 0 {
                assert_eq!(keep_wallpaper(&folder, &[0]).expect("keep"), kept[0]);
            }
            kept.push(path);
            thread::sleep(Duration::from_millis(20));
        }
        let left: Vec<bool> = kept.iter().map(|path| path.exists()).collect();
        assert_eq!(left, [true, false, false, true, true, true]);
        fs::remove_dir_all(&folder).expect("remove");
    }

    #[test]
    fn media_is_measured_by_kind() {
        let root = folder("measured");
        let music = root.join("iTunes_Control").join("Music").join("F00");
        fs::create_dir_all(&music).expect("folder");
        fs::create_dir_all(root.join("Recordings")).expect("folder");
        for (path, size) in [
            (music.join("a.mp3"), 5),
            (music.join("b.MP4"), 7),
            (root.join("Recordings").join("c"), 11),
            (root.join("not media.mp3"), 13),
        ] {
            fs::write(path, vec![0; size]).expect("write");
        }
        assert_eq!(measure(&library::pretend::folder(&root)), (16, 7));
        fs::remove_dir_all(&root).expect("remove");
    }

    #[test]
    fn icons_that_are_kept_need_no_device() {
        let folder = folder("app-icons");
        fs::create_dir_all(&folder).expect("folder");
        fs::write(folder.join("com.a.png"), b"icon").expect("write");
        let apps = ["com.a", "com.b"].map(str::to_owned);
        let icons = icons(Path::new("nowhere"), "", &apps, &folder).expect("icons");
        assert_eq!(icons.len(), 1);
        assert_eq!(icons["com.a"], folder.join("com.a.png"));
        fs::remove_dir_all(&folder).expect("remove");
    }

    #[test]
    fn nothing_is_known_without_the_libraries() {
        let nowhere = Path::new("nowhere");
        assert!(storage(nowhere, "").is_none() && !rename(nowhere, "", "Name"));
        let reading = read(nowhere, "", nowhere);
        assert!(reading.telemetry.storage.is_none() && reading.wallpaper.is_none());
    }
}
