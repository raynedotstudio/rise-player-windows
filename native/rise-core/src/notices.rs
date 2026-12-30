//! Which notices a player shows over its window.

use serde::{Deserialize, Serialize};

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum Kind {
    Error,
    Status,
    /// A change needs the app to start again.
    Restart,
    /// An offer to go on from where the item was left.
    Resume,
    /// A library of a streaming service is being read.
    Reading,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Notice {
    pub kind: Kind,
    /// It goes away by itself, and shows how long it still has.
    pub is_timed: bool,
}

/// What there is to tell.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase", default)]
#[allow(clippy::struct_excessive_bools)] // Any of them can go together.
pub struct News {
    pub has_error: bool,
    pub has_status: bool,
    pub needs_restart: bool,
    pub can_resume: bool,
    pub is_reading: bool,
    /// The setting for how long a notice stays; 0 is until it is closed.
    pub seconds: u32,
}

/// The notices to show, from the top. After an error nothing else is asked of the listener. Errors
/// and the question to start again wait for an answer.
pub fn shown(news: &News) -> Vec<Notice> {
    let is_calm = !news.has_error;
    let all = [
        (Kind::Error, news.has_error, false),
        (Kind::Status, news.has_status, true),
        (Kind::Restart, news.needs_restart && is_calm, false),
        (Kind::Resume, news.can_resume && is_calm, true),
        (Kind::Reading, news.is_reading, false),
    ];
    let wanted = all.into_iter().filter(|(_, is_wanted, _)| *is_wanted);
    let notice = |(kind, _, can_go)| Notice {
        kind,
        is_timed: can_go && news.seconds > 0,
    };
    wanted.map(notice).collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    const ALL: News = News {
        has_error: true,
        has_status: true,
        needs_restart: true,
        can_resume: true,
        is_reading: true,
        seconds: 5,
    };

    fn kinds(news: News) -> Vec<(Kind, bool)> {
        let notices = shown(&news).into_iter();
        notices
            .map(|notice| (notice.kind, notice.is_timed))
            .collect()
    }

    #[test]
    fn an_error_comes_first_and_leaves_out_questions() {
        let expected = [
            (Kind::Error, false),
            (Kind::Status, true),
            (Kind::Reading, false),
        ];
        assert_eq!(kinds(ALL), expected);
        assert!(shown(&News::default()).is_empty());
    }

    #[test]
    fn only_what_needs_no_answer_goes_by_itself() {
        let news = News {
            has_error: false,
            is_reading: false,
            ..ALL
        };
        let expected = [
            (Kind::Status, true),
            (Kind::Restart, false),
            (Kind::Resume, true),
        ];
        assert_eq!(kinds(news), expected);
        let stays = kinds(News { seconds: 0, ..news });
        assert!(stays.iter().all(|(_, is_timed)| !is_timed));
    }
}
