//! The files of the listener's visualisers, of those that are looked at before they are downloaded, and
//! a picture of each.

use std::fs;
use std::io;
use std::path::{Path, PathBuf};
use std::time::SystemTime;

use serde::Deserialize;

use super::presets::{component_in, folder_of};
use super::CUSTOM;
use crate::files::{name_for, ticks_of, write_whole};

/// How many files each cache keeps, which is some 40 MB of pictures.
const MOST_KEPT: usize = 1500;
/// Changes when visualisers are drawn differently, so that the pictures are made again.
const PICTURES: &str = "2";

/// What there can be a picture of.
#[derive(Debug, Clone, Deserialize)]
#[serde(
    tag = "kind",
    rename_all = "camelCase",
    rename_all_fields = "camelCase"
)]
pub enum Shown {
    /// One of the visualiser's own effects.
    Effect { effect: String },
    /// One of Magnetosphere's styles.
    Style { style: u32 },
    /// A preset of the listener's.
    Preset { id: String },
    /// One that may not have been downloaded yet.
    Online { url: String, file_name: String },
}

/// What to draw for a picture.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Sitter {
    pub effect: String,
    pub preset: Option<PathBuf>,
    pub style: Option<u32>,
}

/// Where the files are.
#[derive(Debug, Clone, Deserialize)]
pub struct Shelf {
    /// Where the visualiser extension keeps its own.
    data: PathBuf,
    /// For what can be made or fetched again.
    cache: PathBuf,
}

impl Shelf {
    fn preset(&self, id: &str) -> PathBuf {
        // Only ever a file in that folder.
        let name = Path::new(id).file_name().unwrap_or_default();
        folder_of(&self.data).join(name)
    }

    fn picture(&self, name: &str) -> PathBuf {
        let file = format!("{name}-{PICTURES}.jpg");
        self.cache.join("pictures").join(file)
    }

    /// Where a preset is kept that was looked at.
    fn looked_at(&self, url: &str, file_name: &str) -> PathBuf {
        let kind = Path::new(file_name).extension().unwrap_or_default();
        let name = PathBuf::from(name_for(url)).with_extension(kind);
        self.cache.join("downloads").join(name)
    }

    /// What a picture is kept as. The one of a preset changes with the preset's file.
    fn name_of(&self, shown: &Shown) -> String {
        match shown {
            Shown::Effect { effect } => format!("effect-{effect}"),
            Shown::Style { style } => format!("magnetosphere-{style}"),
            Shown::Online { url, .. } => name_for(url),
            Shown::Preset { id } => {
                let path = self.preset(id);
                let about = path.metadata().and_then(|file| {
                    let name = path.file_name().unwrap_or_default().to_string_lossy();
                    let written = ticks_of(file.modified()?);
                    Ok(format!("{name}|{}|{written}", file.len()))
                });
                name_for(&about.unwrap_or_else(|_| id.clone()))
            }
        }
    }

    /// The file of a picture that has been drawn before.
    pub fn kept_picture(&self, shown: &Shown) -> Option<PathBuf> {
        Some(self.picture(&self.name_of(shown))).filter(|path| path.is_file())
    }

    pub fn keep_picture(&self, shown: &Shown, jpeg: &[u8]) -> io::Result<PathBuf> {
        let path = self.picture(&self.name_of(shown));
        write_whole(&path, jpeg)?;
        Ok(path)
    }

    /// The file of a preset that was looked at before.
    pub fn kept_preset(&self, url: &str, file_name: &str) -> Option<PathBuf> {
        Some(self.looked_at(url, file_name)).filter(|path| path.is_file())
    }

    pub fn keep_preset(&self, url: &str, file_name: &str, preset: &[u8]) -> io::Result<PathBuf> {
        let path = self.looked_at(url, file_name);
        write_whole(&path, preset)?;
        Ok(path)
    }

    /// Adds a preset that was looked at to the listener's own.
    pub fn install(&self, url: &str, file_name: &str) -> io::Result<()> {
        let (kept, own) = (self.looked_at(url, file_name), self.preset(file_name));
        fs::create_dir_all(folder_of(&self.data))?;
        fs::copy(kept, &own)?;
        // Windows gives a file that was deleted a moment ago its old time back.
        let _ = came_now(&own);
        // It looks the same, so it need not be drawn again.
        let looked_at = Shown::Online {
            url: url.to_owned(),
            file_name: file_name.to_owned(),
        };
        if let Some(picture) = self.kept_picture(&looked_at) {
            let id = file_name.to_owned();
            let _ = fs::copy(picture, self.picture(&self.name_of(&Shown::Preset { id })));
        }
        Ok(())
    }

    /// The listener's own presets, the last one that came first.
    pub fn newest_first(&self, mut ids: Vec<String>) -> Vec<String> {
        let came = |id: &String| {
            let file = self.preset(id).metadata().ok()?;
            file.created().or_else(|_| file.modified()).ok()
        };
        ids.sort_by_cached_key(|id| std::cmp::Reverse(came(id)));
        ids
    }

    /// The file of one of the listener's own, if it is there.
    pub fn own(&self, id: &str) -> Option<PathBuf> {
        Some(self.preset(id)).filter(|path| path.is_file())
    }

    /// What to draw, of what is on this computer.
    pub fn sitter(&self, shown: &Shown) -> Option<Sitter> {
        let of_file = |path, style| Sitter {
            effect: CUSTOM.to_owned(),
            preset: Some(path),
            style,
        };
        Some(match shown {
            Shown::Effect { effect } => Sitter {
                effect: effect.clone(),
                preset: None,
                style: None,
            },
            Shown::Style { style } => of_file(self.magnetosphere()?, Some(*style)),
            Shown::Preset { id } => of_file(self.preset(id), None),
            Shown::Online { url, file_name } => of_file(self.kept_preset(url, file_name)?, None),
        })
    }

    /// The copy that this process runs, as the installed one has to stay as it is.
    fn magnetosphere(&self) -> Option<PathBuf> {
        let id = self.data.file_name()?.to_str()?;
        let running = self
            .data
            .parent()?
            .parent()?
            .join("Extensions")
            .join(".run");
        let copies = fs::read_dir(running.join(std::process::id().to_string())).ok()?;
        copies
            .flatten()
            .filter(|copy| copy.file_name().to_string_lossy().starts_with(id))
            .find_map(|copy| component_in(&copy.path()))
    }

    /// Deletes what was made or fetched longest ago, once there is a lot of it.
    pub fn tidy(&self) {
        for cache in ["pictures", "downloads"] {
            let files = fs::read_dir(self.cache.join(cache));
            let written = |file: &fs::DirEntry| file.metadata().and_then(|it| it.modified()).ok();
            let files = files.into_iter().flatten().flatten();
            let mut files: Vec<_> = files.map(|file| (written(&file), file.path())).collect();
            files.sort_unstable_by(|a, b| b.cmp(a));
            for (_, old) in files.iter().skip(MOST_KEPT) {
                // Tried again the next time.
                let _ = fs::remove_file(old);
            }
        }
    }
}

fn came_now(path: &Path) -> io::Result<()> {
    let now = SystemTime::now();
    let times = fs::FileTimes::new();
    #[cfg(windows)]
    let times = std::os::windows::fs::FileTimesExt::set_created(times, now);
    #[cfg(target_os = "macos")]
    let times = std::os::macos::fs::FileTimesExt::set_created(times, now);
    // Where the time it was made cannot be set, it is that of the copy.
    #[cfg(not(any(windows, target_os = "macos")))]
    let times = times.set_modified(now);
    let file = fs::File::options().write(true).open(path)?;
    file.set_times(times)
}

#[cfg(test)]
mod tests {
    use super::*;

    const URL: &str = "https://example.com/One.milk";

    fn online() -> Shown {
        Shown::Online {
            url: URL.to_owned(),
            file_name: "One.milk".to_owned(),
        }
    }

    fn own(id: &str) -> Shown {
        Shown::Preset { id: id.to_owned() }
    }

    fn with_shelf(name: &str, test: impl FnOnce(&Path, &Shelf)) {
        let root = std::env::temp_dir().join(format!("rise-{name}-{}", std::process::id()));
        let _ = fs::remove_dir_all(&root);
        let shelf = Shelf {
            data: root.join("ExtensionData").join("visualiser"),
            cache: root.join("cache"),
        };
        test(&root, &shelf);
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn a_preset_that_was_looked_at_takes_its_picture_along() {
        with_shelf("shelf-install", |root, shelf| {
            assert!(shelf.kept_preset(URL, "One.milk").is_none());
            assert_eq!(shelf.sitter(&online()), None);
            shelf.keep_preset(URL, "One.milk", b"one").expect("kept");
            assert!(shelf.kept_picture(&online()).is_none());
            shelf.keep_picture(&online(), b"picture").expect("kept");
            shelf.install(URL, "One.milk").expect("installed");

            let file = root.join("Visualisers").join("One.milk");
            assert_eq!(shelf.own("One.milk").as_ref(), Some(&file));
            let picture = shelf.kept_picture(&own("One.milk")).expect("a picture");
            assert_eq!(fs::read(picture).expect("read"), b"picture");
            // Another file is drawn again.
            fs::write(&file, "another").expect("write");
            assert!(shelf.kept_picture(&own("One.milk")).is_none());
        });
    }

    #[test]
    fn nothing_outside_the_folder_is_reached() {
        with_shelf("shelf-outside", |root, shelf| {
            let file = root.join("Visualisers").join("secret.txt");
            assert_eq!(shelf.preset("../../secret.txt"), file);
        });
    }

    #[test]
    fn the_last_one_that_came_is_first() {
        with_shelf("shelf-order", |_, shelf| {
            for name in ["One.milk", "Two.milk"] {
                shelf.keep_preset(name, name, b"it").expect("kept");
                shelf.install(name, name).expect("installed");
                std::thread::sleep(std::time::Duration::from_millis(30));
            }
            let ids = ["Gone.milk", "One.milk", "Two.milk"].map(str::to_owned);
            let sorted = shelf.newest_first(ids.to_vec());
            assert_eq!(sorted, ["Two.milk", "One.milk", "Gone.milk"]);
        });
    }

    #[test]
    fn the_program_is_the_copy_that_runs() {
        with_shelf("shelf-program", |root, shelf| {
            let style = Shown::Style { style: 3 };
            assert_eq!(shelf.sitter(&style), None);
            let running = root.join("Extensions").join(".run");
            let copy = running
                .join(std::process::id().to_string())
                .join("visualiser-1");
            let program = copy.join("Magnetosphere").join("VisualizerService");
            write_whole(&program, b"").expect("write");
            let sitter = shelf.sitter(&style).expect("a sitter");
            assert_eq!((sitter.preset, sitter.style), (Some(program), Some(3)));
        });
    }
}
