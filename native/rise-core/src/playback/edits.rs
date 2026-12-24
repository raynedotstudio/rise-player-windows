//! The queue's editing commands, as new playback orders for the queue to arrange itself by. An
//! order is positions in the queue's list, first to play first. The current track always stays, and
//! tracks already played stay before it.

use std::collections::HashSet;

use super::queue::XorShift64Star;
use crate::text::case_key;

type Position = i32;

fn place_of(order: &[Position], position: Position) -> Option<usize> {
    order.iter().position(|own| *own == position)
}

/// Splits an order into the tracks that stay and the picked ones, each in playing order.
fn take(
    order: &[Position],
    current: Position,
    picked: &[Position],
) -> (Vec<Position>, Vec<Position>) {
    let picked: HashSet<_> = picked.iter().collect();
    order
        .iter()
        .partition(|position| **position == current || !picked.contains(position))
}

/// Puts the picked tracks straight after the current one, in the order they already play in.
pub fn play_next(order: &[Position], current: Position, picked: &[Position]) -> Vec<Position> {
    let (mut rest, moved) = take(order, current, picked);
    let at = place_of(&rest, current).map_or(0, |place| place + 1);
    rest.splice(at..at, moved);
    rest
}

/// Puts the picked tracks at the end.
pub fn play_last(order: &[Position], current: Position, picked: &[Position]) -> Vec<Position> {
    let (mut rest, moved) = take(order, current, picked);
    rest.extend(moved);
    rest
}

/// Moves tracks to sit straight before `before`, or at the end when it is `None`. Dropping them on
/// themselves changes nothing.
pub fn move_before(
    order: &[Position],
    current: Position,
    picked: &[Position],
    before: Option<Position>,
) -> Vec<Position> {
    // Where the target is itself being moved, the next track that stays put marks the same place.
    let before = before.and_then(|target| {
        if !picked.contains(&target) {
            return Some(target);
        }
        let from = place_of(order, target)?;
        order[from..]
            .iter()
            .find(|position| !picked.contains(position))
            .copied()
    });
    let (mut rest, moved) = take(order, current, picked);
    let at = before
        .and_then(|target| place_of(&rest, target))
        .unwrap_or(rest.len());
    rest.splice(at..at, moved);
    rest
}

/// Moves one track a place earlier or later, but never past the current track.
pub fn nudge(
    order: &[Position],
    current: Position,
    track: Position,
    offset: isize,
) -> Vec<Position> {
    let mut result = order.to_vec();
    if let Some(from) = place_of(order, track) {
        if let Some(to) = from
            .checked_add_signed(offset)
            .filter(|to| *to < order.len())
        {
            if track != current && order[to] != current {
                result.swap(from, to);
            }
        }
    }
    result
}

pub fn remove(order: &[Position], current: Position, picked: &[Position]) -> Vec<Position> {
    take(order, current, picked).0
}

/// Removes everything after the current track.
pub fn clear_up_next(order: &[Position], current: Position) -> Vec<Position> {
    order[..up_next(order, current)].to_vec()
}

/// Removes everything before the current track.
pub fn clear_played(order: &[Position], current: Position) -> Vec<Position> {
    order[place_of(order, current).unwrap_or(0)..].to_vec()
}

/// Keeps one of each song. `keys` names the song at each place in `order`, compared without regard
/// to case. The current one is kept over its copies, and otherwise the first to play is.
pub fn remove_duplicates(order: &[Position], current: Position, keys: &[String]) -> Vec<Position> {
    let keys: Vec<String> = keys.iter().map(|key| case_key(key)).collect();
    let mut seen: HashSet<&str> = place_of(order, current)
        .and_then(|place| keys.get(place))
        .map(String::as_str)
        .into_iter()
        .collect();
    order
        .iter()
        .enumerate()
        .filter(|(place, position)| {
            **position == current || keys.get(*place).map_or(true, |key| seen.insert(key))
        })
        .map(|(_, position)| *position)
        .collect()
}

pub fn reverse_up_next(order: &[Position], current: Position) -> Vec<Position> {
    let mut result = order.to_vec();
    result[up_next(order, current)..].reverse();
    result
}

/// Mixes up what is still to play, once: unlike shuffle mode, the new order can then be edited.
pub fn mix_up_next(order: &[Position], current: Position, seed: u64) -> Vec<Position> {
    let mut result = order.to_vec();
    let next = &mut result[up_next(order, current)..];
    let mut random = XorShift64Star::new(seed);
    for last in (1..next.len()).rev() {
        next.swap(last, random.below(last + 1));
    }
    result
}

fn up_next(order: &[Position], current: Position) -> usize {
    place_of(order, current).map_or(0, |place| place + 1)
}

#[cfg(test)]
mod tests {
    use super::*;

    const ORDER: [i32; 5] = [3, 0, 2, 4, 1];

    #[test]
    fn picked_tracks_move_around_the_current_one() {
        assert_eq!(play_next(&ORDER, 0, &[1, 3]), [0, 3, 1, 2, 4]);
        assert_eq!(play_last(&ORDER, 0, &[0, 2]), [3, 0, 4, 1, 2]);
        assert_eq!(move_before(&ORDER, 0, &[1], Some(2)), [3, 0, 1, 2, 4]);
        assert_eq!(move_before(&ORDER, 0, &[2, 4], Some(2)), ORDER);
        assert_eq!(nudge(&ORDER, 0, 2, -1), ORDER);
        assert_eq!(nudge(&ORDER, 0, 2, 1), [3, 0, 4, 2, 1]);
    }

    #[test]
    fn clearing_keeps_the_current_track() {
        assert_eq!(clear_up_next(&ORDER, 0), [3, 0]);
        assert_eq!(clear_played(&ORDER, 0), [0, 2, 4, 1]);
        assert_eq!(remove(&ORDER, 0, &[0, 3]), [0, 2, 4, 1]);
        let keys = ["a", "b", "B", "c", "A"].map(str::to_owned);
        assert_eq!(remove_duplicates(&ORDER, 0, &keys), [3, 0, 4]);
    }

    #[test]
    fn mixing_leaves_what_has_played() {
        let mut mixed = mix_up_next(&ORDER, 0, 7);
        assert_eq!(mixed[..2], [3, 0]);
        mixed.sort_unstable();
        assert_eq!(mixed, [0, 1, 2, 3, 4]);
    }
}
