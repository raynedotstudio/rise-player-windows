//! The one mapping from an Apple Music API resource to an [`Item`], so an item is the same
//! wherever it is listed.

use super::link::{self, music_video_url};
use super::COVER_SIZE;
use crate::streaming::model::{CatalogAlbum, Item, ItemKind, Provider, Track};
use crate::streaming::node::Node;
use crate::text::{ends_with_ignoring_case, filled, is_blank, owned, year_of};

const VIDEO_SIZE: (u32, u32) = (640, 360);

pub(crate) fn scale_square(url: &str, size: u32) -> Option<String> {
    scale_artwork(url, size, size)
}

/// Fills in the size of a picture's address. Apple fits the picture inside the box asked for
/// ("bb"), keeping its shape.
pub(crate) fn scale_artwork(url: &str, width: u32, height: u32) -> Option<String> {
    filled(url).map(|url| {
        url.replace("{w}", &width.to_string())
            .replace("{h}", &height.to_string())
            .replace("{c}", "bb")
            .replace("{f}", "jpg")
            .replace("100x100bb", &format!("{width}x{height}bb"))
            .replace("100x100", &format!("{width}x{height}"))
    })
}

/// The cover of a resource's attributes.
pub(crate) fn cover(attributes: Node<'_>) -> Option<String> {
    scale_square(attributes.object("artwork").text("url"), COVER_SIZE)
}

/// Reads any resource; `None` when it has no name. `fallback` is the kind of a list that holds one
/// kind only.
pub(crate) fn read_item(
    resource: Node<'_>,
    fallback: Option<ItemKind>,
    storefront: &str,
) -> Option<Item> {
    let id = resource.text("id");
    let resource_type = resource.text("type");
    let attributes = resource.object("attributes");
    let title = attributes.filled("name")?;

    // A station plays continuously and a music video is watched wherever it appears, so each keeps
    // its own kind in any list.
    let kind = match resource_type {
        "stations" => ItemKind::Station,
        "music-videos" | "library-music-videos" => ItemKind::MusicVideo,
        _ => fallback.unwrap_or(match resource_type {
            "playlists" | "library-playlists" => ItemKind::Playlist,
            "artists" | "library-artists" => ItemKind::Artist,
            "songs" | "library-songs" => ItemKind::Track,
            _ => ItemKind::Album,
        }),
    };

    let subtitle = attributes
        .filled("artistName")
        .or_else(|| attributes.filled("curatorName"))
        .unwrap_or_else(|| attributes.object("editorialNotes").text("short"));
    // A video's picture is a 16:9 frame; everything else has a square cover.
    let (width, height) = if kind == ItemKind::MusicVideo {
        VIDEO_SIZE
    } else {
        (COVER_SIZE, COVER_SIZE)
    };

    Some(Item {
        id: id.to_owned(),
        title: title.to_owned(),
        subtitle: subtitle.to_owned(),
        artwork_url: scale_artwork(attributes.object("artwork").text("url"), width, height),
        external_url: item_url(attributes, id, resource_type, kind, storefront),
        preview_url: owned(attributes.first("previews").text("url")),
        duration: i64::from(attributes.count("durationInMillis")),
        track_count: attributes.int("trackCount"),
        year: year_of(attributes.text("releaseDate")),
        kind,
        provider: Provider::AppleMusic,
        album: if kind == ItemKind::Track {
            attributes.text("albumName").to_owned()
        } else {
            String::new()
        },
    })
}

fn item_url(
    attributes: Node<'_>,
    id: &str,
    resource_type: &str,
    kind: ItemKind,
    storefront: &str,
) -> Option<String> {
    if let Some(url) = attributes.filled("url") {
        return Some(url.to_owned());
    }
    // A library playlist is read from the library by its own id: its global id only reaches the
    // catalogue when it has been published, so a private playlist would have no songs.
    if resource_type == "library-playlists" && id.starts_with("p.") {
        return Some(format!("https://music.apple.com/library/playlist/{id}"));
    }
    let params = attributes.object("playParams");
    let id = params
        .filled("catalogId")
        .or_else(|| params.filled("globalId"))
        .or_else(|| filled(id))?;
    let storefront = if is_blank(storefront) {
        link::DEFAULT_STOREFRONT.to_owned()
    } else {
        storefront.to_lowercase()
    };
    let place = match kind {
        ItemKind::MusicVideo => return Some(music_video_url(id, &storefront)),
        ItemKind::Station => "station",
        ItemKind::Playlist if id.starts_with("ra.") => "station",
        ItemKind::Playlist => "playlist",
        ItemKind::Track => "song",
        ItemKind::Artist => "artist",
        ItemKind::Album => "album",
        ItemKind::Concert => "concerts",
    };
    Some(format!("https://music.apple.com/{storefront}/{place}/{id}"))
}

/// Reads an `albums` resource.
pub(crate) fn read_album(resource: Node<'_>) -> Option<CatalogAlbum> {
    if resource.text("type") != "albums" {
        return None;
    }
    let attributes = resource.object("attributes");
    let title = attributes.filled("name")?;
    let url = attributes.filled("url")?;
    Some(CatalogAlbum {
        id: resource.text("id").to_owned(),
        title: title.trim().to_owned(),
        artist: attributes.text("artistName").trim().to_owned(),
        url: url.to_owned(),
        artwork_url: cover(attributes),
        year: year_of(attributes.text("releaseDate")),
        track_count: attributes.int("trackCount"),
        // Apple marks singles, and names EPs and singles in the title.
        is_single: attributes.is_true("isSingle")
            || ends_with_ignoring_case(title, " - Single")
            || ends_with_ignoring_case(title, " - EP"),
        is_clean: attributes.text("contentRating") == "clean",
    })
}

/// Reads a song resource. One without play parameters (not available in the storefront) gets no
/// Apple Music id, but can still be matched elsewhere.
pub(crate) fn read_song(resource: Node<'_>) -> Option<Track> {
    if !matches!(resource.text("type"), "songs" | "library-songs") {
        return None;
    }
    let attributes = resource.object("attributes");
    Some(Track {
        title: attributes.filled("name")?.to_owned(),
        artist: attributes.text("artistName").to_owned(),
        album: attributes.text("albumName").to_owned(),
        artwork_url: cover(attributes),
        preview_url: owned(attributes.first("previews").text("url")),
        duration: i64::from(attributes.count("durationInMillis")),
        apple_music_id: playable_id(resource.text("id"), attributes.object("playParams")),
        ..Track::default()
    })
}

// Catalogue ids play for every subscriber; a library id is used only for the listener's own uploads.
fn playable_id(resource_id: &str, params: Node<'_>) -> Option<String> {
    let params = params.present()?;
    let catalog_id = params.text("catalogId");
    if link::is_numeric(catalog_id) {
        return Some(catalog_id.to_owned());
    }
    let id = params.filled("id").unwrap_or(resource_id);
    link::is_song_id(id).then(|| id.to_owned())
}
