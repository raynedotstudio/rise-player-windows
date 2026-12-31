//! A page that searches the library and a service's whole catalogue at once: what to ask the
//! service as the listener types and chooses, and which results are listed.

use std::collections::HashSet;

use serde::{Deserialize, Serialize};

use super::client::SearchCategory;
use super::model::Provider;
use crate::library::search::normalize_for_search;

/// How many of each kind are listed while every kind is. Its own filter lists them all.
/// As many songs as are as tall as the top result beside them.
const OVERVIEW_ROWS: usize = 4;
const OVERVIEW_CARDS: usize = 12;

const ORDER: [SearchCategory; 5] = [
    SearchCategory::Songs,
    SearchCategory::Albums,
    SearchCategory::Artists,
    SearchCategory::Videos,
    SearchCategory::Playlists,
];

/// A question for the service, with the page's [`Search::number`].
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Question {
    pub number: u64,
    pub query: String,
    /// `All` asks for a few results of every kind, and another for those of that kind that follow.
    pub category: SearchCategory,
}

/// What the page does next.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Search {
    pub number: u64,
    /// It is another search: the results there are go at once, as under a new query they would
    /// look like its answer, and nothing that was asked is waited for.
    pub is_new: bool,
    pub ask: Option<Question>,
    /// Whether the service has yet to answer.
    pub is_searching: bool,
}

#[derive(Debug, Default)]
pub struct SearchPage {
    number: u64,
    query: String,
    provider: Option<Provider>,
    filter: Option<SearchCategory>,
    /// The kinds that the first answer had something of.
    found: HashSet<SearchCategory>,
    /// The kinds whose further results were asked for.
    asked: HashSet<SearchCategory>,
    running: usize,
}

impl SearchPage {
    /// The listener searches for `query`, or for the same with another filter. `provider` is the
    /// service there is to ask.
    pub fn look(
        &mut self,
        query: &str,
        provider: Option<Provider>,
        filter: SearchCategory,
    ) -> Search {
        let query = provider.map_or("", |_| query);
        self.filter = Some(filter);
        if query == self.query && provider == self.provider {
            return self.go_on();
        }
        *self = Self {
            number: self.number + 1,
            query: query.to_owned(),
            provider,
            filter: self.filter,
            ..Self::default()
        };
        let ask = (!query.is_empty()).then(|| self.ask(SearchCategory::All));
        Search {
            is_new: true,
            ..self.search(ask)
        }
    }

    /// The service has answered `question` with results of these kinds; `None` when it failed.
    /// `None` when the page has searched for something else since.
    pub fn answered(
        &mut self,
        question: &Question,
        kinds: Option<Vec<SearchCategory>>,
    ) -> Option<Search> {
        if question.number != self.number {
            return None;
        }
        self.running = self.running.saturating_sub(1);
        match (question.category, kinds) {
            (SearchCategory::All, Some(kinds)) => {
                self.found = kinds.into_iter().collect();
                return Some(self.go_on());
            }
            // One that failed is forgotten, so that the same query can be tried again.
            (SearchCategory::All, None) => self.query.clear(),
            (category, None) => {
                self.asked.remove(&category);
            }
            (_, Some(_)) => {}
        }
        Some(self.search(None))
    }

    /// The first answer has a few of every kind. This reads on for the one that was chosen, once.
    fn go_on(&mut self) -> Search {
        let chosen = self.filter.filter(|kind| {
            // A kind with nothing on its first page has nothing on the next.
            self.found.contains(kind) && !self.asked.contains(kind)
        });
        let ask = chosen.map(|kind| {
            self.asked.insert(kind);
            self.ask(kind)
        });
        self.search(ask)
    }

    fn ask(&mut self, category: SearchCategory) -> Question {
        self.running += 1;
        Question {
            number: self.number,
            query: self.query.clone(),
            category,
        }
    }

    fn search(&self, ask: Option<Question>) -> Search {
        Search {
            number: self.number,
            is_new: false,
            ask,
            is_searching: self.running > 0,
        }
    }
}

/// How many results of a kind there are.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Deserialize)]
pub struct Matches {
    pub category: SearchCategory,
    pub count: usize,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Section {
    pub category: SearchCategory,
    /// From the service and not the library.
    pub is_online: bool,
    /// How many of them are listed.
    pub take: usize,
    pub has_more: bool,
}

/// The sections of the page: the library's in the order they come, each followed by the service's
/// of its kind, and then those that only the service has.
pub fn sections(filter: SearchCategory, library: &[Matches], online: &[Matches]) -> Vec<Section> {
    let is_overview = filter == SearchCategory::All;
    let section = |matches: Matches, is_online: bool| {
        let limit = match matches.category {
            _ if !is_overview => usize::MAX,
            SearchCategory::Songs => OVERVIEW_ROWS,
            _ => OVERVIEW_CARDS,
        };
        (matches.count > 0).then(|| Section {
            category: matches.category,
            is_online,
            take: matches.count.min(limit),
            has_more: matches.count > limit,
        })
    };
    let of_service = |category: SearchCategory| {
        let matches = online.iter().find(|it| it.category == category);
        matches.and_then(|it| section(*it, true))
    };
    let owned = |category| library.iter().any(|it| it.category == category);
    let first = library
        .iter()
        .flat_map(|it| [section(*it, false), of_service(it.category)]);
    let rest = ORDER
        .into_iter()
        .filter(|kind| (is_overview || filter == *kind) && !owned(*kind))
        .map(of_service);
    first.chain(rest).flatten().collect()
}

/// Something that was found and could be shown above all else.
#[derive(Debug, Clone, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Candidate {
    pub category: SearchCategory,
    pub is_online: bool,
    pub title: String,
}

/// Which of these is most likely what was meant: the one whose name is nearest to the query. Of
/// equals it is the library's, so that it does not change as the service answers, and then an artist
/// before an album before a song. The candidates come in the order they are listed.
pub fn top(query: &str, candidates: &[Candidate]) -> Option<usize> {
    let query = normalize_for_search(query);
    let nearness = |title: &str| {
        let title = normalize_for_search(title);
        match title.strip_prefix(&query) {
            _ if query.is_empty() => 3,
            Some("") => 0,
            Some(rest) if rest.starts_with(' ') => 1,
            Some(_) => 2,
            None => 3,
        }
    };
    let rank = |kind| match kind {
        SearchCategory::Artists => 0,
        SearchCategory::Albums => 1,
        SearchCategory::Playlists => 2,
        _ => 3,
    };
    let key = |(_, it): &(usize, &Candidate)| {
        let near = nearness(&it.title);
        // What matches in some other way is as well matched by its place in the list.
        let kind = if near < 3 { rank(it.category) } else { 0 };
        (near, it.is_online, kind)
    };
    let best = candidates.iter().enumerate().min_by_key(key);
    best.map(|(at, _)| at)
}

#[cfg(test)]
mod tests {
    use super::SearchCategory::{Albums, All, Artists, Playlists, Songs};
    use super::*;

    #[test]
    fn the_top_result_is_the_nearest_name() {
        let of = |category, is_online, title: &str| Candidate {
            category,
            is_online,
            title: title.into(),
        };
        let mine = of(Songs, false, "Queen of the Night");
        let song = of(Songs, false, "queen");
        let band = of(Artists, true, "Queen");
        let best = |query, of: &[&Candidate]| {
            top(query, &of.iter().map(|&it| it.clone()).collect::<Vec<_>>())
        };
        assert_eq!(best("Qu\u{e9}en", &[&mine, &band]), Some(1));
        assert_eq!(best("queen", &[&song, &band]), Some(0));
        assert_eq!(
            best("queen", &[&song, &of(Artists, false, "Queen")]),
            Some(1)
        );
        assert_eq!(
            best("que", &[&of(Songs, false, "Que Sera"), &band]),
            Some(0)
        );
        assert_eq!(
            best("night", &[&mine, &of(Artists, false, "Late night")]),
            Some(0)
        );
        assert_eq!(best("queen", &[]), None);
    }

    const APPLE: Option<Provider> = Some(Provider::AppleMusic);

    #[test]
    fn a_kind_is_read_on_once_per_search() {
        let mut page = SearchPage::default();
        let first = page.look("band", APPLE, Songs);
        assert!(first.is_new && first.is_searching);
        let ask = first.ask.expect("asks");
        assert_eq!((ask.query.as_str(), ask.category), ("band", All));
        assert_eq!(page.look("band", APPLE, Songs).ask, None);

        let further = page.answered(&ask, Some(vec![Songs, Albums])).expect("new");
        assert!(further.is_searching && !further.is_new);
        let further = further.ask.expect("reads on");
        assert_eq!(further.category, Songs);
        assert_eq!(page.look("band", APPLE, Artists).ask, None);
        assert_eq!(page.look("band", APPLE, Songs).ask, None);
        let done = page.answered(&further, Some(vec![Songs])).expect("new");
        assert_eq!((done.is_searching, done.ask), (false, None));
        assert_eq!(page.look("band", APPLE, All).ask, None);
    }

    #[test]
    fn what_failed_can_be_tried_again() {
        let mut page = SearchPage::default();
        let ask = page.look("band", APPLE, Albums).ask.expect("asks");
        let failed = page.answered(&ask, None).expect("new");
        assert!(!failed.is_searching);
        let ask = page.look("band", APPLE, Albums).ask.expect("asks again");
        let further = page.answered(&ask, Some(vec![Albums])).expect("new");
        page.answered(&further.ask.expect("reads on"), None);
        assert!(page.look("band", APPLE, Albums).ask.is_some());
    }

    #[test]
    fn an_answer_to_another_search_does_not_count() {
        let mut page = SearchPage::default();
        let ask = page.look("band", APPLE, All).ask.expect("asks");
        assert!(page.look("other", APPLE, All).is_new);
        assert_eq!(page.answered(&ask, Some(vec![Songs])), None);
        // Signed out, or with streaming off, there is nothing to ask.
        let none = page.look("other", None, All);
        assert!(none.is_new && !none.is_searching && none.ask.is_none());
        assert!(!page.look("more", None, All).is_new);
    }

    #[test]
    fn the_library_comes_first_and_the_service_fills_in() {
        let matches = |category, count| Matches { category, count };
        let library = [matches(Albums, 13), matches(Songs, 8)];
        let online = [matches(Songs, 9), matches(Albums, 0), matches(Playlists, 1)];
        let listed = |filter| -> Vec<_> {
            let all = sections(filter, &library, &online).into_iter();
            all.map(|it| (it.category, it.is_online, it.take, it.has_more))
                .collect()
        };
        assert_eq!(
            listed(All),
            [
                (Albums, false, 12, true),
                (Songs, false, 4, true),
                (Songs, true, 4, true),
                (Playlists, true, 1, false),
            ]
        );
        let songs = sections(Songs, &library[1..], &online);
        assert_eq!(songs.len(), 2);
        assert_eq!((songs[1].take, songs[1].has_more), (9, false));
    }
}
