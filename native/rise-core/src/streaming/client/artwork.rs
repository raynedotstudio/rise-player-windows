//! What pages show behind and beside their words: motion artwork, the colour of a picture, and stills of
//! videos.

use std::fmt;
use std::fs;
use std::path::{Path, PathBuf};
use std::sync::Arc;

use serde::{Deserialize, Serialize};

use super::net::Priority;
use super::Client;
use crate::colour::Colour;
use crate::files;
use crate::pictures::ColourFor;
use crate::streaming::apple::page::Page;
use crate::tasks::aside;
use crate::text::is_blank;

/// Larger pictures at a web address are not looked at for their colour.
const MOST_PICTURE_BYTES: usize = 4 * 1024 * 1024;
/// Of a playlist, only so many albums are looked up before it goes without motion.
const ALBUMS_TRIED: usize = 3;
/// The system can still be making a still when it is asked for.
const TRIES: u64 = 5;
const LONGER_EACH_TIME_MS: u64 = 500;

/// The top of an artist's or album's page.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
pub struct Hero {
    /// The stream of its motion artwork.
    pub video: Option<String>,
    /// Apple's colour for the page, as `0xRRGGBB`.
    pub background: Option<u32>,
}

/// A song of a playlist, by what its album is called.
#[derive(Debug, Clone, Default, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct OnAlbum {
    pub album: String,
    pub artist: String,
    pub is_video: bool,
}

/// Why there is no still of a video.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum NoStill {
    /// There may be one in a moment.
    NotYet,
    Never,
}

/// Makes a small still of a video file, as a picture file's content. It may take its time.
#[derive(Clone, Copy)]
pub struct StillReader(pub fn(&Path) -> Result<Vec<u8>, NoStill>);

impl fmt::Debug for StillReader {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str("StillReader")
    }
}

impl Client {
    /// The top of an artist's page, found as [`Client::artist_page`] does. `motion` is how many pixels
    /// large the motion artwork is shown, or `None` to go without. `None` when there is neither that nor
    /// a colour.
    pub async fn artist_hero(
        self: &Arc<Self>,
        name: &str,
        id: Option<String>,
        folder: Option<PathBuf>,
        motion: Option<i64>,
    ) -> Option<Hero> {
        let page = self.artist_page(name, id, Priority::Page, folder).await?;
        self.hero_of(&page, motion).await
    }

    /// As [`Client::artist_hero`], for the page [`Client::album_page`] finds.
    pub async fn album_hero(
        self: &Arc<Self>,
        title: &str,
        artist: &str,
        url: Option<String>,
        folder: Option<PathBuf>,
        motion: Option<i64>,
    ) -> Option<Hero> {
        let url = url.filter(|url| !is_blank(url));
        let page = self.album_page(title, artist, url, folder).await?;
        self.hero_of(&page, motion).await
    }

    async fn hero_of(self: &Arc<Self>, page: &Page, motion: Option<i64>) -> Option<Hero> {
        let video = match (&page.video, motion) {
            (Some(video), Some(size)) => Some(self.artwork_stream(video, size).await),
            _ => None,
        };
        let background = page.background;
        (video.is_some() || background.is_some()).then_some(Hero { video, background })
    }

    /// The top of the first album among these songs that has motion artwork, for a playlist that has none
    /// of its own.
    pub async fn first_moving_album(
        self: &Arc<Self>,
        songs: &[OnAlbum],
        folder: Option<PathBuf>,
        size: i64,
    ) -> Option<Hero> {
        for (album, artist) in albums_to_try(songs) {
            let hero = self.album_hero(album, artist, None, folder.clone(), Some(size));
            if let Some(hero) = hero.await.filter(|hero| hero.video.is_some()) {
                return Some(hero);
            }
        }
        None
    }

    /// The colour of a picture at a web address or in a file.
    pub async fn picture_colour(
        self: &Arc<Self>,
        picture: &str,
        what: ColourFor,
    ) -> Option<Colour> {
        let picture = picture.to_owned();
        let is_online = picture.starts_with("https://") || picture.starts_with("http://");
        let online = match is_online {
            true => self.download(picture.clone(), MOST_PICTURE_BYTES).await,
            false => None,
        };
        let found = aside(move || {
            let content = if is_online {
                online
            } else {
                fs::read(picture).ok()
            };
            content.map_or_else(|| what.otherwise(), |content| what.of(&content))
        });
        found.await.unwrap_or_else(|| what.otherwise())
    }

    /// The file of a still of a video, kept in `folder`. `None` when the video is gone or has none.
    pub async fn video_still(
        self: &Arc<Self>,
        video: &str,
        folder: PathBuf,
        read: StillReader,
    ) -> Option<PathBuf> {
        let (client, path) = (Arc::clone(self), video.to_owned());
        let found = self.stills.get(video.to_owned(), || async move {
            // One without a still is not asked about again either.
            Ok(Some(client.make_still(path, folder, read).await))
        });
        found.await.ok().flatten().flatten()
    }

    async fn make_still(
        self: &Arc<Self>,
        video: String,
        folder: PathBuf,
        read: StillReader,
    ) -> Option<PathBuf> {
        let key = files::media_key(&video).ok()?;
        let kept = folder.join(format!("{key}.img"));
        if kept.is_file() {
            return Some(kept);
        }
        for attempt in 1..=TRIES {
            let still = {
                // A page of videos asks for all of them at once.
                let _turn = self.making_stills.take().await;
                let video = PathBuf::from(&video);
                aside(move || read.0(&video)).await?
            };
            match still {
                Ok(still) => {
                    return aside(move || files::keep_picture(&folder, &key, &still).ok()).await?
                }
                Err(NoStill::Never) => return None,
                Err(NoStill::NotYet) if attempt == TRIES => {}
                Err(NoStill::NotYet) => self.pause(LONGER_EACH_TIME_MS * attempt).await,
            }
        }
        None
    }

    /// Forgets which videos have stills, after those on disk were cleared.
    pub fn forget_stills(&self) {
        self.stills.clear();
    }
}

/// Each once, in the order of the songs.
fn albums_to_try(songs: &[OnAlbum]) -> Vec<(&str, &str)> {
    let mut albums = Vec::new();
    for song in songs
        .iter()
        .filter(|song| !song.is_video && !is_blank(&song.album))
    {
        let album = (song.album.as_str(), song.artist.as_str());
        if !albums.contains(&album) {
            albums.push(album);
        }
        if albums.len() == ALBUMS_TRIED {
            break;
        }
    }
    albums
}
