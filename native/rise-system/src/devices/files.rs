//! The media on a device that is no drive. Windows gives any such device's files. Elsewhere, and
//! when Windows has none, an iPhone or iPad is asked itself.

use std::fs::{self, File};
use std::io::Write;
use std::path::{Path, PathBuf};
use std::time::{Duration, Instant};

use rise_core::devices::portable::{find, Found, Item};
use rise_core::files::safe_file_name;
use rise_core::text::encode_base64;
use rise_core::{CoreError, CoreResult};
use serde::Deserialize;

use super::apple::library::{Api, Device, Folder, Mode};
use super::sys;
use crate::refused;

/// How long to look for media, as a phone can have thousands of files.
const LIMIT: Duration = Duration::from_millis(1500);
/// Larger ones are no pictures to show many of.
const LARGEST_PICTURE: usize = 32 << 20;
const PIECE: usize = 256 * 1024;

/// The files of a device.
pub(crate) trait Files {
    /// The folder with all others in it.
    fn root(&self) -> &str;

    fn list(&self, folder: &str, goes_on: &dyn Fn() -> bool) -> Vec<Item>;

    /// Reads a file in pieces, or a small picture of it when there is one. False when that fails.
    fn read(&self, id: &str, is_small: bool, take: &mut dyn FnMut(&[u8]) -> bool) -> bool;
}

/// Which device.
#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Place {
    /// What the system knows it by.
    pub id: String,
    /// What an Apple device calls itself, and the folder with libimobiledevice in it.
    #[serde(default)]
    pub udid: String,
    #[serde(default)]
    pub libraries: PathBuf,
}

impl Place {
    fn own(&self) -> Option<Box<dyn Files>> {
        let device = Api::load(&self.libraries)?.device(&self.udid)?;
        let folder = device.media()?;
        Some(Box::new(Own {
            folder,
            _device: Some(device),
        }))
    }

    /// The files that an id of this kind is of.
    fn files_of(&self, id: &str) -> Option<Box<dyn Files>> {
        if id.starts_with('/') {
            self.own()
        } else {
            sys::files(&self.id)
        }
    }
}

/// The songs, videos and photos that are found in a short time.
pub fn media(place: &Place) -> Found {
    let until = Instant::now() + LIMIT;
    let goes_on = || Instant::now() < until;
    let look = |files: Box<dyn Files>| {
        find(files.root(), &goes_on, &|folder| {
            files.list(folder, &goes_on)
        })
    };
    let found = sys::files(&place.id).map(look).unwrap_or_default();
    if found == Found::default() && goes_on() {
        return place.own().map(look).unwrap_or_default();
    }
    found
}

/// A picture of a file, in base64: a small one that the device has, or else the file itself.
pub fn picture(place: &Place, id: &str) -> Option<String> {
    let files = place.files_of(id)?;
    let mut data = Vec::new();
    let mut take = |piece: &[u8]| {
        data.extend(piece);
        data.len() <= LARGEST_PICTURE
    };
    let is_read = files.read(id, true, &mut take);
    (is_read && !data.is_empty()).then(|| encode_base64(&data))
}

/// Copies a file into a folder of this computer, for another program to open.
pub fn copy(place: &Place, id: &str, name: &str, folder: &Path) -> CoreResult<PathBuf> {
    let failed = || refused(format!("Could not read {name}."));
    let files = place.files_of(id).ok_or_else(failed)?;
    copy_from(files.as_ref(), id, name, folder)
}

fn copy_from(files: &dyn Files, id: &str, name: &str, folder: &Path) -> CoreResult<PathBuf> {
    let failed = || refused(format!("Could not read {name}."));
    let target = folder.join(safe_file_name(name).ok_or_else(failed)?);
    fs::create_dir_all(folder).map_err(|error| CoreError::io(folder, error))?;
    // Written aside, so that a copy that is cut short does not pass for a whole file.
    let mut aside = target.clone().into_os_string();
    aside.push(".part");
    let mut file = File::create(&aside).map_err(|error| CoreError::io(&aside, error))?;
    let mut error = None;
    let is_read = files.read(id, false, &mut |piece| {
        error = file.write_all(piece).err();
        error.is_none()
    });
    drop(file);
    let done = match error {
        Some(error) => Err(CoreError::io(&target, error)),
        None if !is_read => Err(failed()),
        None => fs::rename(&aside, &target).map_err(|error| CoreError::io(&target, error)),
    };
    if done.is_err() {
        // What is left of it is of no use, and gone with the temporary files at the latest.
        let _ = fs::remove_file(&aside);
    }
    done.map(|()| target)
}

/// An iPhone's or iPad's own way to its photos.
struct Own {
    folder: Folder,
    _device: Option<Device>,
}

impl Files for Own {
    // The rest is what apps keep for themselves.
    fn root(&self) -> &str {
        "/DCIM"
    }

    fn list(&self, folder: &str, goes_on: &dyn Fn() -> bool) -> Vec<Item> {
        let names = self.folder.names(folder).unwrap_or_default();
        let names = names.into_iter().take_while(|_| goes_on());
        names
            .filter_map(|name| {
                let id = format!("{folder}/{name}");
                let about = self.folder.about(&id)?;
                let is_folder = about.iter().any(|(n, v)| n == "st_ifmt" && v == "S_IFDIR");
                Some(Item {
                    id,
                    name,
                    is_folder,
                })
            })
            .collect()
    }

    fn read(&self, id: &str, _is_small: bool, take: &mut dyn FnMut(&[u8]) -> bool) -> bool {
        let Some(file) = self.folder.open(id, Mode::Read) else {
            return false;
        };
        let mut piece = vec![0; PIECE];
        loop {
            match file.read(&mut piece) {
                Some(0) => return true,
                Some(count) if take(&piece[..count]) => {}
                _ => return false,
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn an_iphone_gives_its_photos() {
        let top = std::env::temp_dir().join(format!("rise-photos-{}", std::process::id()));
        fs::create_dir_all(top.join("DCIM/100APPLE")).expect("folders");
        fs::write(top.join("DCIM/100APPLE/IMG_1.HEIC"), b"photo").expect("write");
        fs::write(top.join("DCIM/100APPLE/IMG_2.MOV"), b"film").expect("write");
        let files = Own {
            folder: super::super::apple::library::pretend::folder(&top),
            _device: None,
        };
        let found = find(files.root(), &|| true, &|folder| {
            files.list(folder, &|| true)
        });
        assert_eq!(found.photos[0].id, "/DCIM/100APPLE/IMG_1.HEIC");
        assert_eq!(found.media[0].title, "IMG_2");
        let target = top.join("copies");
        let id = &found.photos[0].id;
        let copied = copy_from(&files, id, "IMG_1.HEIC", &target).expect("copied");
        assert_eq!(fs::read(copied).expect("read"), b"photo");
        assert!(copy_from(&files, "/DCIM/none", "none.jpg", &target).is_err());
        assert_eq!(fs::read_dir(&target).expect("folder").count(), 1);
        fs::remove_dir_all(&top).expect("removed");
    }

    #[test]
    fn a_device_that_is_gone_has_nothing() {
        let place = Place {
            id: "gone".to_owned(),
            udid: String::new(),
            libraries: PathBuf::new(),
        };
        assert_eq!(media(&place), Found::default());
        assert_eq!(picture(&place, "o1"), None);
        assert!(copy(&place, "/DCIM/a.jpg", "a.jpg", &std::env::temp_dir()).is_err());
    }
}
