//! Conducts what is played: which engine an item goes to, which of several things that were opened
//! is the one that counts, what is done when it fails or ends, and what to read of it as it plays.
//!
//! It holds no engine and never waits. A shell does what it is told and says how that went, so the
//! rules are the same whatever draws the picture and wherever the sound comes from.

use std::time::{Duration, Instant};

use serde::{Deserialize, Serialize};

use super::elsewhere::Following;
use super::opening::{obstacle, Refusal};
use super::session::runs_out;
use super::transport::{previous, Previous};
use super::upcoming::Course;
use super::{PlaybackQueue, RepeatMode, TrackEndAction};
use crate::media::source::{is, kinds_of};
use crate::text::same_ignoring_case;

/// What is not worth reading at every tick is read this often.
const SLOW: Duration = Duration::from_millis(1500);

/// What plays an item.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Engine {
    /// The app's own player.
    #[default]
    Player,
    /// The services' players, each for its own songs only.
    AppleMusic,
    Spotify,
}

impl Engine {
    pub fn of(path: &str) -> Self {
        let kinds = kinds_of(path);
        if kinds & is::APPLE_MUSIC != 0 {
            Self::AppleMusic
        } else if kinds & is::SPOTIFY != 0 {
            Self::Spotify
        } else {
            Self::Player
        }
    }
}

/// What to find out about an item while it opens.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum LookUp {
    /// It says so itself.
    Nothing,
    /// What it is called is known, or its player will say so.
    Cover,
    /// It is a link of which nothing is known.
    Details,
}

/// How the current item of the queue is opened.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Start {
    /// Tells this from what is opened before and after it.
    pub number: u64,
    pub path: String,
    /// Why it is not even tried.
    pub refusal: Option<Refusal>,
    pub engine: Engine,
    /// The engine that played before, to be stopped, so that two never play at once.
    pub leaves: Option<Engine>,
    pub look_up: LookUp,
}

/// Why an item did not open.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Failure {
    /// Its service cannot play it here, which another source may.
    Unavailable,
    Other,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum AfterFailure {
    /// Something else was opened since, whose state must not be touched.
    Nothing,
    /// Look for the same song somewhere else. It stays on screen meanwhile.
    FindCopy,
    /// Close it, and say what went wrong.
    Close,
}

/// What the app's own player missed while a service's player was at work.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Missed {
    /// Another speed was chosen.
    pub speed: bool,
    /// Whether an item repeats by itself, when that is not what the player was told last.
    pub repeats: Option<bool>,
}

/// What follows an item that is over.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum AfterEnd {
    /// It was not the item that plays now.
    Nothing,
    Replay,
    /// As if the listener had pressed Next.
    Next,
    Stop,
}

/// Which way the listener goes, and what the open item allows.
#[derive(Debug, Clone, Copy, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Move {
    pub is_forward: bool,
    pub repeats_all: bool,
    pub is_shuffling: bool,
    /// The item goes on by itself, such as a radio station, and can be moved to its next song.
    pub can_skip: bool,
    pub can_seek: bool,
    /// Whether the listener has Previous start a song again first.
    pub restarts_first: bool,
    pub position_ms: i64,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum Moved {
    Nowhere,
    /// Start the item again.
    ToStart,
    /// Have its player skip to its next song.
    Inside,
    /// The queue has moved: open its current item.
    ToOther,
}

/// Where the open item is.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Now {
    pub is_playing: bool,
    pub is_seekable: bool,
    pub position_ms: i64,
    pub duration_ms: i64,
    /// Whether the app's own player has it open and takes questions.
    pub is_ready: bool,
}

/// What to do at this tick.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Tick {
    /// Go on from where it was left the last time.
    pub resume_at_ms: Option<i64>,
    /// Remember where it is, for the next time.
    pub keeps_place: bool,
    /// Read what changes seldom.
    pub is_slow: bool,
    pub equaliser: bool,
    /// Read subtitles, speed and the like.
    pub readings: bool,
    pub tracks: bool,
    pub chapters: bool,
    pub shape: bool,
}

/// What the end of loading an album or playlist means.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Loaded {
    /// Nothing else was loaded instead.
    pub is_newest: bool,
    /// The player is not busy any more. An item that was opened, or another album, says so itself.
    pub ends_busy: bool,
}

/// The queue that Smart queue looks for songs for.
#[derive(Debug)]
struct Extending {
    path: String,
    len: usize,
}

#[derive(Debug, Default)]
pub struct Conductor {
    loads: u64,
    /// The album or playlist whose songs are being found.
    loading: Option<u64>,
    /// What had been opened last when the newest of those began.
    loading_after: u64,
    extending: Option<Extending>,
    pub(super) following: Following,
    engine: Engine,
    number: u64,
    resume_at_ms: i64,
    has_other_speed: bool,
    player_repeats: bool,
    equaliser: i64,
    ticked_slowly: Option<Instant>,
    read_equaliser: Option<Instant>,
    knows_chapters: bool,
    knows_shape: bool,
    last_position_ms: Option<i64>,
}

fn is_due(last: Option<Instant>, now: Instant) -> bool {
    last.is_none_or(|last| now.saturating_duration_since(last) >= SLOW)
}

impl Conductor {
    /// Begins to open the current item. Whatever was being opened does not count any more.
    /// `is_known` is whether the shell knows what a streamed song is called. `None` when the queue
    /// is empty.
    pub fn open(
        &mut self,
        queue: &PlaybackQueue,
        is_streaming_on: bool,
        has_yt_dlp: bool,
        is_known: bool,
    ) -> Option<Start> {
        let path = queue.current()?;
        self.number += 1;
        self.resume_at_ms = 0;
        let refusal = obstacle(path, is_streaming_on, has_yt_dlp);
        let before = self.engine;
        if refusal.is_none() {
            self.engine = Engine::of(path);
        }
        let kinds = kinds_of(path);
        let look_up = if refusal.is_some() {
            LookUp::Nothing
        } else if is_known || kinds & is::SPOTIFY != 0 {
            LookUp::Cover
        } else if kinds & is::STREAM != 0 {
            LookUp::Details
        } else {
            LookUp::Nothing
        };
        Some(Start {
            number: self.number,
            path: path.to_owned(),
            refusal,
            engine: self.engine,
            leaves: Some(before).filter(|before| *before != self.engine),
            look_up,
        })
    }

    /// An album or playlist is asked for: its songs are being found. What was loading before does not
    /// count any more. Gives the number to end it by.
    pub fn begin_loading(&mut self) -> u64 {
        self.loads += 1;
        self.loading = Some(self.loads);
        self.loading_after = self.number;
        self.loads
    }

    /// The songs of what was loading are not wanted any more.
    pub fn stop_loading(&mut self) {
        self.loading = None;
    }

    /// All songs that could be found have been, or there were none.
    pub fn end_loading(&mut self, number: u64) -> Loaded {
        let is_newest = self.loading.take_if(|newest| *newest == number).is_some();
        Loaded {
            is_newest,
            // One that was stopped still has to, when nothing was opened in its place.
            ends_busy: self.loading.is_none() && self.loading_after == self.number,
        }
    }

    /// Whether Smart queue is to look for songs now: the last one plays, and none are coming. It
    /// does so once at a time, until [`Conductor::end_extending`].
    pub fn begin_extending(
        &mut self,
        queue: &PlaybackQueue,
        repeat: RepeatMode,
        shuffling: bool,
        is_video: bool,
    ) -> bool {
        let is_at_work = self.extending.is_some() || self.loading.is_some() || self.is_following();
        if is_at_work || is_video || !runs_out(queue, repeat, shuffling) {
            return false;
        }
        self.extending = queue.current().map(|path| Extending {
            path: path.to_owned(),
            len: queue.files().len(),
        });
        self.extending.is_some()
    }

    /// Smart queue is done looking. Whether the queue is still the one it looked for: only then may
    /// what it found be added.
    pub fn end_extending(&mut self, queue: &PlaybackQueue) -> bool {
        self.extending.take().is_some_and(|it| {
            let current = queue.current();
            it.len == queue.files().len()
                && current.is_some_and(|path| same_ignoring_case(path, &it.path))
        })
    }

    /// Whether nothing was opened after this.
    pub fn is_newest(&self, number: u64) -> bool {
        self.number == number
    }

    /// The number of what was opened last.
    pub fn newest(&self) -> u64 {
        self.number
    }

    /// The item is open. `None` when something else was opened since.
    pub fn opened(&mut self, number: u64, repeats: bool) -> Option<Missed> {
        if !self.is_newest(number) {
            return None;
        }
        if self.engine != Engine::Player {
            return Some(Missed::default());
        }
        let is_told = std::mem::replace(&mut self.player_repeats, repeats) == repeats;
        Some(Missed {
            speed: std::mem::take(&mut self.has_other_speed),
            repeats: (!is_told).then_some(repeats),
        })
    }

    /// The app's own player was told whether to repeat the item.
    pub fn told_repeat(&mut self, repeats: bool) {
        self.player_repeats = repeats;
    }

    pub fn failed(&self, number: u64, why: Failure) -> AfterFailure {
        match why {
            _ if !self.is_newest(number) => AfterFailure::Nothing,
            Failure::Unavailable => AfterFailure::FindCopy,
            Failure::Other => AfterFailure::Close,
        }
    }

    /// Puts a copy from another source in the place of a song that did not open. False when
    /// something else was opened, or the queue has moved on, since.
    pub fn play_copy(
        &self,
        queue: &mut PlaybackQueue,
        number: u64,
        path: &str,
        copy: &str,
    ) -> bool {
        let is_current = queue
            .current()
            .is_some_and(|it| same_ignoring_case(it, path));
        if !self.is_newest(number) || !is_current {
            return false;
        }
        queue.replace_song(path, copy);
        true
    }

    /// An engine says that its item is over. One that was switched away from can still do so.
    pub fn ended(&self, queue: &PlaybackQueue, engine: Engine, course: Course) -> AfterEnd {
        if engine != self.engine || queue.is_empty() {
            return AfterEnd::Nothing;
        }
        match queue.at_end(course) {
            TrackEndAction::ReplayCurrent => AfterEnd::Replay,
            TrackEndAction::Advance => AfterEnd::Next,
            TrackEndAction::Stop => AfterEnd::Stop,
        }
    }

    /// The item is to go on from here once it can be sought in.
    pub fn resume_at(&mut self, position_ms: i64) {
        self.resume_at_ms = position_ms;
    }

    /// The listener chose a speed that the app's own player does not know of.
    pub fn chose_other_speed(&mut self) {
        self.has_other_speed = true;
    }

    /// The app's own player sounds as it does in this version of the equaliser's settings.
    pub fn equaliser_set(&mut self, revision: i64) {
        self.equaliser = revision;
    }

    /// Whether the equaliser's settings, as they were read just now, are new.
    pub fn equaliser_changed(&mut self, revision: i64) -> bool {
        let is_new = revision != 0 && revision != self.equaliser;
        if is_new {
            self.equaliser = revision;
        }
        is_new
    }

    /// Another item is shown, of which nothing has been read.
    pub fn show_other(&mut self) {
        self.knows_chapters = false;
        self.knows_shape = false;
    }

    /// The next tick reads everything.
    pub fn look_again(&mut self) {
        self.ticked_slowly = None;
    }

    pub fn tick(&mut self, now: Now, at: Instant) -> Tick {
        let is_player = self.engine == Engine::Player;
        let is_ready = is_player && now.is_ready;
        let has_length = now.is_seekable && now.duration_ms > 0;
        let is_slow = is_due(self.ticked_slowly, at);
        if is_slow {
            self.ticked_slowly = Some(at);
        }
        let equaliser = is_slow && is_player && is_due(self.read_equaliser, at);
        if equaliser {
            self.read_equaliser = Some(at);
        }
        let resumes = has_length && self.resume_at_ms > 0;
        let resume_at_ms =
            resumes.then(|| std::mem::take(&mut self.resume_at_ms).min(now.duration_ms));
        let has_moved = self.last_position_ms.replace(now.position_ms) != Some(now.position_ms);
        let chapters = is_ready && now.duration_ms > 1 && !self.knows_chapters;
        self.knows_chapters |= chapters;
        let shape = is_slow || !self.knows_shape;
        self.knows_shape = true;
        Tick {
            resume_at_ms,
            keeps_place: has_length && (now.is_playing || has_moved || resumes),
            is_slow,
            equaliser,
            readings: is_ready && (now.is_playing || is_slow),
            tracks: is_ready && is_slow,
            chapters,
            shape,
        }
    }
}

impl PlaybackQueue {
    /// Does what Next or Previous does to the queue.
    pub fn go(&mut self, to: Move) -> Moved {
        let (all, shuffling) = (to.repeats_all, to.is_shuffling);
        let moved = if to.is_forward {
            if to.can_skip {
                return Moved::Inside;
            }
            self.can_step_next(all, shuffling) && self.step_next(all, shuffling)
        } else {
            let has_one_before = self.can_step_previous(all, shuffling);
            match previous(
                has_one_before,
                to.can_seek,
                to.restarts_first,
                to.position_ms,
            ) {
                Previous::Nothing => false,
                Previous::Restart => return Moved::ToStart,
                Previous::Step => self.step_previous(all, shuffling),
            }
        };
        if moved {
            Moved::ToOther
        } else {
            Moved::Nowhere
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::playback::elsewhere::{AfterSent, Sent};

    const SPOTIFY: &str = "spotify:track:4uLU6hMCjMI75M1A2tKUQC";
    const APPLE: &str = "applemusic://song/123";
    const COURSE: Course = Course {
        repeat: RepeatMode::Off,
        is_shuffling: false,
        stops_after: false,
    };

    fn queue(paths: &[&str]) -> PlaybackQueue {
        let mut queue = PlaybackQueue::new(1);
        queue.replace(paths.iter().map(|&path| path.to_owned()).collect(), 0);
        queue
    }

    fn open(conductor: &mut Conductor, path: &str, is_known: bool) -> Start {
        let start = conductor.open(&queue(&[path]), true, true, is_known);
        start.expect("something to open")
    }

    #[test]
    fn each_item_goes_to_its_engine() {
        let mut conductor = Conductor::default();
        let mut go = |path: &str, is_known| {
            let start = open(&mut conductor, path, is_known);
            (start.engine, start.leaves, start.look_up)
        };
        let player = Engine::Player;
        assert_eq!(go("a.mp3", false), (player, None, LookUp::Nothing));
        let link = "https://a.com/b.mp3";
        assert_eq!(go(link, false), (player, None, LookUp::Details));
        assert_eq!(go(link, true), (player, None, LookUp::Cover));
        let from_player = (Engine::Spotify, Some(player), LookUp::Cover);
        assert_eq!(go(SPOTIFY, false), from_player);
        let from_spotify = (Engine::AppleMusic, Some(Engine::Spotify), LookUp::Cover);
        assert_eq!(go(APPLE, true), from_spotify);
        // A station's player says which song is on.
        let station = go("applemusic://station/ra.1", false);
        assert_eq!(station, (Engine::AppleMusic, None, LookUp::Nothing));
        assert!(Conductor::default()
            .open(&PlaybackQueue::new(1), true, true, true)
            .is_none());
    }

    #[test]
    fn what_is_refused_leaves_the_engine_alone() {
        let mut conductor = Conductor::default();
        let start = conductor.open(&queue(&[SPOTIFY]), false, true, true);
        let start = start.expect("a start");
        assert_eq!(start.refusal, Some(Refusal::StreamingIsOff));
        assert_eq!((start.engine, start.leaves), (Engine::Player, None));
    }

    #[test]
    fn only_the_newest_counts() {
        let mut conductor = Conductor::default();
        let old = open(&mut conductor, "a.mp3", false).number;
        let new = open(&mut conductor, "b.mp3", false).number;
        assert!(conductor.opened(old, false).is_none() && conductor.opened(new, false).is_some());
        let after = |number, why| conductor.failed(number, why);
        assert_eq!(after(old, Failure::Unavailable), AfterFailure::Nothing);
        assert_eq!(after(old, Failure::Other), AfterFailure::Nothing);
        assert_eq!(after(new, Failure::Unavailable), AfterFailure::FindCopy);
        assert_eq!(after(new, Failure::Other), AfterFailure::Close);
    }

    #[test]
    fn a_copy_takes_the_place_of_a_song_that_is_still_wanted() {
        let mut conductor = Conductor::default();
        let mut list = queue(&[SPOTIFY, "b.mp3"]);
        let mut start = || conductor.open(&list, true, true, true).expect("a start");
        let (old, new) = (start().number, start().number);
        assert!(!conductor.play_copy(&mut list, old, SPOTIFY, "copy"));
        assert!(!conductor.play_copy(&mut list, new, "b.mp3", "copy"));
        assert!(conductor.play_copy(&mut list, new, SPOTIFY, "copy"));
        assert_eq!(list.current(), Some("copy"));
    }

    #[test]
    fn the_end_of_the_song_that_plays_moves_the_queue() {
        let mut conductor = Conductor::default();
        let mut list = queue(&["a.mp3", "b.mp3"]);
        let end = |conductor: &Conductor, list: &PlaybackQueue, course| {
            conductor.ended(list, Engine::Player, course)
        };
        assert_eq!(end(&conductor, &list, COURSE), AfterEnd::Next);
        let stops = Course {
            stops_after: true,
            ..COURSE
        };
        assert_eq!(end(&conductor, &list, stops), AfterEnd::Stop);
        let repeats = Course {
            repeat: RepeatMode::One,
            ..COURSE
        };
        assert_eq!(end(&conductor, &list, repeats), AfterEnd::Replay);
        assert!(list.set_index(1).is_ok());
        assert_eq!(end(&conductor, &list, COURSE), AfterEnd::Stop);
        open(&mut conductor, SPOTIFY, true);
        assert_eq!(end(&conductor, &list, repeats), AfterEnd::Nothing);
    }

    #[test]
    fn next_and_previous_move_the_queue() {
        let mut list = queue(&["a", "b"]);
        let forward = Move {
            is_forward: true,
            repeats_all: false,
            is_shuffling: false,
            can_skip: false,
            can_seek: true,
            restarts_first: true,
            position_ms: 5000,
        };
        let skips = Move {
            can_skip: true,
            ..forward
        };
        let back = Move {
            is_forward: false,
            ..forward
        };
        let at_start = Move {
            position_ms: 0,
            ..back
        };
        assert_eq!((list.go(skips), list.index()), (Moved::Inside, 0));
        assert_eq!((list.go(forward), list.index()), (Moved::ToOther, 1));
        assert_eq!((list.go(forward), list.index()), (Moved::Nowhere, 1));
        assert_eq!((list.go(back), list.index()), (Moved::ToStart, 1));
        assert_eq!((list.go(at_start), list.index()), (Moved::ToOther, 0));
        assert_eq!(list.go(at_start), Moved::ToStart);
        let cannot_seek = Move {
            can_seek: false,
            ..back
        };
        assert_eq!(list.go(cannot_seek), Moved::Nowhere);
    }

    #[test]
    fn the_player_is_told_what_it_missed() {
        let mut conductor = Conductor::default();
        conductor.chose_other_speed();
        let mut missed = |path: &str, repeats| {
            let number = open(&mut conductor, path, true).number;
            let missed = conductor.opened(number, repeats);
            missed.map(|it| (it.speed, it.repeats))
        };
        assert_eq!(missed(APPLE, true), Some((false, None)));
        assert_eq!(missed("a.mp3", true), Some((true, Some(true))));
        assert_eq!(missed("a.mp3", true), Some((false, None)));
        assert_eq!(missed("a.mp3", false), Some((false, Some(false))));
        conductor.told_repeat(true);
        let number = open(&mut conductor, "a.mp3", true).number;
        assert_eq!(conductor.opened(number, true), Some(Missed::default()));
    }

    #[test]
    fn a_tick_reads_no_more_than_it_has_to() {
        let mut conductor = Conductor::default();
        let start = Instant::now();
        let tick = |conductor: &mut Conductor, now, ms| {
            conductor.tick(now, start + Duration::from_millis(ms))
        };
        let playing = Now {
            is_playing: true,
            is_seekable: true,
            position_ms: 10,
            duration_ms: 1000,
            is_ready: true,
        };
        let all = Tick {
            resume_at_ms: None,
            keeps_place: true,
            is_slow: true,
            equaliser: true,
            readings: true,
            tracks: true,
            chapters: true,
            shape: true,
        };
        assert_eq!(tick(&mut conductor, playing, 0), all);
        let few = Tick {
            keeps_place: true,
            readings: true,
            ..Tick::default()
        };
        assert_eq!(tick(&mut conductor, playing, 1400), few);
        let paused = Now {
            is_playing: false,
            ..playing
        };
        assert_eq!(tick(&mut conductor, paused, 1450), Tick::default());
        let slow = tick(&mut conductor, paused, 1500);
        assert!(slow.is_slow && slow.equaliser && slow.tracks && !slow.keeps_place);
        assert!(!slow.chapters);
        // Asked for again, as after a choice of track: not the equaliser's file.
        conductor.look_again();
        let again = tick(&mut conductor, paused, 1600);
        assert!(again.tracks && !again.equaliser);
        conductor.show_other();
        let other = tick(&mut conductor, paused, 1700);
        assert!(other.chapters && other.shape && !other.is_slow);
    }

    #[test]
    fn an_item_resumes_once_it_can() {
        let mut conductor = Conductor::default();
        conductor.resume_at(5000);
        let mut now = Now::default();
        let at = Instant::now();
        assert_eq!(conductor.tick(now, at).resume_at_ms, None);
        now.is_seekable = true;
        now.duration_ms = 4000;
        let tick = conductor.tick(now, at);
        assert_eq!((tick.resume_at_ms, tick.keeps_place), (Some(4000), true));
        assert_eq!(conductor.tick(now, at).resume_at_ms, None);
        // It was meant for the item before.
        conductor.resume_at(5000);
        open(&mut conductor, "a.mp3", false);
        assert_eq!(conductor.tick(now, at).resume_at_ms, None);
    }

    #[test]
    fn the_equaliser_is_followed_when_it_changes() {
        let mut conductor = Conductor::default();
        assert!(!conductor.equaliser_changed(0));
        assert!(conductor.equaliser_changed(3) && !conductor.equaliser_changed(3));
        conductor.equaliser_set(4);
        assert!(!conductor.equaliser_changed(4));
    }

    #[test]
    fn a_newer_album_takes_over_from_an_older_one() {
        let mut conductor = Conductor::default();
        let loaded = |is_newest, ends_busy| Loaded {
            is_newest,
            ends_busy,
        };
        let (old, new) = (conductor.begin_loading(), conductor.begin_loading());
        assert_eq!(conductor.end_loading(old), loaded(false, false));
        assert_eq!(conductor.end_loading(new), loaded(true, true));
        // Its first song was opened, which says itself when it is there.
        let opened = conductor.begin_loading();
        open(&mut conductor, "a.mp3", false);
        assert_eq!(conductor.end_loading(opened), loaded(true, false));
        let stopped = conductor.begin_loading();
        conductor.stop_loading();
        assert_eq!(conductor.end_loading(stopped), loaded(false, true));
    }

    fn sent(path: &str, is_elsewhere: bool) -> Sent {
        Sent {
            path: path.into(),
            is_elsewhere,
        }
    }

    #[test]
    fn a_sent_song_is_gone_on_to_or_opened_alone() {
        let mut conductor = Conductor::default();
        let mut songs = queue(&[
            "spotify:track:1111111111111111111111",
            "spotify:track:2222222222222222222222",
            "a.mp3",
        ]);
        let two = sent("spotify:track:2222222222222222222222", true);
        let busy = conductor.sent(&mut songs, two.clone(), true, true, false);
        assert_eq!(busy.expect("busy"), AfterSent::Nothing);
        assert_eq!(conductor.sent_while_busy(), Some(two.clone()));
        assert_eq!(conductor.sent_while_busy(), None);

        let known = conductor.sent(&mut songs, two.clone(), false, true, false);
        assert_eq!(
            known.expect("known"),
            AfterSent::OpenCurrent { forward: true }
        );
        assert_eq!(songs.index(), 1);
        let back = conductor.sent(
            &mut songs,
            sent("spotify:track:1111111111111111111111", false),
            false,
            true,
            false,
        );
        assert_eq!(
            back.expect("back"),
            AfterSent::OpenCurrent { forward: false }
        );

        // Each new song takes over from the one before it.
        let first = conductor.sent(
            &mut songs,
            sent("spotify:track:8888888888888888888888", true),
            false,
            true,
            false,
        );
        assert_eq!(first.expect("first"), AfterSent::OpenAlone { turn: 3 });
        let second = conductor.sent(
            &mut songs,
            sent("spotify:track:9999999999999999999999", true),
            false,
            true,
            false,
        );
        assert_eq!(second.expect("second"), AfterSent::OpenAlone { turn: 4 });
        assert!(!conductor.end_following(3));
        assert!(conductor.is_following());
        assert!(!conductor.begin_extending(&queue(&["a.mp3"]), RepeatMode::Off, false, false));
        assert!(conductor.end_following(4));
        assert!(!conductor.is_following());

        // A file that plays here is only given up for a song that is to play here.
        songs.jump_to(2, false).expect("jump");
        let elsewhere = conductor.sent(&mut songs, two.clone(), false, true, false);
        assert_eq!(elsewhere.expect("elsewhere"), AfterSent::Nothing);
        let here = conductor.sent(
            &mut songs,
            sent("spotify:track:2222222222222222222222", false),
            false,
            true,
            false,
        );
        assert_eq!(
            here.expect("here"),
            AfterSent::OpenCurrent { forward: false }
        );
    }

    #[test]
    fn smart_queue_looks_once_and_only_for_the_queue_there_is() {
        let mut conductor = Conductor::default();
        let mut last = queue(&["a.mp3"]);
        let off = RepeatMode::Off;
        assert!(!conductor.begin_extending(&queue(&["a", "b"]), off, false, false));
        assert!(!conductor.begin_extending(&last, off, false, true));
        assert!(!conductor.begin_extending(&last, RepeatMode::All, false, false));
        conductor.begin_loading();
        assert!(!conductor.begin_extending(&last, off, false, false));
        conductor.stop_loading();

        assert!(conductor.begin_extending(&last, off, false, false));
        assert!(!conductor.begin_extending(&last, off, false, false));
        assert!(conductor.end_extending(&last));
        assert!(!conductor.end_extending(&last));
        assert!(conductor.begin_extending(&last, off, false, false));
        last.append(vec!["mine.mp3".into()]);
        assert!(!conductor.end_extending(&last));
    }
}
