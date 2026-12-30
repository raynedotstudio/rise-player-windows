//! The fonts installed on the computer.

use std::collections::{BTreeMap, BTreeSet};
use std::sync::OnceLock;

/// The families, by name, each with the weights its letters come in, from 100 to 999. They are read
/// once, as there can be many hundred. Empty when the system does not say.
pub fn installed() -> &'static BTreeMap<String, BTreeSet<u16>> {
    static FONTS: OnceLock<BTreeMap<String, BTreeSet<u16>>> = OnceLock::new();
    FONTS.get_or_init(|| {
        let mut fonts: BTreeMap<String, BTreeSet<u16>> = BTreeMap::new();
        for (family, weights) in sys::families() {
            let family = family.trim();
            // Those with a dot are the system's own, which it does not offer either.
            if !family.is_empty() && !family.starts_with('.') {
                let weights = weights.into_iter().filter(|w| (100..=999).contains(w));
                fonts.entry(family.to_owned()).or_default().extend(weights);
            }
        }
        fonts
    })
}

/// The names of the families, as they are listed.
pub fn families() -> Vec<&'static str> {
    let mut names: Vec<&str> = installed().keys().map(String::as_str).collect();
    names.sort_by_cached_key(|name| name.to_lowercase());
    names
}

/// The weights of a family. For one that is not known, those that every font can be drawn in.
pub fn weights(family: &str) -> Vec<u16> {
    // The player's own font, where none was chosen.
    let names = if family.trim().is_empty() {
        ["Segoe UI Variable", "Segoe UI"]
    } else {
        [family; 2]
    };
    let known = names.iter().find_map(|name| {
        let mut all = installed().iter();
        let found = all.find(|(known, _)| known.to_lowercase() == name.to_lowercase());
        found.map(|(_, weights)| weights)
    });
    match known {
        Some(weights) if !weights.is_empty() => weights.iter().copied().collect(),
        _ => vec![400, 700],
    }
}

#[cfg(windows)]
mod sys {
    use windows::core::{Result, HSTRING, PCWSTR};
    use windows::Win32::Foundation::BOOL;
    use windows::Win32::Globalization::GetUserDefaultLocaleName;
    use windows::Win32::Graphics::DirectWrite::{
        DWriteCreateFactory, IDWriteFactory, IDWriteFontFamily, IDWriteLocalizedStrings,
        DWRITE_FACTORY_TYPE_SHARED,
    };

    pub fn families() -> Vec<(String, Vec<u16>)> {
        all().unwrap_or_default()
    }

    fn all() -> Result<Vec<(String, Vec<u16>)>> {
        let mut language = [0_u16; 85];
        // SAFETY: the buffer is as long as the longest name.
        let length = unsafe { GetUserDefaultLocaleName(&mut language) };
        let length = usize::try_from(length).unwrap_or(0).saturating_sub(1);
        let language = HSTRING::from_wide(&language[..length])?;
        // SAFETY: a plain call; the interface is owned.
        let factory: IDWriteFactory = unsafe { DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED)? };
        let mut fonts = None;
        // SAFETY: the place for it is ours.
        unsafe { factory.GetSystemFontCollection(&mut fonts, false)? };
        let Some(fonts) = fonts else {
            return Ok(Vec::new());
        };
        // SAFETY: the collection is alive.
        let count = unsafe { fonts.GetFontFamilyCount() };
        // One that cannot be read is passed over.
        let read = (0..count).filter_map(|at| {
            // SAFETY: there are more than this many.
            let family = unsafe { fonts.GetFontFamily(at) }.ok()?;
            // SAFETY: the family is alive.
            let name = name_of(&unsafe { family.GetFamilyNames() }.ok()?, &language).ok()?;
            Some((name, weights_of(&family)))
        });
        Ok(read.collect())
    }

    fn weights_of(family: &IDWriteFontFamily) -> Vec<u16> {
        // SAFETY: the family is alive.
        let count = unsafe { family.GetFontCount() };
        let fonts = (0..count).filter_map(|at| {
            // SAFETY: there are more than this many, and the font is alive.
            let weight = unsafe { family.GetFont(at).ok()?.GetWeight() };
            u16::try_from(weight.0).ok()
        });
        fonts.collect()
    }

    /// The name in the listener's language, or else in English, or the first there is.
    fn name_of(names: &IDWriteLocalizedStrings, language: &HSTRING) -> Result<String> {
        let mut place = 0;
        for language in [language, &HSTRING::from("en-us")] {
            let (mut at, mut exists) = (0, BOOL(0));
            // SAFETY: the text is terminated, and the places are ours.
            unsafe { names.FindLocaleName(PCWSTR(language.as_ptr()), &mut at, &mut exists)? };
            if exists.as_bool() {
                place = at;
                break;
            }
        }
        // SAFETY: the names are alive.
        let length = unsafe { names.GetStringLength(place)? } as usize;
        let mut name = vec![0; length + 1];
        // SAFETY: there is room for the text and its end.
        unsafe { names.GetString(place, &mut name)? };
        Ok(String::from_utf16_lossy(&name[..length]))
    }
}

#[cfg(target_os = "macos")]
mod sys {
    use objc2::msg_send;
    use objc2::rc::Retained;
    use objc2::runtime::{AnyClass, AnyObject};
    use objc2_foundation::{NSArray, NSNumber, NSString};

    #[link(name = "AppKit", kind = "framework")]
    extern "C" {}

    pub fn families() -> Vec<(String, Vec<u16>)> {
        let Some(class) = AnyClass::get(c"NSFontManager") else {
            return Vec::new();
        };
        // SAFETY: these are the selectors and types that AppKit documents.
        unsafe {
            let manager: Retained<AnyObject> = msg_send![class, sharedFontManager];
            let names: Retained<NSArray<NSString>> = msg_send![&*manager, availableFontFamilies];
            let families = names.iter().map(|name| {
                let members: Option<Retained<NSArray<NSArray<AnyObject>>>> =
                    msg_send![&*manager, availableMembersOfFontFamily: &*name];
                // Of each: its name, its style, its weight and its traits.
                let weights = members
                    .iter()
                    .flat_map(|all| all.iter())
                    .filter_map(|member| {
                        if member.count() < 3 {
                            return None;
                        }
                        let weight = member.objectAtIndex(2).downcast::<NSNumber>().ok()?;
                        Some(super::weight_of_mac(weight.as_i64()))
                    });
                (name.to_string(), weights.collect())
            });
            families.collect()
        }
    }
}

/// `AppKit` counts weights from 1 to 14, where 5 is normal and 9 is bold.
#[cfg_attr(not(target_os = "macos"), allow(dead_code))]
fn weight_of_mac(weight: i64) -> u16 {
    match weight {
        ..=2 => 100,
        3 => 200,
        4 => 300,
        5 => 400,
        6 => 500,
        7 | 8 => 600,
        9 => 700,
        10 | 11 => 800,
        _ => 900,
    }
}

#[cfg(not(any(windows, target_os = "macos")))]
mod sys {
    pub fn families() -> Vec<(String, Vec<u16>)> {
        let list = crate::unix::run("fc-list", &["--format", "%{family}\t%{weight}\n"]);
        super::listed(&String::from_utf8_lossy(&list.unwrap_or_default()))
    }
}

/// Reads what `fc-list` wrote: the names of a family, of which the first is the main one, and its
/// weight, or the least and the most of one that can be drawn in any.
#[cfg_attr(any(windows, target_os = "macos"), allow(dead_code))]
fn listed(list: &str) -> Vec<(String, Vec<u16>)> {
    // As fontconfig counts them, and as everybody else does.
    const WEIGHTS: [(f64, u16); 11] = [
        (0.0, 100),
        (40.0, 200),
        (50.0, 300),
        (55.0, 350),
        (80.0, 400),
        (100.0, 500),
        (180.0, 600),
        (200.0, 700),
        (205.0, 800),
        (210.0, 900),
        (215.0, 950),
    ];
    let lines = list.lines().filter_map(|line| line.split_once('\t'));
    lines
        .map(|(names, weight)| {
            let name = names
                .split(',')
                .next()
                .unwrap_or_default()
                .replace('\\', "");
            let mut ends = weight
                .trim_matches(['[', ']'])
                .split(' ')
                .filter_map(|end| end.parse::<f64>().ok());
            let least = ends.next().unwrap_or(80.0);
            let most = ends.next().unwrap_or(least);
            let within = WEIGHTS.iter().filter(|(at, _)| (least..=most).contains(at));
            (name, within.map(|(_, weight)| *weight).collect())
        })
        .collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn what_fontconfig_lists_is_read() {
        let list = "DejaVu Sans,DejaVu Sans Condensed\t200\nInter\t[80 200]\nPlain\t\n";
        assert_eq!(
            listed(list),
            [
                ("DejaVu Sans".to_owned(), vec![700]),
                ("Inter".to_owned(), vec![400, 500, 600, 700]),
                ("Plain".to_owned(), vec![400]),
            ]
        );
        assert_eq!((weight_of_mac(5), weight_of_mac(9)), (400, 700));
    }

    #[test]
    fn a_family_nobody_knows_can_be_normal_or_bold() {
        assert_eq!(weights("No such font at all"), [400, 700]);
    }

    #[cfg(windows)]
    #[test]
    fn windows_has_its_own_fonts() {
        assert!(families().contains(&"Arial"));
        let bold = weights("arial");
        assert!(bold.contains(&400) && bold.contains(&700), "{bold:?}");
        assert!(!weights("").is_empty());
    }
}
