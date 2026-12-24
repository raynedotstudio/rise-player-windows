//! How subtitles look, as the settings hold it and as mpv takes it.

use serde::Deserialize;

/// Colours are `#RRGGBB`. What is not here is only for a shell that draws the text itself.
#[derive(Debug, Clone, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Style {
    pub font_size: i32,
    pub text_colour: String,
    pub outline: bool,
    pub outline_colour: String,
    pub outline_size: i32,
    pub shadow_depth: i32,
    pub background: bool,
    pub background_colour: String,
    /// A percentage.
    pub background_opacity: u8,
    pub bottom_margin: i32,
}

impl Style {
    /// The mpv properties to set for this look, and what to.
    #[allow(clippy::cast_possible_truncation, clippy::cast_sign_loss)] // At most 255.
    pub fn mpv_properties(&self) -> [(&'static str, String); 8] {
        let opacity = f64::from(self.background_opacity.min(100)) * 255.0 / 100.0;
        let (border, background) = if self.background {
            let alpha = opacity.round_ties_even() as u8;
            ("opaque-box", mpv_colour(&self.background_colour, alpha))
        } else {
            ("outline-and-shadow", mpv_colour("#000000", 0))
        };
        let outline = if self.outline { self.outline_size } else { 0 };
        [
            ("sub-font-size", self.font_size.to_string()),
            ("sub-color", mpv_colour(&self.text_colour, 255)),
            ("sub-border-style", border.to_owned()),
            ("sub-border-size", outline.to_string()),
            ("sub-border-color", mpv_colour(&self.outline_colour, 255)),
            ("sub-shadow-offset", self.shadow_depth.to_string()),
            ("sub-back-color", background),
            ("sub-margin-y", self.bottom_margin.to_string()),
        ]
    }
}

/// mpv puts the opacity first: `#AARRGGBB`.
fn mpv_colour(rgb: &str, alpha: u8) -> String {
    format!("#{alpha:02X}{}", rgb.trim_start_matches('#'))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_look_becomes_mpv_properties() {
        let mut style = Style {
            font_size: 55,
            text_colour: "#FFEEDD".into(),
            outline: false,
            outline_colour: "#010203".into(),
            outline_size: 3,
            shadow_depth: 2,
            background: true,
            background_colour: "#102030".into(),
            background_opacity: 75,
            bottom_margin: 22,
        };
        let value = |style: &Style, name: &str| {
            let all = style.mpv_properties();
            all.iter()
                .find(|(n, _)| *n == name)
                .map(|(_, v)| v.clone())
                .expect(name)
        };
        assert_eq!(value(&style, "sub-color"), "#FFFFEEDD");
        assert_eq!(value(&style, "sub-back-color"), "#BF102030");
        assert_eq!(value(&style, "sub-border-style"), "opaque-box");
        assert_eq!(value(&style, "sub-border-size"), "0");
        style.background = false;
        style.outline = true;
        assert_eq!(value(&style, "sub-back-color"), "#00000000");
        assert_eq!(value(&style, "sub-border-style"), "outline-and-shadow");
        assert_eq!(value(&style, "sub-border-size"), "3");
    }
}
