//! The presets of the visualiser that can be downloaded.

use std::path::PathBuf;
use std::sync::OnceLock;

use super::Client;
use crate::tasks::Slots;
use crate::visualiser::shelf::Shelf;

const LARGEST: usize = 1024 * 1024;
const AT_ONCE: usize = 8;

impl Client {
    /// The preset's file, from the server unless it has been looked at before. `None` when it could
    /// not be had.
    pub async fn preset_file(&self, shelf: &Shelf, url: &str, file_name: &str) -> Option<PathBuf> {
        static DOWNLOADS: OnceLock<Slots> = OnceLock::new();
        if let Some(kept) = shelf.kept_preset(url, file_name) {
            return Some(kept);
        }
        let _slot = DOWNLOADS.get_or_init(|| Slots::new(AT_ONCE)).take().await;
        if let Some(kept) = shelf.kept_preset(url, file_name) {
            return Some(kept);
        }
        let preset = self.download(url.to_owned(), LARGEST).await?;
        shelf.keep_preset(url, file_name, &preset).ok()
    }

    /// Downloads a preset to the listener's own. False when it could not be had.
    pub async fn install_preset(&self, shelf: &Shelf, url: &str, file_name: &str) -> bool {
        self.preset_file(shelf, url, file_name).await.is_some()
            && shelf.install(url, file_name).is_ok()
    }
}
