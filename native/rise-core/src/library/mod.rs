//! The user's media library: the persistent index of files under the library folders, the
//! browsable sections built from it, and search.

mod artists;
mod copies;
pub mod groups;
pub mod hub;
mod index;
pub mod search;
pub mod service;
pub mod start;

pub(crate) use artists::ArtistNames;
pub(crate) use copies::song_id;
pub(crate) use hub::fold_case;
pub use hub::{
    FilterChoices, HubCatalog, HubEntry, HubFilter, HubKind, HubScope, SearchFilter, SearchRequest,
    SortField,
};
pub use index::{IndexedItem, ItemPage, LibraryIndex, ScanSummary};
pub use service::{Library, LibraryEvent};
