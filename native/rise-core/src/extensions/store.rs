//! The installed extensions. Each has a folder of its own under the store's root, holding only
//! signed files; what an extension saves is kept beside the root, so that it survives updates.
//!
//! A [`Store`] keeps nothing in memory, so any thread can make one for any call. Nothing is loaded
//! from an extension's folder itself: each start works from a copy ([`Store::prepare`]), and the
//! folder stays free to be replaced or removed while the player runs.

use std::fs;
use std::io::{self, Read, Seek};
use std::path::{Path, PathBuf};
use std::time::{SystemTime, UNIX_EPOCH};

use serde::{Deserialize, Serialize};
use walkdir::WalkDir;

use super::manifest::{Manifest, Runtime};
use super::package::{verify_folder, Package, Signer, MANIFEST};
use crate::error::{CoreError, CoreResult};
use crate::files::{is_newer, write_whole};
use crate::text::same_ignoring_case;

const ICON: &str = "icon.png";
const ICONS: &str = ".icons";
const RUNNING: &str = ".run";
const ARCH: &str = "arch";
/// Every .NET extension is built against this file, and has it in its package.
const CONTRACT: &str = "Rise.Player.Extensions.dll";

/// A manifest as it is shown, before anything in it is checked.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Listing {
    pub id: String,
    pub name: String,
    pub version: String,
    pub glyph: String,
    pub runtime: String,
    /// The icon's file, when it has one.
    #[serde(skip_deserializing)]
    pub icon: Option<PathBuf>,
}

impl Listing {
    fn read(json: &[u8]) -> Option<Self> {
        let mut listing: Self = serde_json::from_slice(json).ok()?;
        if listing.name.trim().is_empty() {
            listing.name.clone_from(&listing.id);
        }
        // The id names folders and files.
        super::manifest::is_id(&listing.id).then_some(listing)
    }
}

/// How removing an extension went.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum Removal {
    NotFound,
    Removed,
    /// Its files are in use, and are removed at the next start.
    PendingRestart,
}

/// A copy of an extension that was checked, for this process to load.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Prepared {
    pub folder: PathBuf,
    /// What to load, in `folder`.
    pub entry: String,
    pub runtime: Runtime,
}

/// An installed extension at the start of the app.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Starting {
    pub id: String,
    /// `None` when it may not be loaded; the log says why.
    pub prepared: Option<Prepared>,
}

/// What this copy of the player is.
#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Host {
    pub root: PathBuf,
    /// The extension API it speaks.
    #[serde(default = "this_api")]
    pub api: i64,
    /// The kind of build it loads, such as `win-arm64`: that of this library, unless it is said.
    #[serde(default = "this_build")]
    pub rid: String,
}

fn this_api() -> i64 {
    super::HOST_API
}

/// As .NET names it, which is how packages name their folders.
fn this_build() -> String {
    let system = match std::env::consts::OS {
        "windows" => "win",
        "macos" => "osx",
        other => other,
    };
    let processor = match std::env::consts::ARCH {
        "aarch64" => "arm64",
        "x86_64" => "x64",
        other => other,
    };
    format!("{system}-{processor}")
}

/// An extension that was taken away, and what to show of it one last time.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Removed {
    pub outcome: Removal,
    pub glyph: Option<String>,
    pub icon: Option<PathBuf>,
}

#[derive(Debug)]
pub struct Store {
    host: Host,
    signer: Signer,
    log: Vec<String>,
}

fn remove_folder(folder: &Path) -> CoreResult<()> {
    match fs::remove_dir_all(folder) {
        Err(error) if error.kind() != io::ErrorKind::NotFound => Err(CoreError::io(folder, error)),
        _ => Ok(()),
    }
}

fn folders_in(folder: &Path) -> impl Iterator<Item = PathBuf> {
    fs::read_dir(folder)
        .into_iter()
        .flatten()
        .flatten()
        .map(|item| item.path())
        .filter(|path| path.is_dir())
}

fn file_name(path: &Path) -> String {
    path.file_name()
        .map(|name| name.to_string_lossy().into_owned())
        .unwrap_or_default()
}

fn now() -> u128 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map_or(0, |time| time.as_nanos())
}

/// Copies an extension without its builds for other processors, which this process cannot load.
fn copy_for(rid: &str, from: &Path, to: &Path) -> CoreResult<()> {
    let files = WalkDir::new(from).min_depth(1).into_iter();
    let is_wanted = |item: &walkdir::DirEntry| {
        let is_build = item.depth() == 2
            && item
                .path()
                .parent()
                .is_some_and(|arch| same_ignoring_case(&file_name(arch), ARCH));
        !is_build || same_ignoring_case(&item.file_name().to_string_lossy(), rid)
    };
    for item in files.filter_entry(is_wanted) {
        let item = item.map_err(|e| CoreError::io(from, e.into()))?;
        let inner = item.path().strip_prefix(from).unwrap_or(item.path());
        let target = to.join(inner);
        let copied = if item.file_type().is_dir() {
            fs::create_dir(&target)
        } else {
            fs::copy(item.path(), &target).map(drop)
        };
        copied.map_err(|e| CoreError::io(target, e))?;
    }
    Ok(())
}

impl Store {
    pub fn new(host: Host) -> CoreResult<Self> {
        Ok(Self::signed_by(host, Signer::release()?))
    }

    fn signed_by(host: Host, signer: Signer) -> Self {
        Self {
            host,
            signer,
            log: Vec::new(),
        }
    }

    /// What happened that nobody asked about, for the log.
    pub fn take_log(&mut self) -> Vec<String> {
        std::mem::take(&mut self.log)
    }

    fn folder(&self, id: &str) -> CoreResult<PathBuf> {
        if super::manifest::is_id(id) {
            Ok(self.host.root.join(id))
        } else {
            Err(CoreError::InvalidArgument(format!(
                "`{id}` is no extension's id"
            )))
        }
    }

    fn data_root(&self) -> PathBuf {
        self.host.root.with_file_name("ExtensionData")
    }

    /// Where an extension keeps what it saves.
    pub fn data_folder(&self, id: &str) -> CoreResult<PathBuf> {
        self.folder(id)?;
        Ok(self.data_root().join(id))
    }

    fn removed_marker(&self, id: &str) -> PathBuf {
        self.host.root.join(format!("{id}.removed"))
    }

    fn pending_marker(&self, id: &str) -> PathBuf {
        self.host.root.join(format!("{id}.pending-remove"))
    }

    /// The installed extensions, in the order of their folders. Damaged ones are left out.
    pub fn installed(&self) -> Vec<Listing> {
        let mut folders: Vec<_> = folders_in(&self.host.root)
            .filter(|folder| !file_name(folder).to_lowercase().contains(".old-"))
            .collect();
        folders.sort_by_key(|folder| file_name(folder).to_lowercase());
        folders
            .iter()
            .filter_map(|folder| Self::listing(folder))
            .collect()
    }

    fn listing(folder: &Path) -> Option<Listing> {
        let mut listing = Listing::read(&fs::read(folder.join(MANIFEST)).ok()?)?;
        let icon = folder.join(ICON);
        listing.icon = icon.is_file().then_some(icon);
        Some(listing)
    }

    fn installed_as(&self, id: &str) -> Option<Listing> {
        Self::listing(&self.folder(id).ok()?)
    }

    /// Keeps an installed extension's icon where it can still be shown once the extension is gone.
    pub fn keep_icon(&self, id: &str) -> Option<PathBuf> {
        let listing = self.installed_as(id)?;
        self.save_icon(&listing, &fs::read(listing.icon.as_ref()?).ok()?)
    }

    fn save_icon(&self, listing: &Listing, png: &[u8]) -> Option<PathBuf> {
        // The version is any text, and part of a file's name.
        let version = listing.version.replace(
            |c: char| !c.is_ascii_alphanumeric() && !"._-+".contains(c),
            "_",
        );
        let name = format!("{}-{version}.png", listing.id);
        let path = self.host.root.join(ICONS).join(name);
        write_whole(&path, png).ok().map(|()| path)
    }

    /// What a package says it is, to ask the listener about it; `None` for no package at all. Its
    /// signature is checked when it is installed.
    pub fn read_package<R: Read + Seek>(&self, package: &mut Package<R>) -> Option<Listing> {
        Listing::read(&package.file(MANIFEST).ok()??)
    }

    /// As [`Store::read_package`], with the icon to show for it.
    pub fn read_offered<R: Read + Seek>(&self, package: &mut Package<R>) -> Option<Listing> {
        let mut listing = self.read_package(package)?;
        if let Ok(Some(png)) = package.file(ICON) {
            listing.icon = self.save_icon(&listing, &png);
        }
        Some(listing)
    }

    /// Checks a package and puts it in place of the version that is installed. Nothing of a package
    /// that fails is written.
    pub fn install<R: Read + Seek>(&mut self, package: &mut Package<R>) -> CoreResult<Listing> {
        let verified = package.verify(&self.signer)?;
        let manifest = Manifest::parse(&verified.manifest, self.host.api)?;
        let target = self.folder(&manifest.id)?;
        let _ = fs::remove_file(self.removed_marker(&manifest.id));
        let _ = fs::remove_file(self.pending_marker(&manifest.id));
        self.move_data_out(&manifest.id);

        let beside = |ending: &str| self.host.root.join(format!("{}{ending}", manifest.id));
        let staging = beside(".installing");
        remove_folder(&staging)?;
        let mut put_in_place = || {
            fs::create_dir_all(&staging).map_err(|e| CoreError::io(&staging, e))?;
            package.extract(&verified, &staging)?;
            // Files of the old version may be loaded, which allows moving them but not removing
            // them. What is left of it goes at the next start.
            let retired = beside(&format!(".old-{:x}", now()));
            let had_old = target.exists();
            if had_old {
                fs::rename(&target, &retired).map_err(|e| CoreError::io(&target, e))?;
            }
            if let Err(error) = fs::rename(&staging, &target) {
                if had_old {
                    let _ = fs::rename(&retired, &target);
                }
                return Err(CoreError::io(&target, error));
            }
            let _ = fs::remove_dir_all(&retired);
            Ok(())
        };
        if let Err(error) = put_in_place() {
            let _ = fs::remove_dir_all(&staging);
            return Err(error);
        }
        Self::listing(&target).ok_or(CoreError::NotFound(target))
    }

    /// Installs the packages the player came with that are missing or older. An extension that was
    /// removed stays so until a newer version comes.
    pub fn install_bundled(&mut self, folder: &Path) {
        let mut packages: Vec<_> = fs::read_dir(folder)
            .into_iter()
            .flatten()
            .flatten()
            .map(|item| item.path())
            .filter(|path| {
                path.extension()
                    .is_some_and(|e| e.eq_ignore_ascii_case("rmpx"))
            })
            .collect();
        packages.sort();
        for path in packages {
            if let Err(error) = self.install_if_newer(&path) {
                let line = format!(
                    "Bundled extension '{}' failed to install: {error}",
                    path.display()
                );
                self.log.push(line);
            }
        }
    }

    fn install_if_newer(&mut self, path: &Path) -> CoreResult<()> {
        let mut package = Package::open(path)?;
        let Some(bundled) = self.read_package(&mut package) else {
            return Ok(());
        };
        if let Some(current) = self.installed_as(&bundled.id) {
            let folder = self.folder(&bundled.id)?;
            if !is_newer(&bundled.version, &current.version)
                && folder.join(ARCH).is_dir() == package.has_arch_layout()
                && Self::has_contract(&folder, &current)
            {
                return Ok(());
            }
        }
        if let Ok(removed) = fs::read_to_string(self.removed_marker(&bundled.id)) {
            if !is_newer(&bundled.version, removed.trim()) {
                return Ok(());
            }
        }
        self.install(&mut package).map(drop)
    }

    /// Packages from before the contract had its name cannot be loaded. A native extension has none.
    fn has_contract(folder: &Path, listing: &Listing) -> bool {
        listing.runtime == "native"
            || WalkDir::new(folder)
                .into_iter()
                .flatten()
                .any(|item| same_ignoring_case(&item.file_name().to_string_lossy(), CONTRACT))
    }

    /// Tidies up what an earlier run could not, before anything is loaded.
    pub fn begin(&mut self) {
        for folder in folders_in(&self.host.root) {
            if file_name(&folder).contains(".old-") {
                let _ = fs::remove_dir_all(folder);
            }
        }
        let markers = fs::read_dir(&self.host.root)
            .into_iter()
            .flatten()
            .flatten();
        for marker in markers.map(|item| item.path()) {
            let name = file_name(&marker);
            let Some(id) = name.strip_suffix(".pending-remove") else {
                continue;
            };
            // The marker stays when files are still in use, for the next start to try again.
            let is_gone = self.folder(id).and_then(|folder| remove_folder(&folder));
            if is_gone.is_ok() {
                self.remove_data(id);
                let _ = fs::remove_file(marker);
            }
        }
        // Copies of processes that are gone; those of one that still runs cannot be removed.
        let own = std::process::id().to_string();
        for copies in folders_in(&self.host.root.join(RUNNING)) {
            if file_name(&copies) != own {
                let _ = fs::remove_dir_all(copies);
            }
        }
    }

    /// Tidies up and prepares every installed extension, to be started in the order they come in.
    /// Copying and checking takes most of the time and none needs another for it, so it is done for
    /// all of them at once.
    pub fn start(&mut self) -> Vec<Starting> {
        self.begin();
        let installed = self.installed();
        let prepare = |id: &str| {
            let mut own = Self::signed_by(self.host.clone(), self.signer.clone());
            let prepared = own.prepare(id);
            (prepared, own.take_log())
        };
        let prepared: Vec<_> = std::thread::scope(|scope| {
            let prepare = &prepare;
            let running: Vec<_> = installed
                .iter()
                .map(|listing| scope.spawn(move || prepare(&listing.id)))
                .collect();
            running
                .into_iter()
                .map(|thread| thread.join().ok())
                .collect()
        });
        let mut starting = Vec::new();
        for (Listing { id, .. }, prepared) in installed.into_iter().zip(prepared) {
            let (prepared, log) = prepared.map_or((None, Vec::new()), |(p, log)| (Some(p), log));
            self.log.extend(log);
            let prepared = match prepared {
                Some(Ok(prepared)) => Some(prepared),
                Some(Err(error)) => {
                    let line = format!("Extension '{id}' failed its checks: {error}");
                    self.log.push(line);
                    None
                }
                None => None,
            };
            starting.push(Starting { id, prepared });
        }
        starting
    }

    /// Copies an installed extension for this process and checks the copy, so that a file that was
    /// changed after it was installed is never loaded.
    pub fn prepare(&mut self, id: &str) -> CoreResult<Prepared> {
        let folder = self.folder(id)?;
        self.move_data_out(id);
        let path = folder.join(MANIFEST);
        let manifest = fs::read(&path).map_err(|e| CoreError::io(path, e))?;
        // Before the work of copying it.
        Manifest::parse(&manifest, self.host.api)?;

        let copy = self.new_copy(id)?;
        let checked = copy_for(&self.host.rid, &folder, &copy).and_then(|()| {
            let verified = verify_folder(&copy, &self.signer)?;
            let manifest = Manifest::parse(&verified.manifest, self.host.api)?;
            if !same_ignoring_case(&manifest.id, id) {
                return Err(CoreError::Refused(format!(
                    "The folder '{id}' holds the extension '{}'.",
                    manifest.id
                )));
            }
            Ok(manifest)
        });
        let manifest = match checked {
            Ok(manifest) => manifest,
            Err(error) => {
                let _ = fs::remove_dir_all(&copy);
                return Err(error);
            }
        };
        let candidates = manifest.entry_candidates(&self.host.rid);
        let entry = candidates
            .into_iter()
            .find(|entry| copy.join(entry).is_file());
        Ok(Prepared {
            folder: copy,
            entry: entry.unwrap_or(manifest.entry),
            runtime: manifest.runtime,
        })
    }

    /// Loaded files stay in use for as long as the process runs, so an extension that is loaded
    /// again gets another copy.
    fn new_copy(&self, id: &str) -> CoreResult<PathBuf> {
        let copies = self
            .host
            .root
            .join(RUNNING)
            .join(std::process::id().to_string());
        fs::create_dir_all(&copies).map_err(|e| CoreError::io(&copies, e))?;
        let mut count = 0;
        loop {
            let copy = copies.join(format!("{id}-{count}"));
            match fs::create_dir(&copy) {
                Ok(()) => return Ok(copy),
                Err(error) if error.kind() == io::ErrorKind::AlreadyExists => count += 1,
                Err(error) => return Err(CoreError::io(copy, error)),
            }
        }
    }

    /// Removes an extension and what it saved. Its icon is kept where it can still be shown.
    pub fn remove(&mut self, id: &str) -> CoreResult<Removed> {
        let mut installed = self.installed().into_iter();
        let listing = installed.find(|listing| same_ignoring_case(&listing.id, id));
        let icon = listing.as_ref().and_then(|l| self.keep_icon(&l.id));
        Ok(Removed {
            outcome: self.uninstall(id)?,
            glyph: listing.map(|listing| listing.glyph),
            icon,
        })
    }

    fn uninstall(&mut self, id: &str) -> CoreResult<Removal> {
        let folder = self.folder(id)?;
        if !folder.is_dir() {
            return Ok(Removal::NotFound);
        }
        // Without this mark the player's own copy may be installed again; that is no reason not to
        // remove it now.
        let version = self.installed_as(id).unwrap_or_default().version;
        let _ = fs::write(self.removed_marker(id), version);
        if remove_folder(&folder).is_ok() {
            self.remove_data(id);
            return Ok(Removal::Removed);
        }
        let marker = self.pending_marker(id);
        fs::write(&marker, id).map_err(|e| CoreError::io(marker, e))?;
        Ok(Removal::PendingRestart)
    }

    fn remove_data(&mut self, id: &str) {
        if let Err(error) = remove_folder(&self.data_root().join(id)) {
            self.log.push(format!(
                "Extension '{id}' data could not be removed: {error}"
            ));
        }
    }

    /// Early versions kept what an extension saved in its own folder. When there is data in the new
    /// place already, the old is kept beside it.
    fn move_data_out(&mut self, id: &str) {
        let old = self.host.root.join(id).join("data");
        if !old.is_dir() {
            return;
        }
        let root = self.data_root();
        let mut target = root.join(id);
        if target.exists() {
            target = root.join(format!("{id}.migrated-{:x}", now()));
        }
        let moved = fs::create_dir_all(&root).and_then(|()| fs::rename(&old, &target));
        self.log.push(match moved {
            Ok(()) => format!("Extension '{id}' data moved to {}", target.display()),
            Err(error) => format!("Extension '{id}' data could not be moved: {error}"),
        });
    }
}

#[cfg(test)]
mod tests {
    use std::io::Cursor;

    use super::super::package::tests::{package, signer, Folder};
    use super::*;

    fn store(folder: &Folder) -> Store {
        let host = Host {
            root: folder.0.join("Extensions"),
            api: 2,
            rid: "win-arm64".into(),
        };
        Store::signed_by(host, signer())
    }

    fn install(store: &mut Store, id: &str, version: &str) -> CoreResult<Listing> {
        store.install(&mut Package::read(Cursor::new(package(id, version)))?)
    }

    fn versions(store: &Store) -> Vec<String> {
        let listed = store.installed().into_iter();
        listed.map(|l| format!("{} {}", l.id, l.version)).collect()
    }

    #[test]
    fn installs_updates_and_prepares() {
        let folder = Folder::new("store");
        let mut store = store(&folder);
        assert!(store.installed().is_empty());
        install(&mut store, "b", "1.0").expect("install");
        install(&mut store, "a", "1.0").expect("install");
        let data = store.data_folder("b").expect("data");
        fs::create_dir_all(&data).expect("data");
        assert_eq!(
            install(&mut store, "b", "2.0").expect("update").version,
            "2.0"
        );
        assert_eq!(versions(&store), ["a 1.0", "b 2.0"]);
        assert!(data.is_dir());

        store.begin();
        let first = store.prepare("b").expect("prepare");
        let second = store.prepare("b").expect("prepare again");
        assert_ne!(first.folder, second.folder);
        assert_eq!(first.entry, "Sample.dll");
        assert!(first.folder.join("Sample.dll").is_file());

        fs::write(
            store.folder("b").expect("id").join("Sample.dll"),
            b"changed",
        )
        .expect("write");
        assert!(matches!(store.prepare("b"), Err(CoreError::Refused(_))));
        assert!(store.prepare("missing").is_err());
        assert!(store.prepare("../a").is_err());
        fs::rename(
            store.folder("a").expect("id"),
            store.folder("c").expect("id"),
        )
        .expect("rename");
        assert!(matches!(store.prepare("c"), Err(CoreError::Refused(_))));
    }

    #[test]
    fn what_is_removed_can_still_be_named() {
        let folder = Folder::new("store-remove");
        let mut store = store(&folder);
        let glyph = install(&mut store, "a", "1.0").expect("install").glyph;
        let removed = store.remove("A").expect("remove");
        assert_eq!(removed.outcome, Removal::Removed);
        assert_eq!(removed.glyph, Some(glyph));
        let again = store.remove("a").expect("nothing");
        assert_eq!((again.outcome, again.glyph), (Removal::NotFound, None));
    }

    #[test]
    fn a_host_loads_the_builds_for_its_own_system() {
        let host = r#"{"root": "x", "api": 2}"#;
        let host: Host = serde_json::from_str(host).expect("host");
        let (system, processor) = host.rid.split_once('-').expect("two parts");
        assert!(["win", "osx", "linux"].contains(&system));
        assert!(["arm64", "x64", "x86"].contains(&processor));
    }

    #[test]
    fn a_refused_update_leaves_the_installed_version() {
        let folder = Folder::new("store-refused");
        let mut store = store(&folder);
        install(&mut store, "a", "1.0").expect("install");
        let mut other = Store::new(store.host.clone()).expect("store");
        assert!(matches!(
            install(&mut other, "a", "2.0"),
            Err(CoreError::Refused(_))
        ));
        assert_eq!(versions(&store), ["a 1.0"]);
        store.prepare("a").expect("still good");
    }

    #[test]
    fn a_removed_extension_comes_back_only_newer() {
        let folder = Folder::new("store-bundled");
        let mut store = store(&folder);
        let bundled = folder.0.join("Bundled");
        fs::create_dir_all(&bundled).expect("folder");
        let ship = |version: &str| fs::write(bundled.join("a.rmpx"), package("a", version));
        ship("1.0").expect("write");
        fs::write(bundled.join("bad.rmpx"), b"not a package").expect("write");
        store.install_bundled(&bundled);
        assert_eq!(versions(&store), ["a 1.0"]);
        assert_eq!(store.take_log().len(), 1);

        let data = store.data_folder("a").expect("data");
        fs::create_dir_all(&data).expect("data");
        assert_eq!(store.uninstall("a").expect("remove"), Removal::Removed);
        assert_eq!(store.uninstall("a").expect("remove"), Removal::NotFound);
        assert!(!data.exists());
        store.install_bundled(&bundled);
        assert!(store.installed().is_empty());
        ship("1.1").expect("write");
        store.install_bundled(&bundled);
        assert_eq!(versions(&store), ["a 1.1"]);
    }

    #[test]
    fn the_next_start_finishes_a_removal() {
        let folder = Folder::new("store-pending");
        let mut store = store(&folder);
        install(&mut store, "a", "1.0").expect("install");
        fs::write(store.pending_marker("a"), "a").expect("mark");
        let left = [
            store.host.root.join("a.old-1"),
            store.host.root.join(RUNNING).join("0"),
        ];
        for folder in &left {
            fs::create_dir_all(folder).expect("folder");
        }
        store.begin();
        assert!(store.installed().is_empty());
        assert!(!store.pending_marker("a").exists());
        assert!(left.iter().all(|folder| !folder.exists()));

        // Installing it again takes the mark back.
        fs::write(store.pending_marker("a"), "a").expect("mark");
        install(&mut store, "a", "1.0").expect("install");
        store.begin();
        assert_eq!(versions(&store), ["a 1.0"]);
    }

    #[test]
    fn every_extension_is_prepared_in_order_and_a_damaged_one_left_out() {
        let folder = Folder::new("store-start");
        let mut store = store(&folder);
        for id in ["c", "a", "b"] {
            install(&mut store, id, "1.0").expect("install");
        }
        fs::write(store.folder("b").expect("id").join("extra"), b"1").expect("write");
        let starting = store.start();
        let loaded: Vec<_> = starting
            .iter()
            .map(|one| (one.id.as_str(), one.prepared.is_some()))
            .collect();
        assert_eq!(loaded, [("a", true), ("b", false), ("c", true)]);
        let log = store.take_log();
        assert!(log.len() == 1 && log[0].starts_with("Extension 'b' failed its checks: "));
    }

    #[test]
    fn data_is_moved_out_of_the_extension() {
        let folder = Folder::new("store-data");
        let mut store = store(&folder);
        install(&mut store, "a", "1.0").expect("install");
        let old = store.folder("a").expect("id").join("data");
        fs::create_dir_all(&old).expect("folder");
        fs::write(old.join("saved"), b"1").expect("write");
        store.prepare("a").expect("prepare");
        let new = store.data_folder("a").expect("data");
        assert_eq!(fs::read(new.join("saved")).expect("read"), b"1");

        fs::create_dir_all(&old).expect("folder");
        store.prepare("a").expect("prepare");
        assert!(!old.exists() && new.join("saved").exists());
        assert_eq!(store.take_log().len(), 2);
    }

    #[test]
    fn only_this_processors_build_is_copied() {
        let folder = Folder::new("store-arch");
        let (from, to) = (folder.0.join("from"), folder.0.join("to"));
        for file in ["arch/win-arm64/a", "arch/win-x64/a", "strings/en/a", "a"] {
            write_whole(&from.join(file), b"1").expect("write");
        }
        fs::create_dir_all(&to).expect("folder");
        copy_for("win-arm64", &from, &to).expect("copy");
        assert!(to.join("arch/win-arm64/a").exists() && to.join("strings/en/a").exists());
        assert!(to.join("a").exists() && !to.join("arch/win-x64").exists());
    }
}
