use super::{file_address, start};
use std::fs;
use std::io;
use std::path::{Path, PathBuf};
use std::process::Command;
use zbus::blocking::Connection;

/// What all file managers of today answer to.
fn ask_file_manager(method: &str, path: &Path) -> zbus::Result<()> {
    let name = "org.freedesktop.FileManager1";
    Connection::session()?.call_method(
        Some(name),
        "/org/freedesktop/FileManager1",
        Some(name),
        method,
        &([file_address(path)].as_slice(), ""),
    )?;
    Ok(())
}

pub fn reveal(path: &Path) -> io::Result<()> {
    ask_file_manager("ShowItems", path)
        .or_else(|_| open_folder(path.parent().unwrap_or(Path::new("/"))))
}

pub fn open_folder(path: &Path) -> io::Result<()> {
    start("xdg-open", &[path.as_os_str()])
}

pub fn open_link(address: &str) -> io::Result<()> {
    start("xdg-open", &[address.as_ref()])
}

pub fn open(path: &Path) -> io::Result<()> {
    start("xdg-open", &[path.as_os_str()])
}

/// A browser need not be known to the desktop to be found.
pub fn can_open_link(_address: &str, scheme: &str) -> bool {
    let kind = format!("x-scheme-handler/{scheme}");
    matches!(scheme, "http" | "https")
        || ask_mime(&["query".as_ref(), "default".as_ref(), kind.as_ref()]).is_some()
}

fn ask_mime(arguments: &[&std::ffi::OsStr]) -> Option<String> {
    let answer = Command::new("xdg-mime").args(arguments).output().ok()?;
    let text = String::from_utf8(answer.stdout).ok()?;
    Some(text.trim().to_owned()).filter(|text| !text.is_empty())
}

/// The desktop portal has the dialog.
pub fn open_with(path: &Path) -> io::Result<()> {
    use std::collections::HashMap;
    use zbus::zvariant::{Fd, Value};
    let file = fs::File::open(path)?;
    let ask = || -> zbus::Result<()> {
        let options = HashMap::from([("ask", Value::from(true))]);
        Connection::session()?.call_method(
            Some("org.freedesktop.portal.Desktop"),
            "/org/freedesktop/portal/desktop",
            Some("org.freedesktop.portal.OpenURI"),
            "OpenFile",
            &("", Fd::from(&file), options),
        )?;
        Ok(())
    };
    ask().map_err(io::Error::other)
}

pub fn properties(path: &Path, _window: isize) -> io::Result<()> {
    ask_file_manager("ShowItemProperties", path).map_err(io::Error::other)
}

pub fn default_app(path: &Path, _ending: &str) -> Option<String> {
    let kind = ask_mime(&["query".as_ref(), "filetype".as_ref(), path.as_os_str()])?;
    let entry = ask_mime(&["query".as_ref(), "default".as_ref(), kind.as_ref()])?;
    let text = data_folders()
        .iter()
        .find_map(|folder| fs::read_to_string(folder.join("applications").join(&entry)).ok())?;
    name_in(&text).map(str::to_owned)
}

fn data_folders() -> Vec<PathBuf> {
    let own = std::env::var_os("XDG_DATA_HOME")
        .map(PathBuf::from)
        .or_else(|| Some(PathBuf::from(std::env::var_os("HOME")?).join(".local/share")));
    let shared = std::env::var_os("XDG_DATA_DIRS")
        .filter(|folders| !folders.is_empty())
        .unwrap_or_else(|| "/usr/local/share:/usr/share".into());
    own.into_iter()
        .chain(std::env::split_paths(&shared))
        .collect()
}

/// The name in a desktop entry, whose other parts are about what else the app can do.
fn name_in(entry: &str) -> Option<&str> {
    entry
        .lines()
        .skip_while(|line| line.trim() != "[Desktop Entry]")
        .skip(1)
        .take_while(|line| !line.starts_with('['))
        .find_map(|line| line.strip_prefix("Name="))
        .map(str::trim)
}

#[cfg(test)]
mod tests {
    #[test]
    fn an_entry_has_a_name() {
        let entry =
            "# x\n[Desktop Entry]\nName[de]=Musik\nName=Music\n[Desktop Action a]\nName=New";
        assert_eq!(super::name_in(entry), Some("Music"));
        assert_eq!(super::name_in("[Desktop Entry]\n[Other]\nName=New"), None);
    }
}
