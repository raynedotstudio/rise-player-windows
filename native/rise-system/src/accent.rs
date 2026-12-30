//! The accent colour the user chose for the whole computer.

use rise_core::colour::{accent_shades, AccentShades, Colour};

/// The colour and its shades. `None` when the system has none.
pub fn chosen() -> Option<(Colour, AccentShades)> {
    sys::chosen()
}

#[cfg(windows)]
mod sys {
    use rise_core::colour::{AccentShades, Colour};
    use rise_core::imaging::Rgb;
    use windows::UI::ViewManagement::{UIColorType, UISettings};

    /// Windows has shades of its own.
    pub fn chosen() -> Option<(Colour, AccentShades)> {
        let settings = UISettings::new().ok()?;
        let of = |kind| {
            let it = settings.GetColorValue(kind).ok()?;
            let (r, g, b) = (it.R, it.G, it.B);
            Some(Colour(Rgb { r, g, b }))
        };
        let shades = AccentShades {
            light1: of(UIColorType::AccentLight1)?,
            light2: of(UIColorType::AccentLight2)?,
            light3: of(UIColorType::AccentLight3)?,
            dark1: of(UIColorType::AccentDark1)?,
            dark2: of(UIColorType::AccentDark2)?,
            dark3: of(UIColorType::AccentDark3)?,
        };
        Some((of(UIColorType::Accent)?, shades))
    }
}

#[cfg(not(windows))]
mod sys {
    use rise_core::colour::{AccentShades, Colour};

    #[cfg(target_os = "macos")]
    fn colour() -> Option<Colour> {
        // There is no such setting while it is the usual one.
        let number = crate::unix::run("defaults", &["read", "-g", "AppleAccentColor"]);
        super::of_mac(&String::from_utf8_lossy(&number.unwrap_or_default()))
    }

    #[cfg(not(target_os = "macos"))]
    fn colour() -> Option<Colour> {
        let answer = crate::unix::run(
            "gdbus",
            &[
                "call",
                "--session",
                "--timeout=2",
                "--dest=org.freedesktop.portal.Desktop",
                "--object-path=/org/freedesktop/portal/desktop",
                "--method=org.freedesktop.portal.Settings.ReadOne",
                "org.freedesktop.appearance",
                "accent-color",
            ],
        )?;
        super::of_portal(&String::from_utf8_lossy(&answer))
    }

    pub fn chosen() -> Option<(Colour, AccentShades)> {
        colour().map(super::with_shades)
    }
}

#[cfg_attr(windows, allow(dead_code))]
fn with_shades(colour: Colour) -> (Colour, AccentShades) {
    (colour, accent_shades(colour.0))
}

/// The colours macOS lets one choose from, by number.
#[cfg_attr(not(target_os = "macos"), allow(dead_code))]
fn of_mac(number: &str) -> Option<Colour> {
    let colour: u32 = match number.trim() {
        "-1" => 0x8C_8C_8C,
        "0" => 0xFF_52_57,
        "1" => 0xF7_82_1B,
        "2" => 0xFF_C6_00,
        "3" => 0x62_BA_46,
        "" | "4" => 0x00_7A_FF,
        "5" => 0xA5_50_A7,
        "6" => 0xF7_4F_9E,
        _ => return None,
    };
    Some(Colour::from(colour))
}

/// Reads an answer such as `(<(0.2, 0.52, 0.89)>,)`. Parts outside 0 to 1 mean that none was chosen.
#[cfg_attr(any(windows, target_os = "macos"), allow(dead_code))]
fn of_portal(answer: &str) -> Option<Colour> {
    let parts: Vec<f64> = answer
        .split(|c: char| !(c.is_ascii_digit() || ".-e".contains(c)))
        .filter_map(|part| part.parse().ok())
        .collect();
    let [r, g, b] = parts[..] else { return None };
    let part = |value: f64| {
        let is_colour = (0.0..=1.0).contains(&value);
        is_colour.then(|| (value * 255.0).round() as u32)
    };
    Some(Colour::from(part(r)? << 16 | part(g)? << 8 | part(b)?))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn what_linux_and_macos_say_is_read() {
        assert_eq!(
            of_portal("(<(1.0, 0.5, 0)>,)\n"),
            Some(Colour::from(0xFF_80_00))
        );
        assert_eq!(of_portal("(<(-1.0, -1.0, -1.0)>,)"), None);
        assert_eq!(of_portal(""), None);
        assert_eq!(of_mac("0\n"), Some(Colour::from(0xFF_52_57)));
        assert_eq!(of_mac(""), of_mac("4"));
        assert_eq!(of_mac("9"), None);
        let (colour, shades) = with_shades(Colour::from(0x33_66_99));
        assert_eq!(shades, accent_shades(colour.0));
    }

    #[test]
    #[cfg(windows)]
    fn windows_has_one() {
        assert!(chosen().is_some());
    }
}
