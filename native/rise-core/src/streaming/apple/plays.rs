//! What Apple is told of the songs that were played, so that they count for the listener's history
//! and recommendations. Apple's web player says the same; the player without a browser has to do so
//! itself.

use serde_json::{json, Map, Value};

pub const ADDRESS: &str = "https://universal-activity-service.itunes.apple.com/play";
/// As the app calls itself in Apple's web player.
const APP: &str = "RiseMediaPlayer/1.0 Windows/nt 10.0; win64; x64 model/Win32 build/1";
pub const AGENT: &str = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) RiseMediaPlayer/1.0";

/// What happened to a song.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Happened {
    /// It was put on.
    Started,
    /// It goes on after a pause.
    Resumed,
    Paused,
    /// Another one was picked, or it was stopped.
    Left,
    Finished,
    Failed,
    /// It is about to be moved from here.
    MoveBegan,
    /// It was moved to here.
    MoveEnded,
}

impl Happened {
    /// Apple's number for why the sound stopped; `None` when it started.
    fn reason(self) -> Option<u8> {
        match self {
            Self::Started | Self::Resumed => None,
            Self::Paused => Some(3),
            Self::Left => Some(5),
            Self::Finished => Some(7),
            Self::Failed => Some(10),
            Self::MoveBegan => Some(12),
            Self::MoveEnded => Some(13),
        }
    }
}

/// Something that happened to a song, at this place in it.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Moment {
    pub happened: Happened,
    pub position: i64,
    /// Where the song was when something last happened to it.
    pub since: i64,
    /// When, in Unix milliseconds.
    pub at: i64,
}

/// Follows one song, and says what there is to tell of it. Lengths are milliseconds.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Play {
    pub song: String,
    pub duration: i64,
    last: i64,
    is_playing: bool,
}

impl Play {
    pub fn new(song: String, duration: i64) -> Self {
        Self {
            song,
            duration,
            last: 0,
            is_playing: false,
        }
    }

    fn moment(&mut self, happened: Happened, position: i64, at: i64) -> Moment {
        let position = position.clamp(0, self.duration.max(0));
        let since = std::mem::replace(&mut self.last, position);
        Moment {
            happened,
            position,
            since,
            at,
        }
    }

    /// The sound is there, for the first time or again. `None` when it was already.
    pub fn start(&mut self, is_new: bool, position: i64, at: i64) -> Option<Moment> {
        if std::mem::replace(&mut self.is_playing, true) {
            return None;
        }
        let happened = if is_new {
            Happened::Started
        } else {
            Happened::Resumed
        };
        Some(self.moment(happened, position, at))
    }

    /// The sound is gone. `None` when it was already.
    pub fn end(&mut self, why: Happened, position: i64, at: i64) -> Option<Moment> {
        std::mem::take(&mut self.is_playing).then(|| self.moment(why, position, at))
    }

    /// The song was moved. One that is paused only goes on from another place.
    pub fn moved(&mut self, from: i64, to: i64, at: i64) -> Vec<Moment> {
        if !self.is_playing {
            return Vec::new();
        }
        vec![
            self.moment(Happened::MoveBegan, from, at),
            self.moment(Happened::MoveEnded, to, at),
        ]
    }
}

/// Who listens, and where.
#[derive(Clone, Copy)]
pub struct Listener<'a> {
    pub developer_token: &'a str,
    pub user_token: &'a str,
    pub storefront: &'a str,
    /// In seconds; `None` when it is not known.
    pub utc_offset: Option<i32>,
}

// Tokens are secrets, and debug text ends up in logs.
impl std::fmt::Debug for Listener<'_> {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("Listener").finish_non_exhaustive()
    }
}

/// The body of the request that tells Apple. `id` is 16 digits that no other moment has, and `now`
/// is in Unix milliseconds.
pub fn report(play: &Play, moment: &Moment, listener: Listener<'_>, id: &str, now: i64) -> Vec<u8> {
    let mut about = Map::new();
    let mut set = |name: &str, value: Value| {
        about.insert(name.to_owned(), value);
    };
    set("build-version", APP.into());
    set("container-type", 0.into());
    set("developer-token", listener.developer_token.into());
    match moment.happened.reason() {
        None => {
            let is_new = moment.happened == Happened::Started;
            set("event-reason-hint-type", i32::from(is_new).into());
            set("event-type", 1.into());
            set("start-position-in-milliseconds", moment.position.into());
        }
        Some(reason) => {
            set("end-position-in-milliseconds", moment.position.into());
            set("end-reason-type", reason.into());
            set("event-type", 0.into());
            set("start-position-in-milliseconds", moment.since.into());
        }
    }
    set("feature-name", "song".into());
    set("ids", json!({ "subscription-adam-id": play.song }));
    set("internal-build", false.into());
    set("media-duration-in-milliseconds", play.duration.into());
    set("media-type", 0.into());
    set("milliseconds-since-play", (now - moment.at).max(0).into());
    set("offline", false.into());
    set("persistent-id", id.into());
    set("private-enabled", false.into());
    set("sb-enabled", true.into());
    set("siri-initiated", false.into());
    set("source-type", 10.into());
    set("store-front", listener.storefront.into());
    set("type", 1.into());
    set("user-agent", AGENT.into());
    set("user-token", listener.user_token.into());
    let offset = listener.utc_offset.unwrap_or(-1);
    set("utc-offset-in-seconds", offset.into());
    let body = json!({ "client_id": "JSCLIENT", "event_type": "JSPLAY", "data": [about] });
    body.to_string().into_bytes()
}

#[cfg(test)]
mod tests {
    use super::*;

    fn told(play: &Play, moment: &Moment) -> Value {
        let listener = Listener {
            developer_token: "dev",
            user_token: "user",
            storefront: "gb",
            utc_offset: Some(0),
        };
        let body = report(play, moment, listener, "91541a6375d3629a", 1_002);
        let body: Value = serde_json::from_slice(&body).expect("JSON");
        assert_eq!(body["client_id"], "JSCLIENT");
        assert_eq!(body["event_type"], "JSPLAY");
        body["data"][0].clone()
    }

    /// What Apple's own web player said of the same song, but for the browser it runs in.
    #[test]
    fn a_report_is_what_apples_web_player_sends() {
        let mut play = Play::new("1513219916".into(), 174_313);
        let started = play.start(true, 0, 1_000).expect("a moment");
        let expected = json!({"build-version": "RiseMediaPlayer/1.0 Windows/nt 10.0; win64; x64 model/Win32 build/1",
            "container-type": 0, "developer-token": "dev", "event-reason-hint-type": 1, "event-type": 1,
            "feature-name": "song", "ids": {"subscription-adam-id": "1513219916"}, "internal-build": false,
            "media-duration-in-milliseconds": 174_313, "media-type": 0, "offline": false,
            "persistent-id": "91541a6375d3629a", "private-enabled": false, "sb-enabled": true,
            "siri-initiated": false, "source-type": 10, "start-position-in-milliseconds": 0,
            "store-front": "gb", "type": 1, "user-agent": AGENT, "user-token": "user",
            "utc-offset-in-seconds": 0, "milliseconds-since-play": 2});
        assert_eq!(told(&play, &started), expected);

        let paused = play.end(Happened::Paused, 11_000, 1_000).expect("a moment");
        let paused = told(&play, &paused);
        assert_eq!(paused["event-type"], 0);
        assert_eq!(paused["end-reason-type"], 3);
        assert_eq!(paused["end-position-in-milliseconds"], 11_000);
        assert_eq!(paused["start-position-in-milliseconds"], 0);
        assert!(paused.get("event-reason-hint-type").is_none());

        let resumed = play.start(false, 11_000, 1_000).expect("a moment");
        let resumed = told(&play, &resumed);
        assert_eq!(resumed["event-reason-hint-type"], 0);
        assert_eq!(resumed["start-position-in-milliseconds"], 11_000);

        let left = play.end(Happened::Left, 23_000, 1_000).expect("a moment");
        let left = told(&play, &left);
        assert_eq!(left["end-reason-type"], 5);
        assert_eq!(left["start-position-in-milliseconds"], 11_000);
    }

    #[test]
    fn nothing_is_told_twice_or_of_a_silent_song() {
        let mut play = Play::new("1".into(), 100_000);
        assert_eq!(play.end(Happened::Left, 5, 0), None);
        assert!(play.moved(0, 50, 0).is_empty());
        assert!(play.start(true, 0, 0).is_some());
        assert_eq!(play.start(false, 10, 0), None);
        let moved = play.moved(10_000, 60_000, 0);
        assert_eq!((moved[0].since, moved[0].position), (0, 10_000));
        assert_eq!((moved[1].since, moved[1].position), (10_000, 60_000));
        let end = play.end(Happened::Finished, 100_400, 0).expect("the end");
        assert_eq!((end.since, end.position), (60_000, 100_000));
        assert_eq!(play.end(Happened::Left, 100_000, 0), None);
    }
}
