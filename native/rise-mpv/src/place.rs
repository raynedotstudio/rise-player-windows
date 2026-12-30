//! Where the open item is, for a shell that asks from the thread it draws on. mpv answers between
//! its other work, so what is known is given at once and read again in the background. Seeks and
//! what follows go to mpv from there too, and only the latest of each.

use std::sync::{Arc, Condvar, Mutex, Weak};
use std::time::Instant;

use crate::meter::lock;
use crate::player::{NextSong, State};

/// What the player is asked in the background.
pub(crate) trait Deck: Send + Sync + 'static {
    /// Where the item is, and how fast it goes on. It stands still while a stream waits for more.
    fn read(&self) -> (State, f64);
    /// Goes to a place in what was open at `opened`.
    fn seek_in(&self, position_ms: i64, opened: u64);
    fn put_next(self: &Arc<Self>, next: Option<NextSong>, opened: u64);
}

#[derive(Default)]
struct Known {
    state: State,
    rate: f64,
    at: Option<Instant>,
    /// Goes up with every seek, so that a state read before one does not take its place.
    seeks: u64,
    seek_to: Option<(i64, u64)>,
    is_seeking: bool,
    is_reading: bool,
    next: Option<(Option<NextSong>, u64)>,
    is_running: bool,
    closed: bool,
}

impl Known {
    /// It has played on since it was read.
    fn now(&self) -> State {
        let Some(at) = self.at.filter(|_| self.state.playing && !self.is_seeking) else {
            return self.state;
        };
        let played = (at.elapsed().as_secs_f64() * 1000.0 * self.rate) as i64;
        let mut position_ms = self.state.position_ms + played;
        if self.state.duration_ms > 0 {
            position_ms = position_ms.min(self.state.position_ms.max(self.state.duration_ms));
        }
        State {
            position_ms,
            ..self.state
        }
    }

    fn has_work(&self) -> bool {
        self.seek_to.is_some() || self.next.is_some() || self.is_reading || self.is_seeking
    }
}

pub(crate) struct Place {
    known: Mutex<Known>,
    changed: Condvar,
}

impl Place {
    pub(crate) fn new() -> Self {
        Self {
            known: Mutex::new(Known::default()),
            changed: Condvar::new(),
        }
    }

    /// Never waits for mpv.
    pub(crate) fn now<D: Deck>(self: &Arc<Self>, deck: &Arc<D>) -> State {
        let mut known = lock(&self.known);
        let state = known.now();
        if !known.is_reading && !known.is_seeking {
            known.is_reading = true;
            self.work(&mut known, deck);
        }
        state
    }

    /// Has it read again, without waiting for that.
    pub(crate) fn refresh<D: Deck>(self: &Arc<Self>, deck: &Arc<D>) {
        let mut known = lock(&self.known);
        known.is_reading = true;
        self.work(&mut known, deck);
    }

    /// Reads it. This waits for mpv.
    pub(crate) fn read(&self, deck: &impl Deck) {
        let seeks = lock(&self.known).seeks;
        let (state, rate) = deck.read();
        let mut known = lock(&self.known);
        if known.seeks == seeks {
            known.state = state;
            known.rate = rate;
            known.at = Some(Instant::now());
        }
    }

    /// Shown there at once. While a seek bar is dragged, only the latest place is gone to.
    pub(crate) fn seek<D: Deck>(self: &Arc<Self>, position_ms: i64, opened: u64, deck: &Arc<D>) {
        let mut known = lock(&self.known);
        known.state.position_ms = position_ms.max(0);
        known.at = Some(Instant::now());
        known.seeks += 1;
        known.seek_to = Some((position_ms, opened));
        known.is_seeking = true;
        self.work(&mut known, deck);
    }

    pub(crate) fn set_next<D: Deck>(
        self: &Arc<Self>,
        next: Option<NextSong>,
        opened: u64,
        deck: &Arc<D>,
    ) {
        let mut known = lock(&self.known);
        known.next = Some((next, opened));
        self.work(&mut known, deck);
    }

    pub(crate) fn close(&self) {
        lock(&self.known).closed = true;
        self.changed.notify_all();
    }

    /// Wakes the thread that does it, which there is from the first time on.
    fn work<D: Deck>(self: &Arc<Self>, known: &mut Known, deck: &Arc<D>) {
        if known.is_running || known.closed {
            self.changed.notify_all();
            return;
        }
        let (place, deck) = (Arc::clone(self), Arc::downgrade(deck));
        let started = std::thread::Builder::new()
            .name("Rise position".to_owned())
            .spawn(move || place.run(&deck));
        known.is_running = started.is_ok();
    }

    fn run<D: Deck>(&self, deck: &Weak<D>) {
        loop {
            let mut known = self
                .changed
                .wait_while(lock(&self.known), |known| {
                    !known.closed && !known.has_work()
                })
                .unwrap_or_else(std::sync::PoisonError::into_inner);
            if known.closed {
                return;
            }
            let (seek_to, next) = (known.seek_to.take(), known.next.take());
            if seek_to.is_none() {
                known.is_seeking = false;
            }
            drop(known);
            let Some(deck) = deck.upgrade() else { return };
            if let Some((next, opened)) = next {
                deck.put_next(next, opened);
            }
            if let Some((position_ms, opened)) = seek_to {
                deck.seek_in(position_ms, opened);
                // Another one may have come meanwhile. It is read once there is none.
                lock(&self.known).is_reading = true;
                continue;
            }
            if lock(&self.known).is_reading {
                self.read(&*deck);
                lock(&self.known).is_reading = false;
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::mpsc::{channel, Receiver, Sender};
    use std::time::Duration;

    #[derive(Debug, PartialEq)]
    enum Did {
        Seek(i64),
        Next(Option<String>),
    }

    /// Each seek waits until it is let go of.
    struct Tape {
        state: Mutex<(State, f64)>,
        did: Sender<Did>,
        gate: Mutex<Receiver<()>>,
    }

    impl Deck for Tape {
        fn read(&self) -> (State, f64) {
            *lock(&self.state)
        }

        fn seek_in(&self, position_ms: i64, _: u64) {
            let _ = self.did.send(Did::Seek(position_ms));
            let _ = lock(&self.gate).recv_timeout(Duration::from_secs(5));
            lock(&self.state).0.position_ms = position_ms;
        }

        fn put_next(self: &Arc<Self>, next: Option<NextSong>, _: u64) {
            let _ = self.did.send(Did::Next(next.map(|next| next.path)));
        }
    }

    fn stage(playing: bool, rate: f64) -> (Arc<Place>, Arc<Tape>, Receiver<Did>, Sender<()>) {
        let (did, done) = channel();
        let (open, gate) = channel();
        let state = State {
            playing,
            seekable: true,
            position_ms: 1000,
            duration_ms: 60_000,
        };
        let tape = Arc::new(Tape {
            state: Mutex::new((state, rate)),
            did,
            gate: Mutex::new(gate),
        });
        (Arc::new(Place::new()), tape, done, open)
    }

    fn settled(place: &Place) {
        for _ in 0..500 {
            if !lock(&place.known).has_work() {
                return;
            }
            std::thread::sleep(Duration::from_millis(10));
        }
        panic!("it never came to rest");
    }

    #[test]
    fn it_plays_on_between_two_looks() {
        let (place, tape, ..) = stage(true, 2.0);
        assert_eq!(place.now(&tape), State::default(), "nothing is known yet");
        settled(&place);
        std::thread::sleep(Duration::from_millis(100));
        let now = lock(&place.known).now().position_ms;
        assert!((1200..5000).contains(&now), "{now}");
        // Not past the end.
        lock(&place.known).state.duration_ms = 1100;
        assert_eq!(lock(&place.known).now().position_ms, 1100);
        // Nor while it waits for more, or is paused.
        lock(&place.known).rate = 0.0;
        assert_eq!(lock(&place.known).now().position_ms, 1000);
        place.close();
    }

    #[test]
    fn only_the_latest_of_many_seeks_is_followed() {
        let (place, tape, done, open) = stage(false, 0.0);
        place.seek(5000, 1, &tape);
        assert_eq!(done.recv(), Ok(Did::Seek(5000)));
        for to in [6000, 7000, 8000] {
            place.seek(to, 1, &tape);
            assert_eq!(place.now(&tape).position_ms, to, "shown there at once");
        }
        open.send(()).expect("open");
        assert_eq!(done.recv(), Ok(Did::Seek(8000)));
        assert_eq!(place.now(&tape).position_ms, 8000);
        open.send(()).expect("open");
        settled(&place);
        assert_eq!(place.now(&tape).position_ms, 8000);
        assert!(done.try_recv().is_err());
        place.close();
    }

    #[test]
    fn only_the_latest_of_what_follows_counts() {
        let (place, tape, done, open) = stage(false, 0.0);
        place.seek(1, 1, &tape);
        assert_eq!(done.recv(), Ok(Did::Seek(1)));
        for path in ["a", "b"] {
            let next = NextSong {
                path: path.to_owned(),
                direct: None,
            };
            place.set_next(Some(next), 1, &tape);
        }
        open.send(()).expect("open");
        assert_eq!(done.recv(), Ok(Did::Next(Some("b".to_owned()))));
        settled(&place);
        assert!(done.try_recv().is_err());
        place.close();
    }
}
