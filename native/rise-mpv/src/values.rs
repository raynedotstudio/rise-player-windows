//! Parsing the string forms libmpv uses for property values.

/// mpv flags read as `yes`/`no` (or `1`/`0`); empty, `no` and `0` are off.
pub fn is_enabled(value: &str) -> bool {
    !matches!(value, "" | "no" | "0")
}

pub fn to_flag(enabled: bool) -> &'static str {
    if enabled {
        "yes"
    } else {
        "no"
    }
}

/// A finite number greater than zero (speeds, dimensions), or `None`.
pub fn parse_positive(value: &str) -> Option<f64> {
    parse_finite(value).filter(|v| *v > 0.0)
}

/// Any finite number (offsets, delays), or `None`.
pub fn parse_finite(value: &str) -> Option<f64> {
    value.trim().parse::<f64>().ok().filter(|v| v.is_finite())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn flags_and_numbers() {
        assert!(is_enabled("yes") && is_enabled("1"));
        assert!(!is_enabled("no") && !is_enabled("0") && !is_enabled(""));
        assert_eq!(parse_positive(" 1.5 "), Some(1.5));
        assert_eq!(parse_positive("-2"), None);
        assert_eq!(parse_positive("NaN"), None);
        assert_eq!(parse_finite("-0.25"), Some(-0.25));
        assert_eq!(to_flag(true), "yes");
    }
}
