#[repr(u8)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RepeatMode {
    Off = 0,
    All = 1,
    One = 2,
}

#[repr(u8)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum VideoFitMode {
    Fit = 0,
    Fill = 1,
    Height = 2,
    Width = 3,
    Stretch = 4,
    Original = 5,
}

/// mpv reports flags as "yes"/"no" or "1"/"0"; anything else empty or "no" is off.
#[inline]
pub fn mpv_is_enabled(value: &str) -> bool {
    !value.is_empty() && value != "no" && value != "0"
}

#[inline]
pub fn mpv_to_flag(enabled: bool) -> &'static str {
    if enabled { "yes" } else { "no" }
}

/// Accepts only finite, positive numbers, which is what speed and dimension properties need.
#[inline]
pub fn mpv_parse_positive(value: &str) -> f64 {
    match value.trim().parse::<f64>() {
        Ok(v) if v.is_finite() && v > 0.0 => v,
        _ => 0.0,
    }
}

/// Parses any finite number, used for timing offsets where zero and negatives are valid.
#[inline]
pub fn mpv_try_parse_finite(value: &str) -> Option<f64> {
    match value.trim().parse::<f64>() {
        Ok(v) if v.is_finite() => Some(v),
        _ => None,
    }
}

/// Off goes to All when the queue has more than one track, otherwise straight to One.
#[inline]
pub fn next_repeat_mode(current: RepeatMode, queue_has_multiple: bool) -> RepeatMode {
    match current {
        RepeatMode::Off => {
            if queue_has_multiple {
                RepeatMode::All
            } else {
                RepeatMode::One
            }
        }
        RepeatMode::All => RepeatMode::One,
        RepeatMode::One => RepeatMode::Off,
    }
}

/// Fill and Fit are the two modes the toggle switches between.
#[inline]
pub fn toggled_fit_mode(current: VideoFitMode) -> VideoFitMode {
    if current == VideoFitMode::Fill {
        VideoFitMode::Fit
    } else {
        VideoFitMode::Fill
    }
}

/// Builds the mpv video filter string from colour adjustments (`key=value`) and deinterlace.
pub fn build_video_filter_chain(adjustments: &[(&str, f64)], deinterlace: bool) -> String {
    let mut eq_parts = Vec::new();
    for &(key, val) in adjustments {
        if val != 0.0 && val.is_finite() {
            eq_parts.push(format!("{key}={val:.2}"));
        }
    }

    let mut filters = Vec::new();
    if !eq_parts.is_empty() {
        filters.push(format!("eq={}", eq_parts.join(":")));
    }
    if deinterlace {
        filters.push("yadif".to_owned());
    }
    filters.join(",")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn mpv_flags_and_numbers() {
        assert!(mpv_is_enabled("yes"));
        assert!(mpv_is_enabled("1"));
        assert!(!mpv_is_enabled("no"));
        assert!(!mpv_is_enabled("0"));
        assert!(!mpv_is_enabled(""));
        assert_eq!(mpv_parse_positive("1.5"), 1.5);
        assert_eq!(mpv_parse_positive("-2"), 0.0);
        assert_eq!(mpv_parse_positive("NaN"), 0.0);
        assert_eq!(mpv_try_parse_finite("-0.25"), Some(-0.25));
    }

    #[test]
    fn filter_chain_and_modes() {
        assert_eq!(
            build_video_filter_chain(&[("brightness", 0.0), ("contrast", 1.25)], true),
            "eq=contrast=1.25,yadif"
        );
        assert_eq!(next_repeat_mode(RepeatMode::Off, true), RepeatMode::All);
        assert_eq!(next_repeat_mode(RepeatMode::Off, false), RepeatMode::One);
        assert_eq!(toggled_fit_mode(VideoFitMode::Fill), VideoFitMode::Fit);
    }
}
