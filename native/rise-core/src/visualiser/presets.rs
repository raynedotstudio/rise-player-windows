//! The listener's own presets, which are all the files in one folder, and the one that is part of the
//! visualiser extension. Which one was chosen is remembered.

use std::ffi::OsStr;
use std::fs;
use std::io;
use std::path::{Path, PathBuf};

use serde::Serialize;

use super::tweaks::MAGNETOSPHERE;

const FOLDER: &str = "Visualisers";
const CHOICE: &str = "chosen-preset.txt";
/// What `iTunes` has its visualiser in, in packages the listener made with
/// `native/rise-magnetosphere/get.ps1`.
const COMPONENT: &str = "VisualizerService";
/// The files that are presets.
pub const KINDS: [&str; 2] = ["milk", "avs"];

/// A preset to choose.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Preset {
    /// The file's name, which stays the same between starts.
    pub id: String,
    pub name: String,
    pub path: PathBuf,
}

/// Where the presets are.
#[derive(Debug)]
pub struct Presets {
    folder: PathBuf,
    choice: PathBuf,
    program: PathBuf,
}

/// The folder of the listener's presets: beside the one of every extension's data, so that the listener
/// finds it, and it stays when the extension is removed. `data` is where the extension keeps its own.
pub fn folder_of(data: &Path) -> PathBuf {
    let all = data.parent().and_then(Path::parent);
    all.unwrap_or(data).join(FOLDER)
}

impl Presets {
    /// `data` is where the extension keeps its own, and `program` where its code is.
    pub fn open(data: &Path, program: &Path) -> io::Result<Self> {
        let presets = Self {
            folder: folder_of(data),
            choice: data.join(CHOICE),
            program: program.to_owned(),
        };
        fs::create_dir_all(&presets.folder)?;
        // Tried again the next time.
        let _ = presets.move_from(&data.join(FOLDER));
        Ok(presets)
    }

    /// Every preset, by name. The one of the package is first.
    pub fn all(&self) -> io::Result<Vec<Preset>> {
        let mut files: Vec<_> = presets_in(&self.folder)?.iter().map(|p| of(p)).collect();
        files.sort_by_cached_key(|preset| preset.name.to_lowercase());
        Ok(packaged(&self.program).into_iter().chain(files).collect())
    }

    /// The one that was chosen, or the first when that is gone.
    pub fn chosen(&self, all: &[Preset]) -> Option<Preset> {
        let kept = fs::read_to_string(&self.choice).unwrap_or_default();
        find(all, kept.trim()).or(all.first()).cloned()
    }

    /// Chooses one by its id. `None` when it is not there.
    pub fn choose(&self, id: &str) -> io::Result<Option<Preset>> {
        let preset = find(&self.all()?, id).cloned();
        if let Some(preset) = &preset {
            self.remember(&preset.id);
        }
        Ok(preset)
    }

    /// Copies a file into the folder and chooses it. `None` when it is no preset.
    pub fn import(&self, source: &Path) -> io::Result<Option<Preset>> {
        let (Some(name), true) = (source.file_name(), is_preset(source)) else {
            return Ok(None);
        };
        let target = if is_same(source, &self.folder.join(name)) {
            source.to_owned()
        } else {
            self.free_path(source)?
        };
        if !target.exists() {
            fs::copy(source, &target)?;
        }
        self.choose(&of(&target).id)
    }

    /// Where a file goes without replacing another preset of the same name. The same preset is kept once.
    fn free_path(&self, source: &Path) -> io::Result<PathBuf> {
        let content = fs::read(source)?;
        let kind = source.extension().unwrap_or_default().to_string_lossy();
        let name = of(source).name;
        let mut number = 1;
        loop {
            let target = self.folder.join(if number == 1 {
                format!("{name}.{kind}")
            } else {
                format!("{name} ({number}).{kind}")
            });
            if !target.exists() || fs::read(&target)? == content {
                return Ok(target);
            }
            number += 1;
        }
    }

    /// Versions before 0.4 kept the one preset there was in the extension's data.
    fn move_from(&self, old: &Path) -> io::Result<()> {
        if !old.is_dir() {
            return Ok(());
        }
        for file in presets_in(old)? {
            let target = self.free_path(&file)?;
            fs::rename(&file, &target)?;
            if fs::read_to_string(&self.choice).map_or(true, |id| id.trim().is_empty()) {
                self.remember(&of(&target).id);
            }
        }
        if fs::read_dir(old)?.next().is_none() {
            fs::remove_dir(old)?;
        }
        Ok(())
    }

    fn remember(&self, id: &str) {
        // Without it, the one before is chosen at the next start.
        let _ = fs::write(&self.choice, id);
    }
}

/// The id of the preset in a file. Only the one of the package has no ending, as it is a program.
pub fn id_of(path: &str) -> String {
    let path = Path::new(path);
    match path.file_name() {
        Some(name) if path.extension().is_some() => name.to_string_lossy().into_owned(),
        _ => MAGNETOSPHERE.to_owned(),
    }
}

/// The preset of the package that `program`, a folder of the extension, is in.
fn packaged(program: &Path) -> Option<Preset> {
    // The code is in arch/win-arm64 or the like.
    let mut folders = program.ancestors();
    let package = folders.find(|folder| folder.join("manifest.json").is_file())?;
    let path = component_in(package)?;
    Some(Preset {
        id: MAGNETOSPHERE.to_owned(),
        name: MAGNETOSPHERE.to_owned(),
        path,
    })
}

pub(super) fn component_in(package: &Path) -> Option<PathBuf> {
    let component = package.join(MAGNETOSPHERE).join(COMPONENT);
    component.is_file().then_some(component)
}

fn presets_in(folder: &Path) -> io::Result<Vec<PathBuf>> {
    let files = fs::read_dir(folder)?.flatten().map(|entry| entry.path());
    Ok(files.filter(|p| is_preset(p) && p.is_file()).collect())
}

fn of(path: &Path) -> Preset {
    let text = |part: Option<&OsStr>| part.unwrap_or_default().to_string_lossy().into_owned();
    Preset {
        id: text(path.file_name()),
        name: text(path.file_stem()),
        path: path.to_owned(),
    }
}

fn find<'a>(all: &'a [Preset], id: &str) -> Option<&'a Preset> {
    let id = id.to_lowercase();
    all.iter().find(|preset| preset.id.to_lowercase() == id)
}

fn is_preset(path: &Path) -> bool {
    path.extension()
        .is_some_and(|kind| KINDS.iter().any(|known| kind.eq_ignore_ascii_case(known)))
}

fn is_same(a: &Path, b: &Path) -> bool {
    matches!((a.canonicalize(), b.canonicalize()), (Ok(a), Ok(b)) if a == b)
}

#[cfg(test)]
mod tests {
    use super::*;

    struct Stage(PathBuf);

    impl Stage {
        fn new(name: &str) -> Self {
            let root = std::env::temp_dir().join(format!("rise-{name}-{}", std::process::id()));
            let _ = fs::remove_dir_all(&root);
            fs::create_dir_all(root.join("ExtensionData").join("visualiser")).expect("folders");
            Self(root)
        }

        fn data(&self) -> PathBuf {
            self.0.join("ExtensionData").join("visualiser")
        }

        fn open(&self) -> Presets {
            Presets::open(&self.data(), &self.0.join("package").join("arch")).expect("presets")
        }

        fn file(&self, folder: &str, name: &str, content: &str) -> PathBuf {
            let path = self.0.join(folder).join(name);
            crate::files::write_whole(&path, content.as_bytes()).expect("file");
            path
        }
    }

    impl Drop for Stage {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }

    fn id(preset: Option<Preset>) -> String {
        preset.map(|preset| preset.id).unwrap_or_default()
    }

    #[test]
    fn every_imported_preset_is_kept_and_the_last_is_chosen() {
        let stage = Stage::new("presets-import");
        let presets = stage.open();
        assert_eq!(presets.chosen(&presets.all().expect("all")), None);
        for (name, chosen) in [
            ("Zoom.milk", "Zoom.milk"),
            ("Atoms.AVS", "Atoms.AVS"),
            ("Notes.txt", ""),
        ] {
            let source = stage.file("from", name, name);
            assert_eq!(id(presets.import(&source).expect("import")), chosen);
        }
        let all = presets.all().expect("all");
        let names: Vec<_> = all.iter().map(|preset| preset.name.as_str()).collect();
        assert_eq!(names, ["Atoms", "Zoom"]);
        assert_eq!(id(presets.chosen(&all)), "Atoms.AVS");
        assert!(stage.0.join("Visualisers").join("Zoom.milk").exists());
    }

    #[test]
    fn another_preset_of_the_same_name_replaces_nothing() {
        let stage = Stage::new("presets-names");
        let presets = stage.open();
        for (folder, content, expected) in [
            ("from", "zoom", "Zoom.milk"),
            ("other", "another", "Zoom (2).milk"),
            ("again", "zoom", "Zoom.milk"),
        ] {
            let source = stage.file(folder, "Zoom.milk", content);
            assert_eq!(id(presets.import(&source).expect("import")), expected);
        }
        let own = stage.0.join("Visualisers").join("Zoom.milk");
        assert_eq!(id(presets.import(&own).expect("import")), "Zoom.milk");
        assert_eq!(presets.all().expect("all").len(), 2);
    }

    #[test]
    fn the_choice_is_remembered_until_its_file_is_gone() {
        let stage = Stage::new("presets-choice");
        for name in ["Atoms.avs", "Zoom.milk"] {
            let source = stage.file("from", name, name);
            stage.open().import(&source).expect("import");
        }
        let presets = stage.open();
        assert_eq!(presets.choose("Missing.milk").expect("choose"), None);
        let chosen = || id(presets.chosen(&presets.all().expect("all")));
        assert_eq!(chosen(), "Zoom.milk");
        fs::remove_file(stage.0.join("Visualisers").join("Zoom.milk")).expect("remove");
        assert_eq!(chosen(), "Atoms.avs");
    }

    #[test]
    fn the_preset_of_earlier_versions_moves_and_stays_chosen() {
        let stage = Stage::new("presets-old");
        let old = "ExtensionData/visualiser/Visualisers";
        stage.file(old, "$$$ Mashup (59).milk", "mashup");
        stage.file("Visualisers", "Atoms.avs", "atoms");
        let presets = stage.open();
        let chosen = presets.chosen(&presets.all().expect("all"));
        let chosen = chosen.expect("a preset");
        assert_eq!(chosen.id, "$$$ Mashup (59).milk");
        assert_eq!(fs::read(chosen.path).expect("read"), b"mashup");
        assert!(!stage.0.join(old).exists());
    }

    #[test]
    fn the_one_of_the_package_comes_first() {
        let stage = Stage::new("presets-package");
        stage.file("Visualisers", "Atoms.avs", "atoms");
        stage.file("package", "manifest.json", "{}");
        stage.file("package/Magnetosphere", "VisualizerService", "");
        let presets = stage.open();
        let all = presets.all().expect("all");
        assert_eq!(all.len(), 2);
        assert_eq!(id(presets.chosen(&all)), MAGNETOSPHERE);
        assert_eq!(id_of(&all[0].path.to_string_lossy()), MAGNETOSPHERE);
        assert_eq!(id_of(&all[1].path.to_string_lossy()), "Atoms.avs");
    }
}
