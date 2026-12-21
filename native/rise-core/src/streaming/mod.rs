//! Streaming-service integration that every platform shares: link recognition, catalogue
//! parsing, cross-service track matching, stream-URL rules and the persistent match cache.
//! Network I/O stays with the caller.

pub mod cache;
pub mod catalog;
pub mod links;
pub mod matching;
pub mod resolve;
