//! What the cards of a service's albums, songs and concerts do.

use serde::{Deserialize, Serialize};

use super::model::{Item, ItemKind, Provider};
use crate::media::source::can;
use crate::text::is_blank;

/// How an item plays.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum Plays {
    /// As a song or video that is queued by itself.
    Track,
    /// By opening this address.
    Address(String),
    /// Not at all.
    Nothing,
}

/// Spotify's link to a music video plays its song, so the link can be shared but the video has to be
/// found by name.
fn is_spotify_video(kind: ItemKind, provider: Provider) -> bool {
    kind == ItemKind::MusicVideo && provider == Provider::Spotify
}

/// An item plays from its service, or failing that as its preview.
pub fn plays(item: &Item) -> Plays {
    if item.queue_path().is_some() || is_spotify_video(item.kind, item.provider) {
        return Plays::Track;
    }
    let addresses = [&item.external_url, &item.preview_url];
    let mut addresses = addresses.into_iter().flatten();
    match addresses.find(|address| !is_blank(address)) {
        Some(address) => Plays::Address(address.clone()),
        None => Plays::Nothing,
    }
}

/// The library's menu that suits an item.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum MenuKind {
    Songs,
    Albums,
    Artists,
    Videos,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
pub struct Menu {
    pub kind: MenuKind,
    /// The most it may offer, in the bits of [`can`].
    pub actions: u32,
}

/// Neither an artist nor a station is a list of songs to queue.
const PLAY_AND_SHARE: u32 = can::PLAY | can::SHARE_INFO | can::SHARE_LINK;
/// A video has no album or artist page of its own to show.
const VIDEO: u32 = can::PLAY | can::QUEUE | can::ADD_TO_PLAYLIST | can::SHARE_LINK;
const ANY: u32 = can::FILE;

/// The menu of an item in a list of songs. A video in one keeps the menu for videos.
pub fn row_menu(kind: ItemKind) -> Menu {
    let (kind, actions) = match kind {
        ItemKind::MusicVideo => (MenuKind::Videos, VIDEO),
        _ => (MenuKind::Songs, ANY),
    };
    Menu { kind, actions }
}

/// The menu of an item's card.
pub fn menu(kind: ItemKind, provider: Provider) -> Menu {
    let (kind, actions) = match kind {
        ItemKind::Track => (MenuKind::Songs, ANY),
        ItemKind::Album => (MenuKind::Albums, ANY),
        ItemKind::Artist => (MenuKind::Artists, PLAY_AND_SHARE),
        ItemKind::Station => (MenuKind::Songs, PLAY_AND_SHARE),
        // Its subtitle names whoever made it, who is no artist.
        ItemKind::Playlist => (MenuKind::Albums, ANY & !can::DETAILS),
        ItemKind::MusicVideo if is_spotify_video(kind, provider) => {
            (MenuKind::Videos, can::SHARE_LINK)
        }
        ItemKind::MusicVideo => (MenuKind::Videos, VIDEO),
        ItemKind::Concert => (MenuKind::Videos, can::SHARE_LINK),
    };
    Menu { kind, actions }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn item(kind: ItemKind, provider: Provider, id: &str) -> Item {
        Item {
            id: id.into(),
            title: "T".into(),
            subtitle: String::new(),
            artwork_url: None,
            external_url: Some(" ".into()),
            preview_url: Some("https://e.example/p".into()),
            duration: 0,
            track_count: 0,
            year: 0,
            kind,
            provider,
            album: String::new(),
        }
    }

    #[test]
    fn an_item_plays_from_its_service_or_as_its_preview() {
        let mut song = item(ItemKind::Track, Provider::AppleMusic, "12");
        assert_eq!(plays(&song), Plays::Track);
        song.id = "?".into();
        assert_eq!(plays(&song), Plays::Address("https://e.example/p".into()));
        song.preview_url = None;
        assert_eq!(plays(&song), Plays::Nothing);
        song.external_url = Some("https://e.example/a".into());
        assert_eq!(plays(&song), Plays::Address("https://e.example/a".into()));

        let video = |provider| plays(&item(ItemKind::MusicVideo, provider, "1"));
        assert_eq!(video(Provider::Spotify), Plays::Track);
        assert_ne!(video(Provider::AppleMusic), Plays::Track);
    }

    #[test]
    fn a_menu_offers_what_its_kind_allows() {
        let of = |kind| menu(kind, Provider::AppleMusic);
        assert_eq!(of(ItemKind::Artist).actions & can::QUEUE, 0);
        assert_eq!(of(ItemKind::Playlist).actions & can::DETAILS, 0);
        assert_ne!(of(ItemKind::Album).actions & can::DETAILS, 0);
        assert_ne!(of(ItemKind::MusicVideo).actions & can::PLAY, 0);
        let spotify = menu(ItemKind::MusicVideo, Provider::Spotify);
        assert_eq!(spotify.actions, can::SHARE_LINK);
        assert_eq!(of(ItemKind::Concert).kind, MenuKind::Videos);
        assert_eq!(row_menu(ItemKind::Track).kind, MenuKind::Songs);
        assert_ne!(row_menu(ItemKind::MusicVideo).actions & can::PLAY, 0);
    }
}
