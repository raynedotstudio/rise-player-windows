//! The user's settings: one file per app, with a default and rules for every known key, so each
//! platform reads the same values and a damaged or out-of-range value never breaks a shell.

pub mod area;
pub mod changed;
pub mod performance;
pub mod search;
pub mod searches;
pub mod shortcuts;
pub mod sidebar;
pub mod spec;
pub mod start_page;
mod store;
pub mod subtitles;
pub mod views;

pub use spec::{fitted, keys, rule_for, spec_for, Spec};
pub use store::{Opened, Store};
