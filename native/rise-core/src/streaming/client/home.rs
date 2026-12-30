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
use crate::streaming::spotify::home::{self as spotify, Chip};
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
    /// Upcoming concerts in the big cities of the listener's country.
    Concerts,
    /// Spotify's Home, whole or narrowed to one of its chips.
    Home,
}

impl Tab {
    /// The tabs of the service signed in to; none without one. What the listener has saved is among
    /// their own music, so it has no tab.
    pub fn of(signed_in: Option<Provider>) -> &'static [Self] {
        match signed_in {
            Some(Provider::AppleMusic) => {
                &[Self::ListenNow, Self::New, Self::Radio, Self::Concerts]
            }
            Some(Provider::Spotify) => &[Self::Home],
            None => &[],
        }
    }
}

/// How the address of one of Spotify's own pages starts.
const PAGE: &str = "spotify:page:";
const FITNESS: &str = "spotify:page:0JQ5DAqbMKFJ6dHNHTv6Mx";
/// More are not asked for at once.
const MOST_PAGES: usize = 4;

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
    pub sections: Vec<Section>,
    pub is_personalized: bool,
    pub notice: Option<Notice>,
    /// What Home can be narrowed to; only with the whole of it.
    pub chips: Vec<Chip>,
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
fn personal(provider: Provider, sections: Vec<Section>) -> Feed {
    Feed {
        provider,
        notice: sections.is_empty().then_some(Notice::LibraryEmpty),
        sections,
        is_personalized: true,
        chips: Vec::new(),
    }
}

impl Client {
    /// Who is signed in to a service. `None` when nobody is, or the service does not say: Apple Music
    /// knows a listener by name only once they have made a profile there.
    pub async fn account(self: &Arc<Self>, provider: Provider) -> Option<AccountProfile> {
        let session = self.usable(provider)?;
        match provider {
            Provider::AppleMusic => {
                let answer = self.apple(&session, "me/social-profile").await;
                apple::parse_profile(&answer.ok()??)
            }
            Provider::Spotify => {
                let none = json!({});
                let answer = self.spotify(&session, "profileAttributes", &none).await;
                spotify::parse_player_profile(&answer.ok()??).ok()?
            }
        }
    }

    /// What a tab shows; `chip` is the id of one of Spotify's, or empty. A sign-in the service no
    /// longer accepts is signed out of. `country` is the computer's, for a listener who is not signed
    /// in.
    pub async fn home(
        self: &Arc<Self>,
        provider: Provider,
        tab: Tab,
        chip: &str,
        country: &str,
        titles: &HomeTitles,
    ) -> Result<Feed, Failure> {
        let session = self.usable(provider);
        if provider == Provider::AppleMusic && matches!(tab, Tab::New | Tab::Radio | Tab::Concerts)
        {
            let page = self.apple_page(tab, session.as_ref(), country, titles);
            return Ok(page.await);
        }
        let Some(session) = session else {
            return self.public_feed(provider, Notice::SignIn).await;
        };
        let feed = match (provider, tab) {
            (Provider::AppleMusic, _) => self.listen_now(&session).await,
            (Provider::Spotify, _) if chip.starts_with(PAGE) => {
                self.spotify_pages(&session, chip).await
            }
            (Provider::Spotify, _) => self.spotify_home(&session, chip).await,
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
            sections,
            is_personalized: false,
            notice: Some(notice),
            chips: Vec::new(),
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

    /// New, Radio and Concerts are the same for everyone, so they are read from Apple's public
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
            notice: sections.is_empty().then_some(Notice::Unavailable),
            sections,
            is_personalized: false,
            chips: Vec::new(),
        }
    }

    async fn read_shelves(&self, tab: Tab, storefront: &str, titles: &HomeTitles) -> Vec<Section> {
        let page = match tab {
            Tab::New => "new",
            Tab::Radio => "radio",
            _ => "concerts",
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
        Ok(personal(Provider::AppleMusic, sections))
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

    async fn spotify_home(
        self: &Arc<Self>,
        session: &Session,
        chip: &str,
    ) -> Result<Feed, Failure> {
        // The profile says whether the sign-in still works; the others only add to the page.
        let (none, home) = (
            json!({}),
            json!({
                "timeZone": "UTC",
                "sp_t": "",
                "facet": chip,
                "sectionItemsLimit": 10,
                "homeEndUserIntegration": "INTEGRATION_WEB_PLAYER",
            }),
        );
        let pages = async {
            match chip {
                "" => self.page_chips(session).await,
                _ => Vec::new(),
            }
        };
        let (profile, (home, pages)) = both(
            self.spotify(session, "profileAttributes", &none),
            both(self.spotify_or_none(session, "home", home), pages),
        )
        .await;
        profile?;
        let (sections, mut chips) = match home {
            Some(json) => spotify::parse_home(&json)?,
            None => Default::default(),
        };
        if sections.is_empty() {
            return self
                .public_feed(Provider::Spotify, Notice::NothingPersonal)
                .await;
        }
        if chip.is_empty() {
            chips.extend(pages);
        } else {
            chips.clear();
        }
        Ok(Feed {
            chips,
            ..personal(Provider::Spotify, sections)
        })
    }

    /// The chips for what Spotify has whole pages of: workouts, and the year's Wrapped while there is
    /// one. The shell names them.
    async fn page_chips(self: &Arc<Self>, session: &Session) -> Vec<Chip> {
        let variables = json!({
            "pagePagination": { "offset": 0, "limit": 10 },
            "sectionPagination": { "offset": 0, "limit": 99 },
            "browseEndUserIntegration": "INTEGRATION_WEB_PLAYER",
        });
        let answer = self.spotify_or_none(session, "browseAll", variables).await;
        let pages = answer.and_then(|json| spotify::parse_pages(&json).ok());
        let pages = pages.unwrap_or_default();
        let mut chips = Vec::new();
        if pages.iter().any(|page| page.id == FITNESS) {
            chips.push(Chip {
                id: FITNESS.to_owned(),
                name: String::new(),
            });
        }
        // Wrapped is spread over a page for each kind of thing: "2026 in Music", "2026 in Podcasts".
        let of_year: Vec<&str> = pages
            .iter()
            .filter(|page| page.id.starts_with(PAGE) && names_a_year(&page.name))
            .map(|page| page.id.as_str())
            .collect();
        if !of_year.is_empty() {
            chips.push(Chip {
                id: of_year.join(","),
                name: String::new(),
            });
        }
        chips
    }

    async fn spotify_pages(
        self: &Arc<Self>,
        session: &Session,
        pages: &str,
    ) -> Result<Feed, Failure> {
        let pages = pages.split(',').map(|uri| {
            let variables = json!({
                "uri": uri,
                "pagePagination": { "offset": 0, "limit": 20 },
                "sectionPagination": { "offset": 0, "limit": 20 },
                "browseEndUserIntegration": "INTEGRATION_WEB_PLAYER",
            });
            async move { self.spotify(session, "browsePage", &variables).await }
        });
        let mut sections = Vec::new();
        for answer in at_once(MOST_PAGES, pages).await {
            if let Some(json) = answer? {
                sections.extend(spotify::parse_page(&json)?);
            }
        }
        Ok(Feed {
            provider: Provider::Spotify,
            notice: sections.is_empty().then_some(Notice::Unavailable),
            sections,
            is_personalized: false,
            chips: Vec::new(),
        })
    }
}

/// Whether a title has a year in it, as "2026 in Music".
fn names_a_year(title: &str) -> bool {
    title
        .split(|c: char| !c.is_ascii_digit())
        .any(|number| number.len() == 4 && number.starts_with("20"))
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
