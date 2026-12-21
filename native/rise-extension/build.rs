//! Regenerates `include/rise_extension.h` from the crate's exports, so the header can never drift from
//! the ABI. The file is only rewritten when its contents change, to keep C/C++ builds incremental.

use std::path::PathBuf;
use std::{env, fs};

fn main() {
    let crate_dir =
        PathBuf::from(env::var("CARGO_MANIFEST_DIR").expect("cargo sets CARGO_MANIFEST_DIR"));
    let header = crate_dir.join("include").join("rise_extension.h");
    println!("cargo:rerun-if-changed=src");
    println!("cargo:rerun-if-changed=cbindgen.toml");

    let config = cbindgen::Config::from_file(crate_dir.join("cbindgen.toml"))
        .expect("cbindgen.toml is valid");
    let bindings = cbindgen::Builder::new()
        .with_crate(&crate_dir)
        .with_config(config)
        .generate()
        .expect("the extension ABI can be described in C");

    let mut generated = Vec::new();
    bindings.write(&mut generated);
    if fs::read(&header).ok().as_deref() != Some(generated.as_slice()) {
        fs::create_dir_all(header.parent().expect("header has a parent")).expect("create include/");
        fs::write(&header, generated).expect("write include/rise_extension.h");
    }
}
