//! Streaming-service integration that every platform shares: link recognition, catalogue
//! parsing, cross-service track matching, stream-URL rules and the persistent match cache.
//! [`client`] asks the services themselves; the platform makes its network requests.

pub mod albums;
pub mod apple;
pub mod cache;
pub mod cards;
pub mod catalog;
pub mod client;
pub mod covers;
pub mod deezer;
pub mod discography;
pub mod item_ref;
pub mod links;
pub mod matching;
pub mod model;
pub(crate) mod node;
pub mod quality;
pub mod resolve;
pub mod search_page;
pub mod smooth;
pub mod spotify;
pub mod versions;
pub mod video_match;
pub(crate) mod youtube;
pub(crate) mod yt_dlp;

#[cfg(test)]
mod tests;
