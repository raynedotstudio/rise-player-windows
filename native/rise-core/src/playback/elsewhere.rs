//! A queue that Spotify's other apps show and change too.

use std::sync::Arc;

use serde::{Deserialize, Serialize};

use super::conductor::Conductor;
use super::PlaybackQueue;
use crate::media::source::{is, kinds_of};
use crate::text::same_ignoring_case;

/// Spotify only tells this many of the songs that follow, and its own apps show no more.
pub const LONGEST_QUEUE: usize = 50;

fn is_spotify(path: &str) -> bool {
    kinds_of(path) & is::SPOTIFY != 0
}

/// A song that was put on from another of the service's apps.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Sent {
    pub path: String,
    /// It plays on another device, and is only shown and controlled here.
    pub is_elsewhere: bool,
}

/// What to do for a song that was sent.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase", tag = "do")]
pub enum AfterSent {
    /// Nothing, or not yet: [`Conductor::sent_while_busy`] gives it later.
    Nothing,
    /// Open the current item: the queue has the song, and has gone on to it. `forward` is whether
    /// it comes later than the one before it.
    OpenCurrent { forward: bool },
    /// Open it as a new queue, take the service's queue over, and then say so with
    /// [`Conductor::end_following`].
    OpenAlone { turn: u64 },
}

/// The queue is about to be what the service has, so nothing is added to it or sent meanwhile.
#[derive(Debug, Default)]
pub(super) struct Following {
    turn: u64,
    is_on: bool,
    waiting: Option<Sent>,
}

impl Conductor {
    /// Another of the service's apps has put a song on: it is opened as though it had been picked
    /// here. `is_busy` is whether something is opening, and `has_media` whether something is open.
    pub fn sent(
        &mut self,
        queue: &mut PlaybackQueue,
        song: Sent,
        is_busy: bool,
        has_media: bool,
        shuffling: bool,
    ) -> crate::CoreResult<AfterSent> {
        let following = &mut self.following;
        if is_busy {
            // Someone who skips through songs on the phone is faster than songs open here.
            following.waiting = Some(song);
            return Ok(AfterSent::Nothing);
        }
        // What the listener plays here from elsewhere is not taken away by a phone that plays
        // something.
        if song.is_elsewhere && has_media && !queue.current().is_some_and(is_spotify) {
            return Ok(AfterSent::Nothing);
        }
        following.turn += 1;
        let Some(place) = queue.find(&song.path) else {
            following.is_on = true;
            return Ok(AfterSent::OpenAlone {
                turn: following.turn,
            });
        };
        following.is_on = false;
        let forward = place >= queue.index();
        queue.jump_to(place, shuffling)?;
        Ok(AfterSent::OpenCurrent { forward })
    }

    /// The last song that was sent while something was opening.
    pub fn sent_while_busy(&mut self) -> Option<Sent> {
        self.following.waiting.take()
    }

    /// The service's queue was taken over, or could not be. Whether no other song was sent since.
    pub fn end_following(&mut self, turn: u64) -> bool {
        let is_newest = self.following.turn == turn;
        self.following.is_on &= !is_newest;
        is_newest
    }

    /// Whether the queue is about to be the service's.
    pub fn is_following(&self) -> bool {
        self.following.is_on
    }
}

impl PlaybackQueue {
    /// Where a song is that was put on elsewhere: the current one, or else the next time it comes
    /// in the list, for one that is in there more than once.
    pub fn find(&self, path: &str) -> Option<usize> {
        let places = (self.index()..self.len()).chain(0..self.index());
        let mut places = places.filter(|&at| same_ignoring_case(&self.files()[at], path));
        places.next()
    }

    /// Makes a track current without disturbing the order: a shuffle carries on from where the
    /// track is in it.
    pub fn jump_to(&mut self, index: usize, shuffling: bool) -> crate::CoreResult<()> {
        self.set_index(index)?;
        let mut order = self.shuffle_order().iter();
        match order.position(|&at| at == index) {
            Some(position) if shuffling => self.set_shuffle_position(position),
            _ => Ok(()),
        }
    }

    /// The songs that play after the current one, in the order they do.
    fn after(&self, shuffling: bool) -> (Vec<usize>, Vec<Arc<str>>) {
        let mut order = self.playback_order(shuffling);
        let at = order.iter().position(|&index| index == self.index());
        let rest = order.split_off(at.map_or(order.len(), |at| at + 1));
        let rest = rest.into_iter().map(|index| self.files()[index].clone());
        let rest = rest.collect();
        (order, rest)
    }

    /// The songs to tell Spotify follow. `next` is what plays next by itself.
    pub fn for_spotify(&self, next: Option<&str>, shuffling: bool) -> Vec<String> {
        let (_, rest) = self.after(shuffling);
        if rest
            .first()
            .filter(|path| is_spotify(path))
            .map(|path| &**path)
            == next
        {
            let songs = rest.iter().take_while(|path| is_spotify(path));
            return songs.map(ToString::to_string).collect();
        }
        // On repeat, or before the queue ends, something else comes next.
        let next = next.filter(|next| self.current() != Some(next) && is_spotify(next));
        next.map(str::to_owned).into_iter().collect()
    }

    /// Has what Spotify plays after the current song play after it here too, in place of the songs
    /// it was told of. Songs of other services and those past the end of its queue stay behind
    /// them. False when that is so already. Otherwise the list is in the order it plays in, and is
    /// not shuffled any more.
    pub fn take_from_spotify(&mut self, theirs: Vec<String>, shuffling: bool) -> bool {
        if self.is_empty() {
            return false;
        }
        let (order, ours) = self.after(shuffling);
        let told = ours.iter().take_while(|path| is_spotify(path));
        let told = told.take(LONGEST_QUEUE).count();
        if ours[..told].iter().map(|path| &**path).eq(theirs.iter()) {
            return false;
        }
        let index = order.len() - 1;
        let played = order.iter().map(|&at| self.files()[at].clone());
        let theirs = theirs.into_iter().map(Arc::from);
        let rest = ours[told..].iter().cloned();
        self.set_files(played.chain(theirs).chain(rest).collect(), index);
        self.reset_shuffle();
        true
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn song(letter: char) -> String {
        format!("spotify:track:{}", letter.to_string().repeat(22))
    }

    fn queue(paths: &[String], index: usize) -> PlaybackQueue {
        let mut queue = PlaybackQueue::new(5);
        queue.replace(paths.to_vec(), index);
        queue
    }

    fn files(queue: &PlaybackQueue) -> Vec<String> {
        queue.files().iter().map(ToString::to_string).collect()
    }

    #[test]
    fn a_song_is_found_from_where_the_queue_is() {
        let list = queue(&["a", "b", "A", "c"].map(str::to_owned), 1);
        assert_eq!(list.find("a"), Some(2));
        assert_eq!(list.find("B"), Some(1));
        assert_eq!(queue(&["a".into(), "b".into()], 1).find("a"), Some(0));
        assert_eq!(list.find("x"), None);
        assert_eq!(PlaybackQueue::new(1).find("a"), None);
    }

    #[test]
    fn a_jump_carries_on_the_shuffle() {
        let mut list = queue(&["a", "b", "c", "d"].map(str::to_owned), 0);
        list.rebuild_shuffle(0);
        let order = list.shuffle_order().to_vec();
        assert!(list.jump_to(order[2], true).is_ok());
        assert_eq!((list.index(), list.shuffle_position()), (order[2], 2));
        assert!(list.jump_to(order[1], false).is_ok());
        assert_eq!((list.index(), list.shuffle_position()), (order[1], 2));
        assert!(list.jump_to(9, true).is_err());
    }

    #[test]
    fn spotify_is_told_of_its_own_songs() {
        let [a, b, c] = ['a', 'b', 'c'].map(song);
        let list = queue(&[a.clone(), b.clone(), "x.mp3".into(), c.clone()], 0);
        assert_eq!(list.for_spotify(Some(&b), false), [b.clone()]);
        // It stops after this one.
        assert!(list.for_spotify(None, false).is_empty());
        assert_eq!(list.for_spotify(Some(&c), false), [c.clone()]);
        // It repeats this one.
        assert!(list.for_spotify(Some(&a), false).is_empty());
        let last = queue(&[a.clone(), b.clone()], 1);
        assert_eq!(last.for_spotify(Some(&a), false), [a.clone()]);
        let before_a_file = queue(&[a, "x.mp3".into(), b], 0);
        assert!(before_a_file.for_spotify(Some("x.mp3"), false).is_empty());
    }

    #[test]
    fn spotifys_queue_takes_the_place_of_what_it_was_told() {
        let [a, b, c, d] = ['a', 'b', 'c', 'd'].map(song);
        let file = || "x.mp3".to_owned();
        let mut list = queue(&[file(), a.clone(), b.clone(), file(), c.clone()], 1);
        assert!(!list.take_from_spotify(vec![b], false));
        assert!(list.take_from_spotify(vec![d.clone(), c.clone()], false));
        assert_eq!(files(&list), [file(), a, d, c.clone(), file(), c]);
        assert_eq!(list.index(), 1);
        assert!(!PlaybackQueue::new(1).take_from_spotify(vec![file()], false));
    }

    #[test]
    fn a_shuffled_queue_becomes_the_order_it_plays_in() {
        let songs = ['a', 'b', 'c', 'd'].map(song);
        let mut list = queue(&songs, 0);
        list.rebuild_shuffle(2);
        assert!(list.jump_to(list.shuffle_order()[1], true).is_ok());
        let played: Vec<_> = list.shuffle_order()[..2]
            .iter()
            .map(|&at| songs[at].clone())
            .collect();
        let new = song('e');
        assert!(list.take_from_spotify(vec![new.clone()], true));
        assert_eq!(files(&list), [&played[..], &[new]].concat());
        assert_eq!(list.index(), 1);
    }
}
