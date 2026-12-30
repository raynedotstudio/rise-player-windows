use windows::core::{Result, HSTRING};
use windows::Win32::Foundation::ERROR_FILE_NOT_FOUND;
use windows::Win32::System::Registry::{
    RegDeleteTreeW, RegSetKeyValueW, HKEY_CURRENT_USER, REG_SZ,
};
use windows::Win32::UI::Shell::{SHChangeNotify, SHCNE_ASSOCCHANGED, SHCNF_IDLIST};

use super::{Menu, DISCS, PLAY_DISC, TITLE};

/// Where Windows looks for what the user's own programs do.
pub(super) const CLASSES: &str = r"Software\Classes";
const MENU: &str = "RiseMediaSuite";

pub(super) fn register(classes: &str, menu: &Menu, endings: &[&str]) -> Result<()> {
    for ending in endings {
        let key = format!(r"{classes}\SystemFileAssociations\{ending}\shell\{MENU}");
        if menu.has_items() {
            write(&key, menu)?;
        } else {
            remove(&key)?;
        }
    }
    // SAFETY: a plain call, with which menus change at once.
    unsafe { SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, None, None) };
    Ok(())
}

fn write(key: &str, menu: &Menu) -> Result<()> {
    set(key, "MUIVerb", TITLE)?;
    set(key, "Icon", &format!("\"{}\",0", menu.icon))?;
    set(key, "SubCommands", "")?;
    for (item, is_there) in menu.items() {
        let key = format!(r"{key}\shell\{}", item.name);
        if is_there {
            set(&key, "", item.title)?;
            let command = format!("\"{}\" {} \"%1\"", menu.program, item.mode);
            set(&format!(r"{key}\command"), "", &command)?;
        } else {
            remove(&key)?;
        }
    }
    Ok(())
}

pub(super) fn register_discs(classes: &str, program: &str) -> Result<()> {
    for (kind, scheme) in DISCS {
        let key = format!(r"{classes}\{kind}\shell\PlayWithRise");
        set(&key, "", PLAY_DISC)?;
        set(&key, "Icon", &format!("\"{program}\",0"))?;
        let command = format!("\"{program}\" \"{scheme}://?device=%1\"");
        set(&format!(r"{key}\command"), "", &command)?;
    }
    Ok(())
}

/// Writes a text, in a key that is made when it is not there. Without a name it is the key's own.
fn set(key: &str, name: &str, text: &str) -> Result<()> {
    let ended: Vec<u16> = text.encode_utf16().chain([0]).collect();
    let bytes = std::mem::size_of_val(&*ended) as u32;
    // SAFETY: the text lives through the call, and is as long as is said.
    unsafe {
        RegSetKeyValueW(
            HKEY_CURRENT_USER,
            &HSTRING::from(key),
            &HSTRING::from(name),
            REG_SZ.0,
            Some(ended.as_ptr().cast()),
            bytes,
        )
    }
    .ok()
}

fn remove(key: &str) -> Result<()> {
    // SAFETY: a plain call.
    let gone = unsafe { RegDeleteTreeW(HKEY_CURRENT_USER, &HSTRING::from(key)) };
    if gone == ERROR_FILE_NOT_FOUND {
        return Ok(());
    }
    gone.ok()
}

#[cfg(test)]
mod tests {
    use super::*;
    use windows::Win32::System::Registry::{RegGetValueW, RRF_RT_REG_SZ};

    fn read(key: &str, name: &str) -> Option<String> {
        let mut text = [0u16; 400];
        let mut bytes = std::mem::size_of_val(&text) as u32;
        // SAFETY: there is room for as much as is said.
        unsafe {
            RegGetValueW(
                HKEY_CURRENT_USER,
                &HSTRING::from(key),
                &HSTRING::from(name),
                RRF_RT_REG_SZ,
                None,
                Some(text.as_mut_ptr().cast()),
                Some(&mut bytes),
            )
        }
        .ok()
        .ok()?;
        Some(String::from_utf16_lossy(&text[..bytes as usize / 2 - 1]))
    }

    #[test]
    fn a_menu_is_written_changed_and_removed() {
        // A place of its own, which Windows does not look at.
        let classes = format!(r"Software\RisePlayerTest-{}", std::process::id());
        let mut menu = Menu {
            program: r"C:\Rise Player\rise.exe".into(),
            icon: r"C:\a.ico".into(),
            is_installed: true,
            is_shown: true,
            shows_properties: true,
            shows_convert: true,
        };
        let key = format!(r"{classes}\SystemFileAssociations\.mp3\shell\RiseMediaSuite");
        let properties = format!(r"{key}\shell\01_AmmProperties");
        register(&classes, &menu, &[".mp3"]).expect("written");
        assert_eq!(read(&key, "MUIVerb").as_deref(), Some(TITLE));
        assert_eq!(read(&key, "SubCommands").as_deref(), Some(""));
        assert_eq!(read(&key, "Icon").as_deref(), Some(r#""C:\a.ico",0"#));
        assert_eq!(
            read(&format!(r"{properties}\command"), "").as_deref(),
            Some(r#""C:\Rise Player\rise.exe" --amm-properties "%1""#)
        );

        menu.shows_properties = false;
        register(&classes, &menu, &[".mp3"]).expect("changed");
        assert_eq!(read(&properties, ""), None);
        assert!(read(&format!(r"{key}\shell\02_AmmScrape"), "").is_some());

        menu.is_installed = false;
        register(&classes, &menu, &[".mp3"]).expect("removed");
        register(&classes, &menu, &[".mp3"]).expect("nothing to remove");
        assert_eq!(read(&key, "MUIVerb"), None);

        register_discs(&classes, "rise.exe").expect("written");
        assert_eq!(
            read(&format!(r"{classes}\DVD\shell\PlayWithRise\command"), "").as_deref(),
            Some(r#""rise.exe" "dvd://?device=%1""#)
        );
        remove(&classes).expect("tidied up");
    }
}
