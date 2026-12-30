//! The country the user has set the computer up for.

/// As two letters, such as `GB`; empty when it is not known.
pub fn region() -> String {
    sys::locale()
        .and_then(|name| region_of(&name))
        .unwrap_or_default()
}

/// The country in the name of a locale, such as `en-GB`, `zh-Hant-TW` or `en_GB.UTF-8`.
fn region_of(locale: &str) -> Option<String> {
    let name = locale.split(['.', '@']).next()?;
    let mut parts = name.split(['-', '_']).skip(1);
    let country =
        parts.find(|part| part.len() == 2 && part.bytes().all(|c| c.is_ascii_alphabetic()))?;
    Some(country.to_ascii_uppercase())
}

#[cfg(windows)]
mod sys {
    use windows::Win32::Globalization::GetUserDefaultLocaleName;

    pub fn locale() -> Option<String> {
        // LOCALE_NAME_MAX_LENGTH
        let mut name = [0; 85];
        // SAFETY: the function writes no more than the buffer holds.
        let written = unsafe { GetUserDefaultLocaleName(&mut name) };
        let written = usize::try_from(written).ok()?.checked_sub(1)?;
        String::from_utf16(&name[..written]).ok()
    }
}

#[cfg(target_os = "macos")]
mod sys {
    pub fn locale() -> Option<String> {
        // An app that was not started from a terminal has no `LANG`.
        let mut ask = std::process::Command::new("/usr/bin/defaults");
        let answer = ask.args(["read", "-g", "AppleLocale"]).output().ok()?;
        let name = String::from_utf8(answer.stdout).ok()?;
        Some(name.trim().to_owned())
    }
}

#[cfg(not(any(windows, target_os = "macos")))]
mod sys {
    pub fn locale() -> Option<String> {
        let names = ["LC_ALL", "LC_MEASUREMENT", "LANG"];
        let mut found = names
            .into_iter()
            .filter_map(|name| std::env::var(name).ok());
        found.find(|name| !name.is_empty())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_locale_names_a_country() {
        let of = |name| region_of(name).unwrap_or_default();
        assert_eq!(of("en-GB"), "GB");
        assert_eq!(of("zh-Hant-tw"), "TW");
        assert_eq!(of("en_US.UTF-8"), "US");
        assert_eq!(of("de_AT@euro"), "AT");
        assert_eq!(of("C.UTF-8"), "");
        assert_eq!(of("fr"), "");
        assert_eq!(of("es-419"), "");
    }

    #[test]
    #[cfg(windows)]
    fn this_computer_is_set_up_for_one() {
        assert!(sys::locale().is_some_and(|name| !name.is_empty()));
    }
}
