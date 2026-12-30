//! Text rules shared by the matching and parsing code: how names from different sources are
//! compared, and small conversions service responses need. Culture-independent.

use percent_encoding::{percent_decode_str, utf8_percent_encode, AsciiSet, NON_ALPHANUMERIC};
use regex::Regex;
use serde::Serialize;
use std::cmp::Ordering;
use std::sync::LazyLock;
use unicode_normalization::char::is_combining_mark;
use unicode_normalization::UnicodeNormalization;

/// Everything but the RFC 3986 unreserved characters.
const COMPONENT: &AsciiSet = &NON_ALPHANUMERIC
    .remove(b'-')
    .remove(b'_')
    .remove(b'.')
    .remove(b'~');

/// Compiles a pattern that is part of the program.
pub(crate) fn pattern(source: &str) -> Regex {
    Regex::new(source).expect("built-in patterns are valid")
}

pub(crate) fn is_blank(text: &str) -> bool {
    text.trim().is_empty()
}

/// `text` unless it is blank.
pub(crate) fn filled(text: &str) -> Option<&str> {
    (!is_blank(text)).then_some(text)
}

pub(crate) fn owned(text: &str) -> Option<String> {
    filled(text).map(str::to_owned)
}

fn single(mut mapped: impl Iterator<Item = char>, original: char) -> char {
    match (mapped.next(), mapped.next()) {
        (Some(one), None) => one,
        // A character that grows when its case changes ("ß") stays as it is, so lengths never change.
        _ => original,
    }
}

/// The form of `text` in which names that differ only in case are equal.
pub(crate) fn case_key(text: &str) -> String {
    text.chars().map(|c| single(c.to_uppercase(), c)).collect()
}

/// Puts names in the order they are looked for: accents and case only decide between names that are
/// otherwise the same.
pub(crate) fn compare_names(a: &str, b: &str) -> Ordering {
    let plain = |text: &str| -> String {
        let letters = text.nfd().filter(|c| !is_combining_mark(*c));
        letters.map(|c| single(c.to_uppercase(), c)).collect()
    };
    plain(a)
        .cmp(&plain(b))
        .then_with(|| case_key(a).cmp(&case_key(b)))
}

/// Whether two texts are the same apart from case.
pub(crate) fn same_ignoring_case(a: &str, b: &str) -> bool {
    a.chars()
        .map(|c| single(c.to_uppercase(), c))
        .eq(b.chars().map(|c| single(c.to_uppercase(), c)))
}

pub(crate) fn contains_ignoring_case(text: &str, part: &str) -> bool {
    case_key(text).contains(&case_key(part))
}

pub(crate) fn ends_with_ignoring_case(text: &str, end: &str) -> bool {
    case_key(text).ends_with(&case_key(end))
}

pub(crate) fn lower(text: &str) -> String {
    text.chars().map(|c| single(c.to_lowercase(), c)).collect()
}

/// Lowercase letters and digits only: names from different sources differ in case, spacing and
/// punctuation, and these decide a match.
pub fn match_key(text: &str) -> String {
    text.chars()
        .filter(|c| c.is_alphanumeric())
        .map(|c| single(c.to_lowercase(), c))
        .collect()
}

/// Lowercase words of letters and digits, without accents. `joiners` are dropped without ending a
/// word, as the apostrophe in "don't" may be.
pub(crate) fn words(text: &str, joiners: &[char]) -> Vec<String> {
    let mut plain = String::with_capacity(text.len());
    for c in text.nfd() {
        if is_combining_mark(c) || joiners.contains(&c) {
            continue;
        }
        plain.push(if c.is_alphanumeric() {
            single(c.to_lowercase(), c)
        } else {
            ' '
        });
    }
    plain.split_whitespace().map(str::to_owned).collect()
}

/// Percent-encodes `text` for use as one part of a URL.
pub fn encode_component(text: &str) -> String {
    utf8_percent_encode(text, COMPONENT).to_string()
}

pub(crate) fn decode_component(text: &str) -> String {
    percent_decode_str(text).decode_utf8_lossy().into_owned()
}

/// The year a date text starts with; 0 when it does not start with one.
pub(crate) fn year_of(date: &str) -> u32 {
    date.get(..4)
        .filter(|year| year.bytes().all(|b| b.is_ascii_digit()))
        .and_then(|year| year.parse().ok())
        .unwrap_or(0)
}

static TAG: LazyLock<Regex> = LazyLock::new(|| pattern("<[^>]+>"));

pub(crate) fn strip_tags(html: &str) -> String {
    TAG.replace_all(html, "").into_owned()
}

/// A piece of a biography, in one style.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct StyledText {
    pub text: String,
    pub is_bold: bool,
    pub is_italic: bool,
    /// A line ends here, and there is no text.
    pub is_line_break: bool,
}

static STYLE_TAG: LazyLock<Regex> = LazyLock::new(|| pattern(r"(?i)<(/?)(b|i|br)\s*/?>"));

/// Reads a biography as services write it, with `<b>`, `<i>` and `<br>` tags.
pub fn styled(html: &str) -> Vec<StyledText> {
    let mut parts = Vec::new();
    let (mut is_bold, mut is_italic, mut at) = (false, false, 0);
    let mut add = |text: &str, is_bold, is_italic, is_line_break| {
        if is_line_break || !text.is_empty() {
            parts.push(StyledText {
                text: decode_html(text),
                is_bold,
                is_italic,
                is_line_break,
            });
        }
    };
    for tag in STYLE_TAG.captures_iter(html) {
        let (Some(whole), Some(slash), Some(name)) = (tag.get(0), tag.get(1), tag.get(2)) else {
            continue;
        };
        add(&html[at..whole.start()], is_bold, is_italic, false);
        at = whole.end();
        let opens = slash.is_empty();
        match name.as_str().to_ascii_lowercase().as_str() {
            "b" => is_bold = opens,
            "i" => is_italic = opens,
            _ => add("", false, false, true),
        }
    }
    add(&html[at..], is_bold, is_italic, false);
    parts
}

/// Replaces HTML character references. One that is not known is left as written.
pub(crate) fn decode_html(text: &str) -> String {
    let mut out = String::with_capacity(text.len());
    let mut rest = text;
    while let Some(start) = rest.find('&') {
        out.push_str(&rest[..start]);
        rest = &rest[start..];
        let decoded = rest[1..].find([';', '&']).and_then(|end| {
            let name = &rest[1..=end];
            rest[1 + end..]
                .starts_with(';')
                .then(|| decode_reference(name))
                .flatten()
                .map(|value| (value, end + 2))
        });
        if let Some((value, length)) = decoded {
            out.push_str(&value);
            rest = &rest[length..];
        } else {
            out.push('&');
            rest = &rest[1..];
        }
    }
    out.push_str(rest);
    out
}

fn decode_reference(name: &str) -> Option<String> {
    let Some(number) = name.strip_prefix('#') else {
        return quick_xml::escape::resolve_html5_entity(name).map(str::to_owned);
    };
    let code = match number.strip_prefix(['x', 'X']) {
        Some(hex) => u32::from_str_radix(hex, 16).ok()?,
        None => number.parse().ok()?,
    };
    char::from_u32(code)
        .filter(|&c| c != '\0')
        .map(String::from)
}

/// Unix milliseconds of an ISO 8601 date or date and time; UTC when it names no offset, and 0 when
/// it is not one.
pub(crate) fn time_ms(text: &str) -> i64 {
    static TIME: LazyLock<Regex> = LazyLock::new(|| {
        pattern(
            r"^([0-9]{4})-([0-9]{2})-([0-9]{2})(?:[Tt ]([0-9]{2}):([0-9]{2})(?::([0-9]{2})(?:\.([0-9]+))?)?\s*(?:[Zz]|([+-])([0-9]{2}):?([0-9]{2}))?)?$",
        )
    });
    let Some(parts) = TIME.captures(text.trim()) else {
        return 0;
    };
    let number = |index: usize| -> i64 {
        parts
            .get(index)
            .and_then(|part| part.as_str().parse().ok())
            .unwrap_or(0)
    };
    let (year, month, day) = (number(1), number(2), number(3));
    let (hour, minute, second) = (number(4), number(5), number(6));
    if !(1..=12).contains(&month)
        || !(1..=31).contains(&day)
        || hour > 23
        || minute > 59
        || second > 59
    {
        return 0;
    }
    let millis = parts.get(7).map_or(0, |fraction| {
        format!("{:0<3}", fraction.as_str())[..3]
            .parse()
            .unwrap_or(0)
    });
    let offset = (number(9) * 60 + number(10))
        * if parts.get(8).is_some_and(|s| s.as_str() == "-") {
            -1
        } else {
            1
        };
    let minutes = days_from_epoch(year, month, day) * 24 * 60 + hour * 60 + minute - offset;
    (minutes * 60 + second) * 1000 + millis
}

/// Days from 1970-01-01 in the proleptic Gregorian calendar.
fn days_from_epoch(year: i64, month: i64, day: i64) -> i64 {
    // Years are counted from March, so the leap day is the last of its year.
    let year = if month <= 2 { year - 1 } else { year };
    let era = year.div_euclid(400);
    let year_of_era = year.rem_euclid(400);
    let day_of_year = (153 * ((month + 9) % 12) + 2) / 5 + day - 1;
    era * 146_097 + year_of_era * 365 + year_of_era / 4 - year_of_era / 100 + day_of_year - 719_468
}

/// The ISO 8601 text of a time in Unix milliseconds, in UTC.
pub(crate) fn format_time(ms: i64) -> String {
    let days = ms.div_euclid(86_400_000);
    let of_day = ms.rem_euclid(86_400_000);
    // The reverse of `days_from_epoch`: years are counted from March.
    let since = days + 719_468;
    let era = since.div_euclid(146_097);
    let day_of_era = since.rem_euclid(146_097);
    let year_of_era =
        (day_of_era - day_of_era / 1460 + day_of_era / 36_524 - day_of_era / 146_096) / 365;
    let day_of_year = day_of_era - (365 * year_of_era + year_of_era / 4 - year_of_era / 100);
    let from_march = (5 * day_of_year + 2) / 153;
    let day = day_of_year - (153 * from_march + 2) / 5 + 1;
    let month = if from_march < 10 {
        from_march + 3
    } else {
        from_march - 9
    };
    let year = era * 400 + year_of_era + i64::from(month <= 2);
    format!(
        "{year:04}-{month:02}-{day:02}T{:02}:{:02}:{:02}.{:03}+00:00",
        of_day / 3_600_000,
        of_day / 60_000 % 60,
        of_day / 1000 % 60,
        of_day % 1000
    )
}

const BASE64: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

pub fn encode_base64(bytes: &[u8]) -> String {
    let mut out = String::with_capacity(bytes.len().div_ceil(3) * 4);
    for chunk in bytes.chunks(3) {
        let byte = |place: usize| u32::from(chunk.get(place).copied().unwrap_or(0));
        let bits = byte(0) << 16 | byte(1) << 8 | byte(2);
        for place in 0..4 {
            let digit = BASE64[(bits >> (18 - 6 * place) & 63) as usize];
            out.push(if place > chunk.len() {
                '='
            } else {
                digit.into()
            });
        }
    }
    out
}

/// Decodes base64; `None` when it is not valid.
pub(crate) fn decode_base64(text: &str) -> Option<Vec<u8>> {
    decode_base64url(&text.replace('+', "-").replace('/', "_"))
}

/// Decodes unpadded or padded base64url; `None` when it is not valid.
pub(crate) fn decode_base64url(text: &str) -> Option<Vec<u8>> {
    let text = text.trim_end_matches('=');
    if text.len() % 4 == 1 {
        return None;
    }
    let mut out = Vec::with_capacity(text.len() * 3 / 4);
    let (mut bits, mut held) = (0u32, 0u32);
    for byte in text.bytes() {
        let value = match byte {
            b'A'..=b'Z' => byte - b'A',
            b'a'..=b'z' => byte - b'a' + 26,
            b'0'..=b'9' => byte - b'0' + 52,
            b'-' => 62,
            b'_' => 63,
            _ => return None,
        };
        bits = (bits << 6) | u32::from(value);
        held += 6;
        if held >= 8 {
            held -= 8;
            out.push((bits >> held) as u8);
            bits &= (1 << held) - 1;
        }
    }
    Some(out)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_biography_keeps_its_styles() {
        let read: Vec<_> = styled("Born <b>R&amp;B</b><BR/>in <i>Leeds</i>")
            .into_iter()
            .map(|p| (p.text, p.is_bold, p.is_italic, p.is_line_break))
            .collect();
        let part = |text: &str, bold, italic, line| (text.to_owned(), bold, italic, line);
        let expected = [
            part("Born ", false, false, false),
            part("R&B", true, false, false),
            part("", false, false, true),
            part("in ", false, false, false),
            part("Leeds", false, true, false),
        ];
        assert_eq!(read, expected);
        assert!(styled("").is_empty());
    }

    #[test]
    fn case_is_ignored_without_changing_lengths() {
        assert!(same_ignoring_case("BJÖRK", "björk"));
        assert!(!same_ignoring_case("straße", "strasse"));
        assert_eq!(match_key("Don't Stop! (Déjà)"), "dontstopdéjà");
    }

    #[test]
    fn words_drop_accents_and_joiners() {
        assert_eq!(words("Beyoncé - Déjà Vu", &[]), ["beyonce", "deja", "vu"]);
        assert_eq!(words("don't", &['\'']), ["dont"]);
        assert_eq!(words("don't", &[]), ["don", "t"]);
    }

    #[test]
    fn html_references_are_decoded_once() {
        assert_eq!(
            decode_html("a &amp; b &#39;c&#x27; &eacute;"),
            "a & b 'c' é"
        );
        assert_eq!(
            decode_html("&amp;lt; R&B & &nope; &"),
            "&lt; R&B & &nope; &"
        );
        assert_eq!(strip_tags("<b>Bold</b> <> 1 < 2"), "Bold <> 1 < 2");
    }

    #[test]
    fn times_are_read_with_and_without_offsets() {
        assert_eq!(time_ms("1970-01-02"), 86_400_000);
        assert_eq!(time_ms("2024-02-29T12:00:00Z"), 1_709_208_000_000);
        assert_eq!(time_ms("2024-02-29T14:00:00.25+02:00"), 1_709_208_000_250);
        assert_eq!(time_ms("2024-13-01"), 0);
        assert_eq!(time_ms("yesterday"), 0);
        assert_eq!(
            format_time(1_709_208_000_250),
            "2024-02-29T12:00:00.250+00:00"
        );
        for day in -800..40_000 {
            let ms = day * 86_400_000 + 12_345_678;
            assert_eq!(time_ms(&format_time(ms)), ms);
        }
    }

    #[test]
    fn base64_goes_both_ways() {
        for (bytes, text) in [
            (&b""[..], ""),
            (b"a", "YQ=="),
            (b"ab", "YWI="),
            (&[0xFB, 0xFF, 0xBF, 0x00], "+/+/AA=="),
        ] {
            assert_eq!(encode_base64(bytes), text);
            assert_eq!(decode_base64(text).as_deref(), Some(bytes));
        }
        assert_eq!(decode_base64("a*bc"), None);
    }

    #[test]
    fn base64url_is_decoded() {
        assert_eq!(
            decode_base64url("eyJhIjoxfQ").as_deref(),
            Some(&b"{\"a\":1}"[..])
        );
        assert_eq!(decode_base64url("a"), None);
        assert_eq!(decode_base64url("a+b/"), None);
    }
}
