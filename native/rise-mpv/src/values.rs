//! Parsing the string forms libmpv uses for property values.

/// Any finite number (offsets, delays), or `None`.
pub fn parse_finite(value: &str) -> Option<f64> {
    value.trim().parse::<f64>().ok().filter(|v| v.is_finite())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_finite_numbers_are_read() {
        assert_eq!(parse_finite(" 1.5 "), Some(1.5));
        assert_eq!(parse_finite("-0.25"), Some(-0.25));
        assert_eq!(parse_finite("NaN"), None);
        assert_eq!(parse_finite("no"), None);
    }
}
