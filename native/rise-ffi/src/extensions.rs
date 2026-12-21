//! Extension manifests: what a shell checks before it loads an extension package.

use std::ffi::c_char;

use rise_core::extensions::manifest::{glyph, Manifest};
use serde::Serialize;

use crate::abi::{guard, json_buffer, str_arg, write_out, RiseBuffer, RiseStatus};

/// Parses and checks `manifest.json` for a host speaking extension API `host_api`. Writes JSON:
/// the manifest's fields (`id`, `name`, `version`, `apiVersion`, `entry`, `runtime` as `"dotnet"`
/// or `"native"`, `provider`, `glyph`), plus `entryCandidates` (where the entry may be in the
/// package for runtime identifier `rid`, most specific first) and `glyphText` (the glyph as a
/// string, or null). Fails with `Parse` for malformed JSON and `InvalidArgument`, with a message
/// fit to show, for a manifest that breaks the rules.
///
/// # Safety
/// `json` and `rid` must be valid string arguments; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_extension_manifest_parse(
    json: *const c_char,
    host_api: i64,
    rid: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    #[derive(Serialize)]
    #[serde(rename_all = "camelCase")]
    struct Checked {
        #[serde(flatten)]
        manifest: Manifest,
        entry_candidates: Vec<String>,
        glyph_text: Option<String>,
    }

    guard(|| {
        // SAFETY: caller contract.
        let (json, rid) = unsafe { (str_arg(json, "json")?, str_arg(rid, "rid")?) };
        let manifest = Manifest::parse(json.as_bytes(), host_api)?;
        let checked = Checked {
            entry_candidates: manifest.entry_candidates(rid),
            glyph_text: manifest.glyph_char().map(String::from),
            manifest,
        };
        // SAFETY: caller contract.
        unsafe { write_out(out, json_buffer(&checked)?, "out") }
    })
}

/// Reads an icon glyph written as a hex code point (`E8D6`, `0xE8D6` or `&#xE8D6;`) and writes
/// it as a UTF-8 string, or an empty buffer when it is not a valid code point.
///
/// # Safety
/// `hex` must be a valid string argument; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_extension_glyph(
    hex: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let hex = unsafe { str_arg(hex, "hex") }?;
        let text = glyph(hex).map_or_else(RiseBuffer::empty, |c| RiseBuffer::from_string(c.into()));
        // SAFETY: caller contract.
        unsafe { write_out(out, text, "out") }
    })
}
