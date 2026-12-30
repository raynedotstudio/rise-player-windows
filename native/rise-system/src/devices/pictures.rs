//! The pictures of Apple devices and the wallpapers behind them, which come with the shell. They are
//! at the root of its package, or beside its code in a development build.

use std::fs::{self, File};
use std::io;
use std::path::{Path, PathBuf};

use rise_core::devices::wallpapers::pick;
use rise_core::extensions::archive::Archive;
use rise_core::files::write_whole;

const ARCHIVE: &str = "device-icons.zip";
const WALLPAPERS: &str = "wallpapers";
const LARGEST: u64 = 8 << 20;

/// Something of the package that `code` is in, a folder such as `arch/win-arm64`.
fn shipped(code: &Path, name: &str) -> Option<PathBuf> {
    let root = code.parent().and_then(Path::parent);
    let places = [root.map(|root| root.join(name)), Some(code.join(name))];
    places.into_iter().flatten().find(|path| path.exists())
}

/// The picture of a device as a file in the folder `kept`. `wanted` is its name, perhaps with a folder.
/// One that is not there is stood in for by that of its kind.
pub fn picture(code: &Path, kept: &Path, wanted: &str) -> Option<PathBuf> {
    let kind = wanted.to_lowercase();
    let usual = if kind.contains("iphone") {
        "iphone.png"
    } else if kind.contains("ipad") {
        "ipad.png"
    } else if kind.contains("touch") {
        "ipod-touch.png"
    } else {
        "iPodGeneric.png"
    };
    let name = wanted.rsplit(['/', '\\']).next().unwrap_or_default();
    let names = [name, usual];
    let mut names = names.into_iter().filter(|name| !name.is_empty());
    // Those that were unpacked before need no archive.
    let known = names.clone().next().map(|name| kept.join(name));
    if let Some(known) = known.filter(|path| path.is_file()) {
        return Some(known);
    }
    let archive = File::open(shipped(code, ARCHIVE)?).ok()?;
    let mut archive = Archive::open(io::BufReader::new(archive)).ok()?;
    names.find_map(|name| {
        let place = archive.entries().iter().position(|entry| {
            let own = entry.name.rsplit(['/', '\\']).next().unwrap_or_default();
            own.eq_ignore_ascii_case(name)
        })?;
        let path = kept.join(name);
        if !path.is_file() {
            let picture = archive.bytes(place, LARGEST).ok()?;
            write_whole(&path, &picture).ok()?;
        }
        Some(path)
    })
}

/// The wallpaper that suits a device with this version of iOS.
pub fn wallpaper(code: &Path, version: &str, is_pad: bool) -> Option<PathBuf> {
    let folder = shipped(code, WALLPAPERS)?;
    let files = fs::read_dir(&folder).ok()?.flatten();
    let names = files.map(|file| file.file_name().to_string_lossy().into_owned());
    let names: Vec<_> = names.collect();
    pick(&names, version, is_pad).map(|name| folder.join(name))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn what_ships_is_found_from_the_code() {
        let root = std::env::temp_dir().join(format!("rise-pictures-{}", std::process::id()));
        let (code, kept) = (root.join("arch").join("win"), root.join("kept"));
        for (name, bytes) in [("18.png", b"a"), ("17pad.png", b"b")] {
            write_whole(&root.join(WALLPAPERS).join(name), bytes).expect("write");
        }
        assert_eq!(
            wallpaper(&code, "17.2", true),
            Some(root.join(WALLPAPERS).join("17pad.png"))
        );
        // Without an archive only what was unpacked before is there.
        assert_eq!(picture(&code, &kept, "x/iPodBlue.png"), None);
        write_whole(&kept.join("iPodBlue.png"), b"c").expect("write");
        let blue = kept.join("iPodBlue.png");
        assert_eq!(picture(&code, &kept, "x/iPodBlue.png"), Some(blue));
        fs::remove_dir_all(&root).expect("removed");
    }
}
