//! The mpv video filter string for the user's colour and deinterlace settings.

/// Adjustments (brightness, contrast and so on, by mpv's names) become an `eq` filter, leaving out
/// any that are zero. Deinterlacing is appended as `yadif`.
pub fn video_filters(adjustments: &[(String, f64)], deinterlace: bool) -> String {
    let changed: Vec<String> = adjustments
        .iter()
        .filter(|(_, value)| *value != 0.0)
        .map(|(name, value)| format!("{name}={value:.2}"))
        .collect();
    let eq = (!changed.is_empty()).then(|| format!("eq={}", changed.join(":")));
    eq.into_iter()
        .chain(deinterlace.then(|| "yadif".to_owned()))
        .collect::<Vec<_>>()
        .join(",")
}

#[cfg(test)]
mod tests {
    use super::video_filters;

    #[test]
    fn zero_adjustments_are_left_out() {
        let set = |name: &str, value| (name.to_owned(), value);
        assert_eq!(video_filters(&[set("contrast", 0.0)], false), "");
        assert_eq!(
            video_filters(
                &[
                    set("contrast", 1.1),
                    set("gamma", 0.0),
                    set("brightness", -0.05)
                ],
                true
            ),
            "eq=contrast=1.10:brightness=-0.05,yadif"
        );
    }
}
