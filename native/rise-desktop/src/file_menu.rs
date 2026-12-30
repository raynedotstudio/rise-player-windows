//! The player's items in the menu that Windows' file manager has for a file or a disc. On Linux and
//! macOS such items belong to how an app is packaged, and an app cannot add them by itself.

#[cfg(windows)]
#[path = "file_menu/server.rs"]
mod server;
#[cfg(windows)]
#[path = "file_menu/registry.rs"]
mod sys;

use serde::Deserialize;

/// What the items are gathered under.
#[cfg_attr(not(windows), allow(dead_code))]
const TITLE: &str = "Rise Metadata Manager";
#[cfg_attr(not(windows), allow(dead_code))]
const PLAY_DISC: &str = "Play with Rise Player";
/// What Windows calls each kind of disc, and how its address begins.
#[cfg_attr(not(windows), allow(dead_code))]
const DISCS: [(&str, &str); 3] = [("AudioCD", "cdda"), ("DVD", "dvd"), ("BluRay", "bd")];

/// What is in the menu of a media file.
#[derive(Debug, Clone, Default, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Menu {
    /// The program that does it.
    pub program: String,
    /// An icon file.
    pub icon: String,
    /// The extension that does all of this is there, and turned on.
    pub is_installed: bool,
    /// The listener wants it.
    pub is_shown: bool,
    pub shows_properties: bool,
    pub shows_convert: bool,
}

#[cfg_attr(not(windows), allow(dead_code))]
#[derive(Debug, PartialEq, Eq)]
struct Item {
    /// What it is called in the registry, which puts them in this order.
    name: &'static str,
    title: &'static str,
    /// What the program is started with, before the file.
    mode: &'static str,
    id: u128,
}

#[cfg_attr(not(windows), allow(dead_code))]
const PROPERTIES: Item = Item {
    name: "01_AmmProperties",
    title: "Edit metadata (Properties)",
    mode: "--amm-properties",
    id: 0x9C3F2A51_4D8B_4E6F_A023_7B4C5D6E7F80,
};
#[cfg_attr(not(windows), allow(dead_code))]
const SCRAPE: Item = Item {
    name: "02_AmmScrape",
    title: "Scrape",
    mode: "--amm-convert",
    id: 0xB6E1C7D2_4A3F_4B8E_9C05_2D7F8A9B0C13,
};
#[cfg_attr(not(windows), allow(dead_code))]
const CONVERT: Item = Item {
    name: "03_AmmConvert",
    title: "Convert to...",
    mode: "--amm-convert",
    id: 0xAD403B62_5E9C_4F70_B134_8C5D6E7F8091,
};

#[cfg_attr(not(windows), allow(dead_code))]
impl Menu {
    /// Each item, and whether it is there.
    fn items(&self) -> [(&'static Item, bool); 3] {
        let is_there = self.is_installed && self.is_shown && !self.program.is_empty();
        [
            (&PROPERTIES, is_there && self.shows_properties),
            (&SCRAPE, is_there && self.shows_convert),
            (&CONVERT, is_there && self.shows_convert),
        ]
    }

    fn has_items(&self) -> bool {
        self.items().iter().any(|(_, is_there)| *is_there)
    }
}

/// Puts the menu on every file with one of these endings, such as `.mp3`, or takes it away.
pub fn register(menu: &Menu, endings: &[&str]) -> Result<(), String> {
    #[cfg(windows)]
    return sys::register(sys::CLASSES, menu, endings).map_err(|error| crate::said(&error));
    #[cfg(not(windows))]
    {
        let _ = (menu, endings);
        Ok(())
    }
}

/// Has discs offer to be played with a program.
pub fn register_discs(program: &str) -> Result<(), String> {
    #[cfg(windows)]
    return sys::register_discs(sys::CLASSES, program).map_err(|error| crate::said(&error));
    #[cfg(not(windows))]
    {
        let _ = program;
        Ok(())
    }
}

/// Answers the file manager, which started the program to ask what is in the menu, until it has asked
/// nothing for a while. `is_media` says which files have it.
pub fn serve(menu: Menu, is_media: fn(&str) -> bool) -> Result<(), String> {
    #[cfg(windows)]
    return server::serve(menu, is_media).map_err(|error| crate::said(&error));
    #[cfg(not(windows))]
    {
        let _ = (menu, is_media);
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_listener_chooses_what_is_there() {
        let menu = Menu {
            program: "rise.exe".into(),
            icon: String::new(),
            is_installed: true,
            is_shown: true,
            shows_properties: false,
            shows_convert: true,
        };
        assert_eq!(menu.items().map(|(_, is)| is), [false, true, true]);
        assert!(menu.has_items());
        for nothing in [
            Menu {
                is_installed: false,
                ..menu.clone()
            },
            Menu {
                is_shown: false,
                ..menu.clone()
            },
            Menu {
                program: String::new(),
                ..menu.clone()
            },
            Menu {
                shows_convert: false,
                ..menu
            },
        ] {
            assert!(!nothing.has_items(), "{nothing:?}");
        }
    }
}
