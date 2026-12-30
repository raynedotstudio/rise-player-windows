//! The listener's own mpv scripts and plugins. They are checked by reading them; nothing in them
//! runs until mpv loads them.

use std::fs::{self, File};
use std::io::Read;
use std::path::{Path, PathBuf};

use serde::Serialize;

use crate::media::formats::extension_of;
use crate::{CoreError, CoreResult};

/// Files that mpv can load, by what they start with.
const WINDOWS: &[&[u8]] = &[b"MZ"];
const LINUX: &[&[u8]] = &[b"\x7FELF"];
const MAC: &[&[u8]] = &[
    b"\xFE\xED\xFA\xCE",
    b"\xFE\xED\xFA\xCF",
    b"\xCE\xFA\xED\xFE",
    b"\xCF\xFA\xED\xFE",
    b"\xCA\xFE\xBA\xBE",
];
/// Names of functions are whole strings in a table.
const ENTRY: &[u8] = b"\0mpv_open_cplugin\0";

/// Whether mpv can load the file: a script that is text, or a library with mpv's entry point.
pub fn is_plugin(path: &Path) -> bool {
    match extension_of(&path.to_string_lossy()).as_str() {
        ".lua" | ".js" => is_text(path),
        ".dll" => has_entry(path, WINDOWS),
        ".so" => has_entry(path, LINUX),
        ".dylib" => has_entry(path, MAC),
        _ => false,
    }
}

fn is_text(path: &Path) -> bool {
    let mut start = Vec::new();
    let read = File::open(path).and_then(|file| file.take(4096).read_to_end(&mut start));
    read.is_ok() && !start.contains(&0)
}

fn has_entry(path: &Path, starts: &[&[u8]]) -> bool {
    fs::read(path).is_ok_and(|bytes| {
        starts.iter().any(|start| bytes.starts_with(start))
            && memchr::memmem::find(&bytes, ENTRY).is_some()
    })
}

/// The plugins in a folder, by name.
pub fn plugins_in(folder: &Path) -> Vec<PathBuf> {
    let files = fs::read_dir(folder).into_iter().flatten().flatten();
    let mut plugins: Vec<_> = files
        .map(|f| f.path())
        .filter(|path| is_plugin(path))
        .collect();
    plugins.sort_by_key(|path| path.to_string_lossy().to_lowercase());
    plugins
}

/// What became of the files the listener picked.
#[derive(Debug, Default, PartialEq, Eq, Serialize)]
pub struct Imported {
    /// The copies, for mpv to load.
    pub imported: Vec<PathBuf>,
    /// The names of those that are no plugins.
    pub rejected: Vec<String>,
}

/// Copies plugins to the folder that mpv loads them from, in place of any of the same name.
pub fn import(files: &[PathBuf], folder: &Path) -> CoreResult<Imported> {
    let mut done = Imported::default();
    for file in files {
        let Some(name) = file.file_name() else {
            continue;
        };
        if !is_plugin(file) {
            done.rejected.push(name.to_string_lossy().into_owned());
            continue;
        }
        let copy = folder.join(name);
        // One that is there already would be emptied by copying it onto itself.
        let is_there =
            matches!((file.canonicalize(), copy.canonicalize()), (Ok(a), Ok(b)) if a == b);
        if !is_there {
            fs::copy(file, &copy).map_err(|error| CoreError::io(file, error))?;
        }
        done.imported.push(copy);
    }
    Ok(done)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn picked_plugins_are_copied_and_the_rest_named() {
        let root = std::env::temp_dir().join(format!("rise-import-{}", std::process::id()));
        let folder = root.join("scripts");
        fs::create_dir_all(&folder).expect("folder");
        let files = ["a.lua", "b.txt"].map(|name| root.join(name));
        for file in &files {
            fs::write(file, b"print(1)").expect("write");
        }
        let copy = folder.join("a.lua");
        fs::write(&copy, b"old").expect("write");
        let done = import(&files, &folder).expect("import");
        assert_eq!(done.imported, [copy.clone()]);
        assert_eq!(done.rejected, ["b.txt"]);
        // Picked from the folder itself.
        import(&[copy.clone()], &folder).expect("import again");
        assert_eq!(fs::read(&copy).expect("read"), b"print(1)");
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn only_what_mpv_can_load_is_a_plugin() {
        let folder = std::env::temp_dir().join(format!("rise-plugins-{}", std::process::id()));
        fs::create_dir_all(&folder).expect("folder");
        for (name, bytes) in [
            ("b.LUA", &b"print(1)"[..]),
            ("a.dll", b"MZ..\0mpv_open_cplugin\0.."),
            ("renamed.js", b"MZ\0\0"),
            ("other.dll", b"MZ..\0open\0.."),
            ("part.dll", b"MZ..\0my_mpv_open_cplugin\0.."),
            ("wrong.so", b"MZ..\0mpv_open_cplugin\0.."),
            ("notes.txt", b"text"),
        ] {
            fs::write(folder.join(name), bytes).expect("write");
        }
        let found = plugins_in(&folder);
        assert_eq!(found, [folder.join("a.dll"), folder.join("b.LUA")]);
        assert!(plugins_in(&folder.join("missing")).is_empty());
        let _ = fs::remove_dir_all(&folder);
    }
}
