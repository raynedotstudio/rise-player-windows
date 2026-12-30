//! Apple Music: links, the catalogue and library APIs, public pages, the iTunes APIs and the web
//! player's messages.

pub mod api;
pub mod bridge;
pub mod browse;
pub mod catalog;
pub mod concert;
pub mod home;
pub mod itunes;
pub mod library;
pub mod link;
pub mod matcher;
pub mod page;
pub mod plays;
pub mod resource;
pub mod song;
pub mod token;

/// The side of a square cover asked for.
pub(crate) const COVER_SIZE: u32 = 600;

#[cfg(test)]
mod tests;
