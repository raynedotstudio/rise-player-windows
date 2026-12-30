//! Extension packages: installing, removing and preparing them to be loaded.

use std::path::Path;

use rise_core::extensions::manifest::glyph;
use rise_core::extensions::package::Package;
use rise_core::extensions::requests;
use rise_core::extensions::store::Store;
use serde::Serialize;

use crate::abi::{json_buffer, FfiError, FfiResult, RiseBuffer};
use crate::call::Args;

/// What the store said, and the lines it has for the log.
fn answer<T: Serialize>(store: &mut Store, value: &T) -> FfiResult<RiseBuffer> {
    #[derive(Serialize)]
    struct Answer<'a, T> {
        value: &'a T,
        log: Vec<String>,
    }
    json_buffer(&Answer {
        value,
        log: store.take_log(),
    })
}

/// The names in quotes after a method are its arguments.
pub(crate) fn call(method: &str, a: &Args) -> FfiResult<RiseBuffer> {
    if method == "extensions.glyph" {
        return json_buffer(&glyph(a.text("hex")?));
    }
    // What the player does for a request or event of an extension's.
    if method == "extensions.action" {
        return json_buffer(&requests::action(a.text("name")?, &a.get("payload")?));
    }
    let mut store = Store::new(a.get("host")?)?;
    let s = &mut store;
    match method {
        "extensions.installed" => {
            let installed = s.installed();
            answer(s, &installed)
        }
        "extensions.dataFolder" => {
            let folder = s.data_folder(a.text("id")?)?;
            answer(s, &folder)
        }
        "extensions.keepIcon" => {
            let icon = s.keep_icon(a.text("id")?);
            answer(s, &icon)
        }
        // Null for a file that is no package.
        "extensions.read" => {
            let package = Package::open(Path::new(a.text("path")?));
            let listing = package.ok().and_then(|mut p| s.read_package(&mut p));
            answer(s, &listing)
        }
        "extensions.install" => {
            let installed = s.install(&mut Package::open(Path::new(a.text("path")?))?)?;
            answer(s, &installed)
        }
        "extensions.installBundled" => {
            s.install_bundled(Path::new(a.text("folder")?));
            answer(s, &())
        }
        "extensions.begin" => {
            s.begin();
            answer(s, &())
        }
        "extensions.start" => {
            let starting = s.start();
            answer(s, &starting)
        }
        "extensions.prepare" => {
            let prepared = s.prepare(a.text("id")?)?;
            answer(s, &prepared)
        }
        "extensions.remove" => {
            let removed = s.remove(a.text("id")?)?;
            answer(s, &removed)
        }
        _ => Err(FfiError::invalid(format!("there is no method `{method}`"))),
    }
}
