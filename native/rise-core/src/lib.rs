//! # rise-core
//!
//! The platform-independent heart of Rise Player. Everything here is plain, safe Rust with no
//! knowledge of any UI toolkit or language binding: platform shells (WinUI, and later SwiftUI /
//! Jetpack Compose) reach it only through the `rise-ffi` crate.
//!
//! What belongs here: domain rules and data a second platform would otherwise re-implement
//! (library indexing and search, metadata, the playback queue, playlists, streaming link and
//! catalogue logic, lyrics, CD and device recognition). What does not: layout and pixel
//! metrics, input handling, rendering, and OS integrations (media keys, shell, pickers).
#![forbid(unsafe_code)]

pub mod cd;
pub mod cd_metadata;
pub mod cd_rip;
pub mod colour;
pub mod convert;
pub mod devices;
pub mod error;
pub mod extensions;
pub mod files;
pub mod imaging;
pub mod library;
pub mod lyrics;
pub mod media;
pub mod notices;
pub mod picture_cache;
pub mod pictures;
pub mod playback;
pub mod playlists;
pub mod settings;
pub mod streaming;
pub mod tasks;
pub mod text;
pub mod transport;
pub mod visualiser;
pub mod window;

pub use error::{CoreError, CoreResult};
