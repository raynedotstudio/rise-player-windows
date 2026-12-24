//! `manifest.json` at the root of a `.rmpx` package.

use serde::{Deserialize, Serialize};

use crate::error::{CoreError, CoreResult};

/// How an extension's entry is loaded.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Runtime {
    /// A .NET assembly with a `[RiseExtension]` entry type. Windows only; may add WinUI views.
    #[default]
    Dotnet,
    /// A native library exporting `rise_extension_entry` (see the `rise-extension` crate). Loads
    /// on every platform; has no views of its own.
    Native,
}

/// A validated manifest. Unknown fields (such as the signed `files` list) are ignored here.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Manifest {
    pub id: String,
    #[serde(default)]
    pub name: String,
    #[serde(default)]
    pub version: String,
    #[serde(default)]
    pub api_version: i64,
    pub entry: String,
    #[serde(default)]
    pub runtime: Runtime,
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub provider: String,
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub glyph: String,
}

/// Native libraries an extension of [`Runtime::Native`] may name as its entry.
const NATIVE_SUFFIXES: &[&str] = &[".dll", ".so", ".dylib"];

/// The first version of the API whose extensions still work.
const OLDEST_API: i64 = 2;

impl Manifest {
    /// Parses `manifest.json` and checks it for a host that speaks extension API `host_api`.
    /// A missing name falls back to the id.
    pub fn parse(json: &[u8], host_api: i64) -> CoreResult<Self> {
        let mut manifest: Self =
            serde_json::from_slice(json).map_err(|e| CoreError::parse("extension manifest", &e))?;
        manifest.validate(host_api)?;
        if manifest.name.trim().is_empty() {
            manifest.name.clone_from(&manifest.id);
        }
        Ok(manifest)
    }

    /// Checks the id, entry, runtime and API version.
    pub fn validate(&self, host_api: i64) -> CoreResult<()> {
        let invalid = |message: String| Err(CoreError::InvalidArgument(message));
        if !is_id(&self.id) {
            return invalid("The manifest has an invalid id.".into());
        }
        if !is_safe_entry(&self.entry) {
            return invalid("The manifest has an invalid entry.".into());
        }
        if self.runtime == Runtime::Native {
            let lower = self.entry.to_ascii_lowercase();
            if !NATIVE_SUFFIXES.iter().any(|suffix| lower.ends_with(suffix)) {
                return invalid("A native extension's entry must be a .dll, .so or .dylib.".into());
            }
        }
        if !(OLDEST_API..=host_api).contains(&self.api_version) {
            return invalid(format!(
                "This extension needs API version {}; this app supports {host_api}.",
                self.api_version
            ));
        }
        Ok(())
    }

    /// Where the entry may be inside the package for runtime identifier `rid` (such as
    /// `win-arm64`), most specific first: `arch/<rid>/<entry>`, then `<entry>`.
    pub fn entry_candidates(&self, rid: &str) -> Vec<String> {
        let mut candidates = Vec::with_capacity(2);
        if !rid.is_empty()
            && rid
                .chars()
                .all(|c| c.is_ascii_alphanumeric() || c == '-' || c == '_')
        {
            candidates.push(format!("arch/{rid}/{}", self.entry));
        }
        candidates.push(self.entry.clone());
        candidates
    }

    /// The manifest's icon glyph as a character, when it names a valid code point.
    pub fn glyph_char(&self) -> Option<char> {
        glyph(&self.glyph)
    }
}

/// Letters, digits, `-` and `_`. The id names the extension's folder.
pub(super) fn is_id(id: &str) -> bool {
    let is_allowed = |c: char| c.is_alphanumeric() || c == '-' || c == '_';
    !id.is_empty() && id.chars().all(is_allowed)
}

/// Reads an icon glyph written as a hex code point: `E8D6`, `0xE8D6` or `&#xE8D6;`.
pub fn glyph(hex: &str) -> Option<char> {
    let trimmed = hex.trim();
    let digits = if let Some(rest) = trimmed
        .get(..3)
        .filter(|p| p.eq_ignore_ascii_case("&#x"))
        .map(|_| &trimmed[3..])
    {
        rest.trim_end_matches(';')
    } else if let Some(rest) = trimmed
        .get(..2)
        .filter(|p| p.eq_ignore_ascii_case("0x"))
        .map(|_| &trimmed[2..])
    {
        rest
    } else {
        trimmed
    };
    if digits.is_empty() {
        return None;
    }
    u32::from_str_radix(digits, 16)
        .ok()
        .and_then(char::from_u32)
}

/// A relative path of plain names joined by `/` or `\`: no root, drive, `..` or empty segments.
fn is_safe_entry(entry: &str) -> bool {
    !entry.trim().is_empty()
        && !entry.starts_with(['/', '\\'])
        && !entry.contains(':')
        && entry.split(['/', '\\']).all(is_safe_segment)
}

fn is_safe_segment(segment: &str) -> bool {
    !segment.is_empty() && segment != "." && segment != ".."
}

#[cfg(test)]
mod tests {
    use super::*;

    fn parse(json: &str) -> CoreResult<Manifest> {
        Manifest::parse(json.as_bytes(), 2)
    }

    #[test]
    fn parses_and_defaults() {
        let manifest = parse(r#"{"id":"lyrics","entry":"Lyrics.dll","apiVersion":2,"files":{}}"#)
            .expect("valid");
        assert_eq!(manifest.runtime, Runtime::Dotnet);
        assert_eq!(manifest.name, "lyrics");

        let native = parse(
            r#"{"id":"stats","name":"Stats","entry":"stats.dll","apiVersion":2,"runtime":"native"}"#,
        )
        .expect("valid");
        assert_eq!(native.runtime, Runtime::Native);
        assert_eq!(
            native.entry_candidates("win-arm64"),
            ["arch/win-arm64/stats.dll", "stats.dll"]
        );
        assert_eq!(native.entry_candidates("../x"), ["stats.dll"]);
    }

    #[test]
    fn rejects_bad_manifests() {
        for json in [
            r#"{"id":"a b","entry":"x.dll","apiVersion":2}"#,
            r#"{"id":"a","entry":"../x.dll","apiVersion":2}"#,
            r#"{"id":"a","entry":"C:\\x.dll","apiVersion":2}"#,
            r#"{"id":"a","entry":"/x.dll","apiVersion":2}"#,
            r#"{"id":"a","entry":"x.dll","apiVersion":1}"#,
            r#"{"id":"a","entry":"x.txt","apiVersion":2,"runtime":"native"}"#,
            r#"{"id":"a","entry":"x.dll","apiVersion":2,"runtime":"python"}"#,
            r#"[1]"#,
        ] {
            assert!(parse(json).is_err(), "{json}");
        }
        let error = parse(r#"{"id":"a","entry":"x.dll","apiVersion":3}"#).expect_err("api");
        assert!(error.to_string().contains("API version 3"));
        let older = br#"{"id":"a","entry":"x.dll","apiVersion":2}"#;
        assert!(Manifest::parse(older, 3).is_ok());
        assert!(Manifest::parse(older, 1).is_err());
    }

    #[test]
    fn reads_glyphs() {
        assert_eq!(glyph("E8D6"), Some('\u{E8D6}'));
        assert_eq!(glyph(" 0xe8d6 "), Some('\u{E8D6}'));
        assert_eq!(glyph("&#xE8D6;"), Some('\u{E8D6}'));
        assert_eq!(glyph("1F600"), Some('😀'));
        assert_eq!(glyph("D800"), None);
        assert_eq!(glyph("zz"), None);
        assert_eq!(glyph(""), None);
    }
}
