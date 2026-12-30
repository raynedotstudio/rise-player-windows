//! Apple Music's public artist and album pages, found by name through the iTunes search and needing
//! no sign-in. Each is read once however many parts of the app ask about it, and kept on disk for a
//! week, so that opening an artist or album again needs no request.

use std::fs;
use std::path::{Path, PathBuf};
use std::sync::Arc;
use std::time::Duration;

use serde::Deserialize;
use url::Url;

use super::net::Priority;
use super::{is_same_name, Client};
use crate::files;
use crate::pictures;
use crate::streaming::apple::itunes;
use crate::streaming::apple::link::is_numeric;
use crate::streaming::apple::page::{fill_template, parse_page, Page};
use crate::streaming::model::CatalogAlbum;
use crate::streaming::node::{parse, Node};
use crate::streaming::quality::pick_artwork_variant;
use crate::text::{case_key, encode_component, is_blank, lower};

const KEPT_FOR: Duration = Duration::from_secs(7 * 24 * 60 * 60);
const PHOTO_SIZE: u32 = 1050;
const LOGO_SIZE: (u32, u32) = (1600, 600);

/// A picture an artist's page has.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Picture {
    Photo,
    Logo,
}

impl Picture {
    fn name(self) -> &'static str {
        match self {
            Self::Photo => "Photo",
            Self::Logo => "Logo",
        }
    }

    fn of(self, page: &Page) -> Option<String> {
        let url = match self {
            Self::Photo => {
                let template = page.photo_template.as_deref()?;
                fill_template(template, PHOTO_SIZE, PHOTO_SIZE, "cc", "jpg")
            }
            Self::Logo => {
                let (width, height) = LOGO_SIZE;
                fill_template(page.logo_template.as_deref()?, width, height, "bb", "png")
            }
        };
        Url::parse(&url).is_ok().then_some(url)
    }
}

/// What the iTunes search is asked to find by name.
struct Search<'a> {
    term: &'a str,
    entity: &'static str,
    name: &'static str,
    link: &'static str,
    wanted: &'a str,
}

impl<'a> Search<'a> {
    fn artist(name: &'a str) -> Self {
        Self {
            term: name,
            entity: "musicArtist",
            name: "artistName",
            link: "artistLinkUrl",
            wanted: name,
        }
    }

    fn album(term: &'a str, title: &'a str) -> Self {
        Self {
            term,
            entity: "album",
            name: "collectionName",
            link: "collectionViewUrl",
            wanted: title,
        }
    }
}

fn has_hero(page: &Page) -> bool {
    page.video.is_some() || page.background.is_some()
}

/// A page kept on disk, and whether it is recent enough to be used without asking.
fn load(file: &Path) -> Option<(Page, bool)> {
    let page = serde_json::from_slice(&fs::read(file).ok()?).ok()?;
    let written = fs::metadata(file).and_then(|data| data.modified()).ok()?;
    let is_fresh = written.elapsed().map_or(true, |age| age < KEPT_FOR);
    Some((page, is_fresh))
}

impl Client {
    /// The page of the artist with exactly this name; `id` is the artist's Apple Music id when it
    /// is known, which saves the search. `None` is a request that failed; an artist Apple does not
    /// have gives an empty page. Pages are kept in `folder`, if there is one.
    pub async fn artist_page(
        self: &Arc<Self>,
        name: &str,
        id: Option<String>,
        priority: Priority,
        folder: Option<PathBuf>,
    ) -> Option<Arc<Page>> {
        let name = name.trim().to_owned();
        if name.is_empty() {
            return None;
        }
        let client = Arc::clone(self);
        self.page(format!("artist\n{name}"), folder, async move {
            if let Some(id) = id.filter(|id| is_numeric(id)) {
                let url = format!("https://music.apple.com/us/artist/{id}");
                if let Some(page) = client.read_page(&url, priority).await {
                    return Some(page);
                }
            }
            // Artists can share a name; the one with a photo is the one people know.
            let has_photo = |page: &Page| page.photo_template.is_some();
            client
                .first_match(&Search::artist(&name), has_photo, priority)
                .await
        })
        .await
    }

    /// The page of an album or playlist: the one at `url` when that is known, or else the one with
    /// exactly this title that the artist's name brings up. Otherwise as [`Client::artist_page`].
    pub async fn album_page(
        self: &Arc<Self>,
        title: &str,
        artist: &str,
        url: Option<String>,
        folder: Option<PathBuf>,
    ) -> Option<Arc<Page>> {
        let (title, artist) = (title.trim().to_owned(), artist.trim().to_owned());
        let key = match &url {
            Some(url) => format!("page\n{url}"),
            None if title.is_empty() => return None,
            None => format!("album\n{artist}\n{title}"),
        };
        let client = Arc::clone(self);
        self.page(key, folder, async move {
            let known = match &url {
                Some(url) => client.read_page(url, Priority::Page).await,
                None => None,
            };
            if known.as_ref().is_some_and(has_hero) || title.is_empty() {
                return known;
            }
            let term = format!("{artist} {title}");
            let search = Search::album(term.trim(), &title);
            let found = client.first_match(&search, has_hero, Priority::Page).await;
            found.or(known)
        })
        .await
    }

    /// The page on disk while it is recent, then the page online, then whatever is on disk.
    async fn page(
        self: &Arc<Self>,
        key: String,
        folder: Option<PathBuf>,
        find: impl std::future::Future<Output = Option<Page>> + Send + 'static,
    ) -> Option<Arc<Page>> {
        let client = Arc::clone(self);
        let file =
            folder.map(|folder| folder.join(format!("{}.json", files::name_for(&lower(&key)))));
        let found = self.pages.get(case_key(&key), || async move {
            let stored = file.as_deref().and_then(load);
            let stored = match stored {
                Some((page, true)) => return Ok(Some(Arc::new(page))),
                stored => stored.map(|(page, _)| page),
            };
            let found = find.await;
            if let (Some(page), Some(file)) = (&found, &file) {
                // One that Apple does not have today may be there tomorrow.
                if *page != Page::default() {
                    let json = serde_json::to_vec(page).unwrap_or_default();
                    if let Err(error) = files::write_whole(file, &json) {
                        client
                            .net
                            .log(format!("An Apple Music page could not be kept: {error}"));
                    }
                }
            }
            Ok(found.or(stored).map(Arc::new))
        });
        found.await.ok().flatten()
    }

    /// Forgets the pages and pictures read this session, after the ones on disk were cleared.
    pub fn forget_pages(&self) {
        self.pages.clear();
        self.pictures.clear();
    }

    /// The first result's page that `is_wanted`, or else the first there is.
    async fn first_match(
        &self,
        search: &Search<'_>,
        is_wanted: impl Fn(&Page) -> bool,
        priority: Priority,
    ) -> Option<Page> {
        let urls = self.search_itunes_links(search, priority).await?;
        if urls.is_empty() {
            return Some(Page::default());
        }
        let mut first = None;
        for url in urls {
            let page = self.read_page(&url, priority).await;
            if page.as_ref().is_some_and(&is_wanted) {
                return page;
            }
            first = first.or(page);
        }
        first
    }

    async fn read_page(&self, url: &str, priority: Priority) -> Option<Page> {
        Url::parse(url).ok()?;
        parse_page(&self.net.page(url, priority).await?)
    }

    async fn search_itunes(
        &self,
        term: &str,
        entity: &str,
        limit: u32,
        priority: Priority,
    ) -> Option<Vec<u8>> {
        let term = encode_component(term);
        let url =
            format!("https://itunes.apple.com/search?term={term}&entity={entity}&limit={limit}");
        self.net.page(url, priority).await
    }

    /// The addresses of the results named exactly as asked; `None` when the search failed.
    async fn search_itunes_links(
        &self,
        search: &Search<'_>,
        priority: Priority,
    ) -> Option<Vec<String>> {
        let json = self.search_itunes(search.term, search.entity, 5, priority);
        let root = parse(&json.await?).ok()?;
        let results = Node::of(&root).list("results");
        Some(
            results
                .filter(|result| is_same_name(result.text(search.name), search.wanted))
                .map(|result| result.text(search.link).to_owned())
                .filter(|url| !url.is_empty())
                .collect(),
        )
    }

    /// The address of the page of the artist with exactly this name.
    pub async fn artist_url(&self, name: &str) -> Option<String> {
        let search = Search::artist(name.trim());
        let urls = self.search_itunes_links(&search, Priority::Page).await;
        urls?.into_iter().next()
    }

    /// The ids of the artists with exactly this name.
    pub(super) async fn artist_ids(&self, name: &str) -> Vec<String> {
        let search = Search::artist(name.trim());
        let urls = self.search_itunes_links(&search, Priority::Page).await;
        urls.unwrap_or_default()
            .iter()
            .filter_map(|url| {
                Url::parse(url)
                    .ok()?
                    .path_segments()?
                    .next_back()
                    .map(str::to_owned)
            })
            .filter(|id| is_numeric(id))
            .collect()
    }

    /// The address of the page of the album with exactly this title.
    pub async fn album_url(&self, title: &str, artist: &str) -> Option<String> {
        let term = format!("{artist} {}", title.trim());
        let search = Search::album(term.trim(), title.trim());
        let urls = self.search_itunes_links(&search, Priority::Page).await;
        urls?.into_iter().next()
    }

    /// An artist's albums from the public search, in every edition; `None` when it failed.
    pub async fn public_artist_albums(self: &Arc<Self>, name: &str) -> Option<Vec<CatalogAlbum>> {
        let name = name.trim().to_owned();
        if name.is_empty() {
            return None;
        }
        let client = Arc::clone(self);
        let found = self.public_albums.get(case_key(&name), || async move {
            let json = client
                .search_itunes(&name, "album", 50, Priority::Page)
                .await;
            Ok(json.and_then(|json| itunes::parse_album_search(&json, &name).ok()))
        });
        found.await.ok().flatten()
    }

    /// The stream of a page's motion artwork that suits the size it is shown at, in pixels.
    pub async fn artwork_stream(self: &Arc<Self>, playlist: &str, shown_size: i64) -> String {
        let (client, url) = (Arc::clone(self), playlist.to_owned());
        let found = self
            .artwork_streams
            .get(format!("{shown_size} {playlist}"), || async move {
                let text = client.net.page(url.clone(), Priority::Page).await;
                Ok(text.and_then(|text| {
                    pick_artwork_variant(&String::from_utf8_lossy(&text), &url, shown_size)
                }))
            });
        found
            .await
            .ok()
            .flatten()
            .unwrap_or_else(|| playlist.to_owned())
    }

    /// An artist's picture as a file in `folder`; `None` when Apple has none. `pages` is where the
    /// artist's page is kept.
    pub async fn artist_picture(
        self: &Arc<Self>,
        name: &str,
        picture: Picture,
        id: Option<String>,
        priority: Priority,
        folder: PathBuf,
        pages: Option<PathBuf>,
    ) -> Option<PathBuf> {
        let name = name.trim().to_owned();
        if is_blank(&name) {
            return None;
        }
        let client = Arc::clone(self);
        let key = case_key(&format!("{}:{name}", picture.name()));
        let found = self.pictures.get(key, || async move {
            // Released versions named the files so, and they are still used.
            let text = format!("apple-music-{}:{}", picture.name(), lower(&name));
            let file = folder.join(format!("{}.img", files::name_for(&text)));
            if file.is_file() {
                return Ok(Some(file));
            }
            let page = client.artist_page(&name, id, priority, pages).await;
            let Some(url) = page.and_then(|page| picture.of(&page)) else {
                return Ok(None);
            };
            Ok(client.keep_picture(&url, priority, file).await)
        });
        found.await.ok().flatten()
    }

    /// The file of a small copy of a cover, which fills a square of `pixels`. The cover is at a web
    /// address or in a file, and the copy is kept in `folder`. A file that is small already is given
    /// itself. `None` when the cover cannot be had.
    pub async fn small_cover(
        self: &Arc<Self>,
        cover: &str,
        pixels: u32,
        folder: PathBuf,
    ) -> Option<PathBuf> {
        let client = Arc::clone(self);
        let address = cover.to_owned();
        let found = self
            .small_covers
            .get(format!("{pixels}|{cover}"), || async move {
                Ok(client.make_small_cover(&address, pixels, &folder).await)
            });
        let file = found.await.ok().flatten()?;
        if file.is_file() {
            return Some(file);
        }
        // Cleared meanwhile, so it is made afresh the next time.
        self.small_covers.remove(&format!("{pixels}|{cover}"));
        None
    }

    async fn make_small_cover(&self, cover: &str, pixels: u32, folder: &Path) -> Option<PathBuf> {
        let is_online = cover.starts_with("https://") || cover.starts_with("http://");
        let key = if is_online {
            cover.to_owned()
        } else {
            files::media_key(cover).ok()?
        };
        let key = files::name_for(&format!("{pixels}|{key}"));
        let file = folder.join(format!("{key}.img"));
        if file.is_file() {
            return Some(file);
        }
        let picture = if is_online {
            let picture = self.net.page(cover, Priority::Cover).await?;
            (!picture.is_empty()).then_some(picture)?
        } else {
            fs::read(cover).ok()?
        };
        let small = {
            let _place = self.shrinking.take().await;
            pictures::small_copy(&picture, pixels)
        };
        if small.is_none() && !is_online {
            return Some(PathBuf::from(cover));
        }
        files::write_whole(&file, &small.unwrap_or(picture)).ok()?;
        Some(file)
    }

    /// Downloads a picture to a file.
    pub(super) async fn keep_picture(
        &self,
        url: &str,
        priority: Priority,
        file: PathBuf,
    ) -> Option<PathBuf> {
        let bytes = self.net.page(url, priority).await?;
        if bytes.is_empty() {
            return None;
        }
        match files::write_whole(&file, &bytes) {
            Ok(()) => Some(file),
            Err(error) => {
                self.net
                    .log(format!("A picture could not be kept: {error}"));
                None
            }
        }
    }
}
