//! What the tabs of the Explore page show.

use std::sync::Arc;

use serde::{Deserialize, Serialize};
use serde_json::json;

use super::apple::storefront_of;
use super::net::Priority;
use super::{is_same_name, Client, Failure, Session};
use crate::streaming::apple::browse::{self, ShelfTitles};
use crate::streaming::apple::{home as apple, link};
use crate::streaming::model::{
    AccountProfile, CardSize, Item, ItemKind, Provider, Section, SectionLayout,
};
use crate::streaming::spotify::home as spotify;
use crate::tasks::{at_once, both};

use CardSize::{Large, Medium, Small};
use SectionLayout::{Grid, HorizontalCards, TrackList};

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Tab {
    /// Apple Music's Home: picks made for the listener.
    ListenNow,
    New,
    Radio,
    Charts,
    /// What the listener has saved on the service.
    Library,
    /// Spotify's Home.
    Home,
    LikedSongs,
}

impl Tab {
    /// The tabs of the service signed in to; none without one. While the libraries are fused, what
    /// the listener has saved is already among their own music, so it has no tab.
    pub fn of(signed_in: Option<Provider>, is_fused: bool) -> Vec<Self> {
        let tabs: &[Self] = match signed_in {
            Some(Provider::AppleMusic) => &[
                Self::ListenNow,
                Self::New,
                Self::Radio,
                Self::Charts,
                Self::Library,
            ],
            Some(Provider::Spotify) => &[Self::Home, Self::Library, Self::LikedSongs],
            None => &[],
        };
        let is_shown = |tab: &Self| !(is_fused && *tab == Self::Library);
        tabs.iter().copied().filter(is_shown).collect()
    }
}

/// Something to tell the listener about a page. The shell has the words.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum Notice {
    SignIn,
    SessionExpired,
    /// The service has nothing for this listener yet, so the page shows what everyone sees.
    NothingPersonal,
    LibraryEmpty,
    Unavailable,
}

/// Names for shelves that Apple does not name.
#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct HomeTitles {
    #[serde(flatten)]
    pub shelves: ShelfTitles,
    pub your_station: String,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Feed {
    pub provider: Provider,
    pub account: AccountProfile,
    pub sections: Vec<Section>,
    pub is_personalized: bool,
    pub notice: Option<Notice>,
}

fn guest(provider: Provider) -> AccountProfile {
    AccountProfile {
        provider,
        is_signed_in: false,
        display_name: "Not signed in".to_owned(),
        subtitle: Some("Showing public catalog".to_owned()),
        avatar_url: None,
    }
}

fn section(
    title: &str,
    subtitle: &str,
    layout: SectionLayout,
    items: Vec<Item>,
    card_size: CardSize,
) -> Section {
    Section {
        title: title.to_owned(),
        subtitle: Some(subtitle.to_owned()),
        layout,
        items,
        card_size,
    }
}

fn add(
    sections: &mut Vec<Section>,
    title: &str,
    subtitle: &str,
    layout: SectionLayout,
    items: &[Item],
    card_size: CardSize,
) {
    if !items.is_empty() {
        sections.push(section(title, subtitle, layout, items.to_vec(), card_size));
    }
}

/// A personal page of Apple Music or Spotify.
fn personal(provider: Provider, account: AccountProfile, sections: Vec<Section>) -> Feed {
    Feed {
        provider,
        account,
        notice: sections.is_empty().then_some(Notice::LibraryEmpty),
        sections,
        is_personalized: true,
    }
}

fn apple_account() -> AccountProfile {
    AccountProfile {
        provider: Provider::AppleMusic,
        is_signed_in: true,
        display_name: "Apple Music".to_owned(),
        subtitle: None,
        avatar_url: None,
    }
}

fn spotify_account() -> AccountProfile {
    AccountProfile {
        provider: Provider::Spotify,
        is_signed_in: true,
        display_name: "Spotify Account".to_owned(),
        subtitle: Some("Signed in".to_owned()),
        avatar_url: None,
    }
}

impl Client {
    /// What a tab shows. A sign-in the service no longer accepts is signed out of. `country` is the
    /// computer's, for a listener who is not signed in.
    pub async fn home(
        self: &Arc<Self>,
        provider: Provider,
        tab: Tab,
        country: &str,
        titles: &HomeTitles,
    ) -> Result<Feed, Failure> {
        let session = self.usable(provider);
        if provider == Provider::AppleMusic && matches!(tab, Tab::New | Tab::Radio | Tab::Charts) {
            let page = self.apple_page(tab, session.as_ref(), country, titles);
            return Ok(page.await);
        }
        let Some(session) = session else {
            return self.public_feed(provider, Notice::SignIn).await;
        };
        let feed = match (provider, tab) {
            (Provider::AppleMusic, Tab::Library) => self.apple_library(&session).await,
            (Provider::AppleMusic, _) => self.listen_now(&session).await,
            (Provider::Spotify, Tab::Library) => self.spotify_library(&session).await,
            (Provider::Spotify, Tab::LikedSongs) => self.liked_songs(&session).await,
            (Provider::Spotify, _) => self.spotify_home(&session).await,
        };
        match feed {
            Err(Failure::SignedOut(_)) => {
                self.sign_out(provider);
                self.public_feed(provider, Notice::SessionExpired).await
            }
            feed => feed,
        }
    }

    async fn public_feed(&self, provider: Provider, notice: Notice) -> Result<Feed, Failure> {
        let sections = match provider {
            Provider::AppleMusic => self.apple_charts().await?,
            Provider::Spotify => self.charts_for_spotify().await?,
        };
        Ok(Feed {
            provider,
            account: guest(provider),
            sections,
            is_personalized: false,
            notice: Some(notice),
        })
    }

    async fn chart(&self, count: usize, name: &str, kind: ItemKind) -> Result<Vec<Item>, Failure> {
        let url = format!(
            "https://rss.marketingtools.apple.com/api/v2/us/music/most-played/{count}/{name}.json"
        );
        match self.net.public_json(url).await {
            Some(json) => Ok(apple::parse_chart(&json, kind)?),
            None => Ok(Vec::new()),
        }
    }

    async fn apple_charts(&self) -> Result<Vec<Section>, Failure> {
        let (albums, (playlists, songs)) = both(
            self.chart(15, "albums", ItemKind::Album),
            both(
                self.chart(10, "playlists", ItemKind::Playlist),
                self.chart(15, "songs", ItemKind::Track),
            ),
        )
        .await;
        let albums = albums?;
        let mut all = Vec::new();
        add(
            &mut all,
            "Top Picks",
            "Featured on Apple Music",
            HorizontalCards,
            &albums[..albums.len().min(6)],
            Large,
        );
        add(
            &mut all,
            "Top Albums",
            "Most played on Apple Music",
            Grid,
            &albums,
            Medium,
        );
        add(
            &mut all,
            "Featured Playlists",
            "Curated Apple Music charts",
            HorizontalCards,
            &playlists?,
            Small,
        );
        add(
            &mut all,
            "Top Songs",
            "Apple Music Top 15",
            TrackList,
            &songs?,
            Small,
        );
        Ok(all)
    }

    /// Spotify has no public charts, so Apple's stand in.
    async fn charts_for_spotify(&self) -> Result<Vec<Section>, Failure> {
        let (albums, songs) = both(
            self.chart(15, "albums", ItemKind::Album),
            self.chart(15, "songs", ItemKind::Track),
        )
        .await;
        let (mut albums, mut songs) = (albums?, songs?);
        for item in albums.iter_mut().chain(&mut songs) {
            item.provider = Provider::Spotify;
        }
        let (first, rest) = albums.split_at(albums.len().min(6));
        let mut all = Vec::new();
        add(
            &mut all,
            "Jump back in",
            "Quick picks",
            HorizontalCards,
            first,
            Small,
        );
        add(
            &mut all,
            "Popular albums",
            "Trending releases",
            Grid,
            rest,
            Large,
        );
        add(
            &mut all,
            "Recommended for today",
            "Public catalog preview",
            Grid,
            &albums,
            Medium,
        );
        add(
            &mut all,
            "Top tracks",
            "Trending songs",
            TrackList,
            &songs,
            Small,
        );
        Ok(all)
    }

    /// New, Radio and Top Charts are the same for everyone, so they are read from Apple's public
    /// pages, which list the shelves as its own site shows them. The page is the account's
    /// country's, whose songs it can play.
    async fn apple_page(
        &self,
        tab: Tab,
        session: Option<&Session>,
        country: &str,
        titles: &HomeTitles,
    ) -> Feed {
        let storefront = storefront_of(session, Some(country));
        let station = async {
            match session.filter(|_| tab == Tab::Radio) {
                Some(session) => self.personal_station(session, &storefront, titles).await,
                None => None,
            }
        };
        let shelves = async {
            let shelves = self.read_shelves(tab, &storefront, titles).await;
            if shelves.is_empty() && storefront != link::DEFAULT_STOREFRONT {
                return self
                    .read_shelves(tab, link::DEFAULT_STOREFRONT, titles)
                    .await;
            }
            shelves
        };
        let (station, shelves) = both(station, shelves).await;
        let sections: Vec<Section> = station.into_iter().chain(shelves).collect();
        Feed {
            provider: Provider::AppleMusic,
            account: guest(Provider::AppleMusic),
            notice: sections.is_empty().then_some(Notice::Unavailable),
            sections,
            is_personalized: false,
        }
    }

    async fn read_shelves(&self, tab: Tab, storefront: &str, titles: &HomeTitles) -> Vec<Section> {
        let page = match tab {
            Tab::New => "new",
            Tab::Radio => "radio",
            _ => "new/top-charts",
        };
        let url = format!("https://music.apple.com/{storefront}/{page}");
        let html = self.net.page(url, Priority::Page).await;
        html.map_or_else(Vec::new, |html| {
            browse::parse_shelves(&html, &titles.shelves)
        })
    }

    /// The listener's own station, which plays without end from what they like.
    async fn personal_station(
        &self,
        session: &Session,
        storefront: &str,
        titles: &HomeTitles,
    ) -> Option<Section> {
        let path = format!("catalog/{storefront}/stations?filter[identity]=personal");
        let json = self.apple(session, &path).await.ok()??;
        let items = apple::parse_resources(&json, Some(ItemKind::Station), storefront).ok()?;
        (!items.is_empty()).then(|| Section {
            title: titles.your_station.clone(),
            subtitle: None,
            layout: HorizontalCards,
            items,
            card_size: Large,
        })
    }

    /// Reads one list that says whether the sign-in still works, and others that only add to the
    /// page: some are refused for accounts without the feature behind them.
    async fn apple_lists<const N: usize>(
        &self,
        session: &Session,
        main: &str,
        others: [&str; N],
    ) -> Result<Vec<Option<Vec<u8>>>, Failure> {
        let others = others.map(|path| self.apple(session, path));
        let (main, others) = both(self.apple(session, main), at_once(N, others)).await;
        let mut lists = vec![main?];
        lists.extend(others.into_iter().map(|list| list.ok().flatten()));
        Ok(lists)
    }

    /// Apple Music's own Home, shelf for shelf, in its order and layout, then what was played lately.
    async fn listen_now(&self, session: &Session) -> Result<Feed, Failure> {
        let storefront = storefront_of(Some(session), None);
        let (lists, shelves) = both(
            self.apple_lists(
                session,
                "me/recent/played?limit=10",
                [
                    "me/history/heavy-rotation?limit=10",
                    "me/recent/played/tracks?limit=15",
                ],
            ),
            self.home_shelves(session),
        )
        .await;
        let lists = lists?;
        let mut sections = match shelves {
            Some(shelves) => apple::parse_recommendations(&shelves, &storefront)?,
            None => Vec::new(),
        };
        let shelves = [
            (
                "Recently Played",
                "Jump back in",
                HorizontalCards,
                None,
                Small,
            ),
            (
                "Heavy Rotation",
                "Your most played",
                HorizontalCards,
                None,
                Medium,
            ),
            (
                "Recently Played Songs",
                "Jump back in",
                TrackList,
                Some(ItemKind::Track),
                Small,
            ),
        ];
        add_lists(&mut sections, &lists, shelves, &storefront)?;
        if sections.is_empty() {
            return self
                .public_feed(Provider::AppleMusic, Notice::NothingPersonal)
                .await;
        }
        Ok(personal(Provider::AppleMusic, apple_account(), sections))
    }

    /// The shelves of Apple Music's Home page, as its own site requests them, with the listener's
    /// library and social shelves included. No language is asked for: Apple refuses one the
    /// account's country does not offer, and otherwise answers in the country's own. The plain list
    /// of recommendations stands in when that request is refused.
    async fn home_shelves(&self, session: &Session) -> Option<Vec<u8>> {
        let full = "me/recommendations?name=listen-now&with=friendsMix,library,social&platform=web\
            &types=albums,library-albums,library-playlists,playlists,stations,songs,artists";
        for path in [full, "me/recommendations"] {
            if let Ok(Some(shelves)) = self.apple(session, path).await {
                return Some(shelves);
            }
        }
        None
    }

    async fn apple_library(&self, session: &Session) -> Result<Feed, Failure> {
        let lists = self
            .apple_lists(
                session,
                "me/library/playlists?limit=25",
                [
                    "me/library/albums?limit=25&sort=-dateAdded",
                    "me/library/artists?limit=25",
                    "me/library/songs?limit=25&sort=-dateAdded",
                ],
            )
            .await?;
        let shelves = [
            (
                "Library Playlists",
                "Your playlists & mixes",
                Grid,
                Some(ItemKind::Playlist),
                Large,
            ),
            (
                "Library Albums",
                "Added to your library",
                Grid,
                Some(ItemKind::Album),
                Medium,
            ),
            (
                "Library Artists",
                "From your library",
                Grid,
                Some(ItemKind::Artist),
                Small,
            ),
            (
                "Library Songs",
                "Your saved tracks",
                TrackList,
                Some(ItemKind::Track),
                Small,
            ),
        ];
        let mut sections = Vec::new();
        let storefront = storefront_of(Some(session), None);
        add_lists(&mut sections, &lists, shelves, &storefront)?;
        Ok(personal(Provider::AppleMusic, apple_account(), sections))
    }

    async fn spotify_home(self: &Arc<Self>, session: &Session) -> Result<Feed, Failure> {
        // The profile says whether the sign-in still works; the other only adds to the page.
        let (none, home) = (
            json!({}),
            json!({
                "timeZone": "UTC",
                "sp_t": "",
                "facet": "",
                "sectionItemsLimit": 10,
                "homeEndUserIntegration": "INTEGRATION_WEB_PLAYER",
            }),
        );
        let (profile, home) = both(
            self.spotify(session, "profileAttributes", &none),
            self.spotify_or_none(session, "home", home),
        )
        .await;
        let profile = match profile? {
            Some(json) => spotify::parse_player_profile(&json)?,
            None => None,
        };
        let sections = match home {
            Some(json) => spotify::parse_sections(&json)?,
            None => Vec::new(),
        };
        if sections.is_empty() {
            return self
                .public_feed(Provider::Spotify, Notice::NothingPersonal)
                .await;
        }
        let account = profile.unwrap_or_else(spotify_account);
        Ok(personal(Provider::Spotify, account, sections))
    }

    async fn spotify_library(self: &Arc<Self>, session: &Session) -> Result<Feed, Failure> {
        let variables = json!({
            "filters": [],
            "order": null,
            "textFilter": "",
            "features": ["LIKED_SONGS", "YOUR_EPISODES"],
            "limit": 50,
            "offset": 0,
            "flatten": false,
            "expandedFolders": [],
            "folderUri": null,
            "includeFoldersWhenFlattening": true,
        });
        let mut all = Vec::new();
        if let Some(json) = self.spotify(session, "libraryV3", &variables).await? {
            let library = spotify::parse_library(&json)?;
            add(
                &mut all,
                "Your Library Playlists",
                "Saved playlists",
                Grid,
                &library.playlists,
                Large,
            );
            add(
                &mut all,
                "Saved Albums",
                "From Your Library",
                Grid,
                &library.albums,
                Medium,
            );
            add(
                &mut all,
                "Artists You Follow",
                "From Your Library",
                Grid,
                &library.artists,
                Small,
            );
        }
        Ok(personal(Provider::Spotify, spotify_account(), all))
    }

    async fn liked_songs(self: &Arc<Self>, session: &Session) -> Result<Feed, Failure> {
        let variables = json!({ "offset": 0, "limit": 50 });
        let mut all = Vec::new();
        if let Some(json) = self
            .spotify(session, "fetchLibraryTracks", &variables)
            .await?
        {
            let songs = spotify::parse_library_tracks(&json)?;
            add(
                &mut all,
                "Liked Songs",
                "Saved in Your Library",
                TrackList,
                &songs,
                Small,
            );
        }
        Ok(personal(Provider::Spotify, spotify_account(), all))
    }
}

type Shelf = (
    &'static str,
    &'static str,
    SectionLayout,
    Option<ItemKind>,
    CardSize,
);

/// Adds a shelf for each list, but not one that Apple's Home already shows under the same name.
fn add_lists<const N: usize>(
    sections: &mut Vec<Section>,
    lists: &[Option<Vec<u8>>],
    shelves: [Shelf; N],
    storefront: &str,
) -> Result<(), Failure> {
    for (list, (title, subtitle, layout, kind, size)) in lists.iter().zip(shelves) {
        let is_there = sections.iter().any(|s| is_same_name(&s.title, title));
        if let Some(json) = list.as_ref().filter(|_| !is_there) {
            let items = apple::parse_resources(json, kind, storefront)?;
            add(sections, title, subtitle, layout, &items, size);
        }
    }
    Ok(())
}
