//! Extension packages: reading and checking them, and keeping the installed ones.

/// The extension API the player speaks. 3 added the services `core.call` and `core.ask`, and 4
/// `core.now`. Extensions made for 2 still work.
pub const HOST_API: i64 = 4;

pub mod archive;
pub mod manifest;
pub mod menu;
pub mod package;
pub mod requests;
pub mod services;
pub mod store;
