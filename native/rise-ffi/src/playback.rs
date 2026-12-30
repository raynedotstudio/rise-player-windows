//! The play queue and repeat rules.
//!
//! A `RiseQueue` is the single source of truth for what plays next. Shells mutate it through the
//! calls below, then read `rise_queue_snapshot` to update their view model. Passing the last
//! revision seen to the snapshot skips re-sending an unchanged track list.

use std::ffi::c_char;
use std::sync::Mutex;
use std::time::Instant;

use rise_core::playback::conductor::Conductor;
use rise_core::playback::queue::Removal;
use rise_core::playback::upcoming::Course;
use rise_core::playback::{Gathered, PlaybackQueue, RepeatMode, TrackEndAction};

use crate::abi::{
    guard, handle_arg, json_arg, json_buffer, lock, opt_str_arg, str_arg, write_out, FfiError,
    FfiResult, RiseBuffer, RiseStatus,
};
use crate::call::Args;

/// The repeat mode the repeat button moves to from `current` (0 = off, 1 = all, 2 = one).
///
/// # Safety
/// `out` must be writable.
#[no_mangle]
pub unsafe extern "C" fn rise_repeat_mode_next(
    current: u8,
    queue_has_multiple: bool,
    out: *mut u8,
) -> RiseStatus {
    guard(|| {
        let mode = repeat_arg(current)?;
        // SAFETY: caller contract.
        unsafe { write_out(out, mode.next(queue_has_multiple) as u8, "out") }
    })
}

fn repeat_arg(value: u8) -> FfiResult<RepeatMode> {
    RepeatMode::from_u8(value)
        .ok_or_else(|| FfiError::invalid(format!("{value} is not a repeat mode")))
}

/// What the player does when the current track finishes on its own.
#[repr(i32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RiseTrackEnd {
    /// Open the current track again from the start.
    ReplayCurrent = 0,
    /// Step to the next track (`rise_queue_step_next`) and open it.
    Advance = 1,
    /// Leave the finished track loaded and stop.
    Stop = 2,
}

impl From<TrackEndAction> for RiseTrackEnd {
    fn from(action: TrackEndAction) -> Self {
        match action {
            TrackEndAction::ReplayCurrent => Self::ReplayCurrent,
            TrackEndAction::Advance => Self::Advance,
            TrackEndAction::Stop => Self::Stop,
        }
    }
}

/// A play queue, and what conducts the playing of it. Opaque to callers.
#[derive(Debug)]
pub struct RiseQueue(Mutex<Conducted>);

#[derive(Debug)]
struct Conducted {
    queue: PlaybackQueue,
    conductor: Conductor,
}

/// Runs `f` on the queue behind a handle.
///
/// # Safety
/// `queue` must be null or a live handle from `rise_queue_create`.
unsafe fn with_queue<T>(
    queue: *const RiseQueue,
    f: impl FnOnce(&mut PlaybackQueue) -> FfiResult<T>,
) -> FfiResult<T> {
    // SAFETY: forwarded caller contract.
    let queue = unsafe { handle_arg(queue, "queue") }?;
    f(&mut lock(&queue.0).queue)
}

/// Runs an infallible mutation on the queue behind a handle.
///
/// # Safety
/// As for [`with_queue`].
unsafe fn update_queue(
    queue: *const RiseQueue,
    f: impl FnOnce(&mut PlaybackQueue),
) -> FfiResult<()> {
    // SAFETY: forwarded caller contract.
    unsafe {
        with_queue(queue, |q| {
            f(q);
            Ok(())
        })
    }
}

/// Creates an empty queue. `seed` makes shuffles reproducible; pass a random value in production.
/// Release it with `rise_queue_destroy`.
///
/// # Safety
/// `out` must be writable.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_create(seed: u64, out: *mut *mut RiseQueue) -> RiseStatus {
    guard(|| {
        let queue = Box::new(RiseQueue(Mutex::new(Conducted {
            queue: PlaybackQueue::new(seed),
            conductor: Conductor::default(),
        })));
        // SAFETY: caller contract.
        unsafe { write_out(out, Box::into_raw(queue), "out") }
    })
}

/// Destroys a queue. Null is ignored.
///
/// # Safety
/// `queue` must be null or a handle from `rise_queue_create` that is not in use and not used again.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_destroy(queue: *mut RiseQueue) {
    if !queue.is_null() {
        // SAFETY: the caller hands back ownership of a pointer from Box::into_raw.
        drop(unsafe { Box::from_raw(queue) });
    }
}

/// Writes a JSON `QueueSnapshot`: `revision`, `files` (omitted as `null` when `known_revision`
/// equals the current revision; pass `UINT64_MAX` to always get it), `index`, `shuffleOrder`,
/// `shufflePosition`.
///
/// # Safety
/// `queue` must be a live handle; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_snapshot(
    queue: *const RiseQueue,
    known_revision: u64,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        let known = (known_revision != u64::MAX).then_some(known_revision);
        // SAFETY: caller contract.
        let snapshot = unsafe { with_queue(queue, |q| Ok(q.snapshot(known))) }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, json_buffer(&snapshot)?, "out") }
    })
}

/// Replaces the queue with `paths_json` (a JSON array of strings) and makes `index` current
/// (clamped). Shuffle is reset. Writes whether anything changed to `out_changed`.
///
/// # Safety
/// `queue` must be a live handle; `paths_json` valid; `out_changed` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_replace(
    queue: *const RiseQueue,
    paths_json: *const c_char,
    index: usize,
    out_changed: *mut bool,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let paths = unsafe { json_arg::<Vec<String>>(paths_json, "paths_json") }?;
        // SAFETY: caller contract.
        let changed = unsafe { with_queue(queue, |q| Ok(q.replace(paths, index))) }?;
        // SAFETY: caller contract.
        unsafe { write_out(out_changed, changed, "out_changed") }
    })
}

/// Inserts `paths_json` (a JSON array of strings) before position `at` (`at == len` appends).
/// The current track stays current.
///
/// # Safety
/// `queue` must be a live handle; `paths_json` valid.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_insert(
    queue: *const RiseQueue,
    at: usize,
    paths_json: *const c_char,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let paths = unsafe { json_arg::<Vec<String>>(paths_json, "paths_json") }?;
        // SAFETY: caller contract.
        unsafe { with_queue(queue, |q| Ok(q.insert(at, paths)?)) }
    })
}

/// Appends `paths_json` (a JSON array of strings) to the end of the queue.
///
/// # Safety
/// `queue` must be a live handle; `paths_json` valid.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_append(
    queue: *const RiseQueue,
    paths_json: *const c_char,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let paths = unsafe { json_arg::<Vec<String>>(paths_json, "paths_json") }?;
        // SAFETY: caller contract.
        unsafe { update_queue(queue, |q| q.append(paths)) }
    })
}

/// Removes the track at `position`. Writes whether it was the current track (the shell then
/// loads the new current track, or stops if the queue became empty).
///
/// # Safety
/// `queue` must be a live handle; `out_was_current` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_remove_at(
    queue: *const RiseQueue,
    position: usize,
    out_was_current: *mut bool,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let was_current = unsafe { with_queue(queue, |q| Ok(q.remove_at(position)?)) }?;
        // SAFETY: caller contract.
        unsafe { write_out(out_was_current, was_current, "out_was_current") }
    })
}

/// Swaps two tracks; the current track stays current.
///
/// # Safety
/// `queue` must be a live handle.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_swap(
    queue: *const RiseQueue,
    a: usize,
    b: usize,
) -> RiseStatus {
    // SAFETY: caller contract.
    guard(|| unsafe { with_queue(queue, |q| Ok(q.swap(a, b)?)) })
}

/// Makes `order_json` (a JSON array of positions, first to play first) the order tracks play in and
/// removes every track it leaves out. It must name the current track, which stays current. While
/// shuffling, only the shuffle order changes.
///
/// # Safety
/// `queue` must be a live handle; `order_json` valid.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_arrange(
    queue: *const RiseQueue,
    order_json: *const c_char,
    shuffling: bool,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let order = unsafe { json_arg::<Vec<usize>>(order_json, "order_json") }?;
        // SAFETY: caller contract.
        unsafe { with_queue(queue, |q| Ok(q.arrange(&order, shuffling)?)) }
    })
}

/// What a song that was looked up did to a queue being filled from a list.
#[repr(i32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RiseGathered {
    /// The queue holds something else by now, so no more of the list belongs in it.
    Over = 0,
    /// The song could not be found, and is left out.
    Nothing = 1,
    /// It joined at the end.
    Appended = 2,
    /// It joined among the others. A shuffle has to be made again.
    Inserted = 3,
}

impl From<Gathered> for RiseGathered {
    fn from(gathered: Gathered) -> Self {
        match gathered {
            Gathered::Over => Self::Over,
            Gathered::Nothing => Self::Nothing,
            Gathered::Appended => Self::Appended,
            Gathered::Inserted => Self::Inserted,
        }
    }
}

/// Adds the song at `place` in the list that `beginGathering` started, or passes over it
/// when `path` is null, for one that could not be found. Writes a `RiseGathered`.
///
/// # Safety
/// `queue` must be a live handle; `path` null or a valid string; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_gather(
    queue: *const RiseQueue,
    place: usize,
    path: *const c_char,
    shuffling: bool,
    out: *mut RiseGathered,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let path = unsafe { opt_str_arg(path, "path") }?;
        // SAFETY: caller contract.
        let gathered = unsafe { with_queue(queue, |q| Ok(q.gather(place, path, shuffling))) }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, gathered.into(), "out") }
    })
}

/// Puts a copy of a song from another source wherever the song is in the queue, now and as more of
/// its list is found. A shuffle has to be made again.
///
/// # Safety
/// `queue` must be a live handle; `path` and `copy` valid string arguments.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_replace_song(
    queue: *const RiseQueue,
    path: *const c_char,
    copy: *const c_char,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (path, copy) = unsafe { (str_arg(path, "path")?, str_arg(copy, "copy")?) };
        // SAFETY: caller contract.
        unsafe { update_queue(queue, |q| q.replace_song(path, copy)) }
    })
}

/// Moves a track from `from` to `to`; the current track stays current.
///
/// # Safety
/// `queue` must be a live handle.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_move(
    queue: *const RiseQueue,
    from: usize,
    to: usize,
) -> RiseStatus {
    // SAFETY: caller contract.
    guard(|| unsafe { with_queue(queue, |q| Ok(q.move_item(from, to)?)) })
}

/// Empties the queue.
///
/// # Safety
/// `queue` must be a live handle.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_clear(queue: *const RiseQueue) -> RiseStatus {
    // SAFETY: caller contract.
    guard(|| unsafe { update_queue(queue, PlaybackQueue::clear) })
}

/// Makes the track at `index` current.
///
/// # Safety
/// `queue` must be a live handle.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_set_index(queue: *const RiseQueue, index: usize) -> RiseStatus {
    // SAFETY: caller contract.
    guard(|| unsafe { with_queue(queue, |q| Ok(q.set_index(index)?)) })
}

/// Moves to `position` in the shuffle order (and its track).
///
/// # Safety
/// `queue` must be a live handle.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_set_shuffle_position(
    queue: *const RiseQueue,
    position: usize,
) -> RiseStatus {
    // SAFETY: caller contract.
    guard(|| unsafe { with_queue(queue, |q| Ok(q.set_shuffle_position(position)?)) })
}

/// Discards the shuffle order (call when shuffle is turned off).
///
/// # Safety
/// `queue` must be a live handle.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_reset_shuffle(queue: *const RiseQueue) -> RiseStatus {
    // SAFETY: caller contract.
    guard(|| unsafe { update_queue(queue, PlaybackQueue::reset_shuffle) })
}

/// Builds a new shuffle order starting with the track at `first` (call when shuffle is turned on).
///
/// # Safety
/// `queue` must be a live handle.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_rebuild_shuffle(
    queue: *const RiseQueue,
    first: usize,
) -> RiseStatus {
    // SAFETY: caller contract.
    guard(|| unsafe { update_queue(queue, |q| q.rebuild_shuffle(first)) })
}

/// After the track list changed, rebuilds the shuffle order around the current track (when
/// `shuffling`). Writes whether shuffling can continue: false when one track or none is left,
/// in which case the shell should turn shuffle off.
///
/// # Safety
/// `queue` must be a live handle; `out_keep_shuffling` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_refresh_shuffle(
    queue: *const RiseQueue,
    shuffling: bool,
    out_keep_shuffling: *mut bool,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let keep = unsafe { with_queue(queue, |q| Ok(q.refresh_shuffle_after_change(shuffling))) }?;
        // SAFETY: caller contract.
        unsafe { write_out(out_keep_shuffling, keep, "out_keep_shuffling") }
    })
}

/// Whether the previous/next buttons can step, for the current repeat-all and shuffle state.
///
/// # Safety
/// `queue` must be a live handle; both out pointers writable.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_can_step(
    queue: *const RiseQueue,
    repeat_all: bool,
    shuffling: bool,
    out_previous: *mut bool,
    out_next: *mut bool,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (previous, next) = unsafe {
            with_queue(queue, |q| {
                Ok((
                    q.can_step_previous(repeat_all, shuffling),
                    q.can_step_next(repeat_all, shuffling),
                ))
            })
        }?;
        // SAFETY: caller contract.
        unsafe {
            write_out(out_previous, previous, "out_previous")?;
            write_out(out_next, next, "out_next")
        }
    })
}

/// Steps to the previous track. Writes whether it moved (false at the start without repeat).
///
/// # Safety
/// `queue` must be a live handle; `out_moved` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_step_previous(
    queue: *const RiseQueue,
    repeat_all: bool,
    shuffling: bool,
    out_moved: *mut bool,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let moved = unsafe { with_queue(queue, |q| Ok(q.step_previous(repeat_all, shuffling))) }?;
        // SAFETY: caller contract.
        unsafe { write_out(out_moved, moved, "out_moved") }
    })
}

/// Steps to the next track. Writes whether it moved (false at the end without repeat).
///
/// # Safety
/// `queue` must be a live handle; `out_moved` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_step_next(
    queue: *const RiseQueue,
    repeat_all: bool,
    shuffling: bool,
    out_moved: *mut bool,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let moved = unsafe { with_queue(queue, |q| Ok(q.step_next(repeat_all, shuffling))) }?;
        // SAFETY: caller contract.
        unsafe { write_out(out_moved, moved, "out_moved") }
    })
}

/// The track that would play next (for preloading), without moving. Writes `out_has` false when
/// nothing would.
///
/// # Safety
/// `queue` must be a live handle; both out pointers writable.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_next_index(
    queue: *const RiseQueue,
    repeat_all: bool,
    shuffling: bool,
    out_has: *mut bool,
    out_index: *mut usize,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let next = unsafe { with_queue(queue, |q| Ok(q.next_index(repeat_all, shuffling))) }?;
        // SAFETY: caller contract.
        unsafe {
            write_out(out_has, next.is_some(), "out_has")?;
            write_out(out_index, next.unwrap_or_default(), "out_index")
        }
    })
}

/// Decides what follows a track that finished on its own under `repeat` (0 = off, 1 = all,
/// 2 = one), or once the user has asked to stop after it. Nothing moves; on `Advance` the caller
/// steps the queue itself.
///
/// # Safety
/// `queue` must be a live handle; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_track_end_action(
    queue: *const RiseQueue,
    repeat: u8,
    shuffling: bool,
    stops_after: bool,
    out: *mut RiseTrackEnd,
) -> RiseStatus {
    guard(|| {
        let course = Course {
            repeat: repeat_arg(repeat)?,
            is_shuffling: shuffling,
            stops_after,
        };
        // SAFETY: caller contract.
        let action = unsafe { with_queue(queue, |q| Ok(q.at_end(course))) }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, action.into(), "out") }
    })
}

/// What `rise_queue_remove` did.
#[repr(i32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RiseQueueRemoval {
    Nothing = 0,
    /// The current track plays on.
    Removed = 1,
    /// The current track was one of them: the one that is current now must be opened.
    CurrentRemoved = 2,
    /// Every track was picked. The queue is as it was, for the player to close.
    Everything = 3,
}

impl From<Removal> for RiseQueueRemoval {
    fn from(removal: Removal) -> Self {
        match removal {
            Removal::Nothing => Self::Nothing,
            Removal::Removed => Self::Removed,
            Removal::CurrentRemoved => Self::CurrentRemoved,
            Removal::Everything => Self::Everything,
        }
    }
}

/// `rise_queue_arrange`, as an edit that can be undone. Writes false when that is the order
/// already.
///
/// # Safety
/// `queue` must be a live handle; `order_json` a valid string; `out_changed` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_edit(
    queue: *const RiseQueue,
    order_json: *const c_char,
    shuffling: bool,
    out_changed: *mut bool,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let order: Vec<usize> = unsafe { json_arg(order_json, "order_json") }?;
        // SAFETY: caller contract.
        let changed = unsafe { with_queue(queue, |q| Ok(q.edit(&order, shuffling)?)) }?;
        // SAFETY: caller contract.
        unsafe { write_out(out_changed, changed, "out_changed") }
    })
}

/// Adds tracks at the end of what plays, or straight after the current one, without disturbing the
/// order of the rest, shuffled or not.
///
/// # Safety
/// `queue` must be a live handle; `paths_json` a valid string.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_add(
    queue: *const RiseQueue,
    paths_json: *const c_char,
    play_next: bool,
    shuffling: bool,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let paths: Vec<String> = unsafe { json_arg(paths_json, "paths_json") }?;
        // SAFETY: caller contract.
        unsafe { with_queue(queue, |q| Ok(q.add(paths, play_next, shuffling)?)) }
    })
}

/// Removes the tracks at these positions (a JSON array), as an edit that can be undone.
///
/// # Safety
/// `queue` must be a live handle; `positions_json` a valid string; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_remove(
    queue: *const RiseQueue,
    positions_json: *const c_char,
    shuffling: bool,
    out: *mut RiseQueueRemoval,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let picked: Vec<usize> = unsafe { json_arg(positions_json, "positions_json") }?;
        // SAFETY: caller contract.
        let removal = unsafe { with_queue(queue, |q| Ok(q.remove_all(&picked, shuffling)?)) }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, removal.into(), "out") }
    })
}

/// Takes the last edit back. Writes `out_undone` false when there is nothing to undo, and otherwise
/// whether the queue shuffles now. The current track plays on.
///
/// # Safety
/// `queue` must be a live handle; both out pointers writable.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_undo(
    queue: *const RiseQueue,
    shuffling: bool,
    out_undone: *mut bool,
    out_shuffling: *mut bool,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let undone = unsafe { with_queue(queue, |q| Ok(q.undo(shuffling))) }?;
        // SAFETY: caller contract.
        unsafe {
            write_out(out_undone, undone.is_some(), "out_undone")?;
            write_out(out_shuffling, undone.unwrap_or(shuffling), "out_shuffling")
        }
    })
}

/// Writes, as JSON, what to get ready while the current track plays: `next`, which follows without
/// a gap, `previous`, and `later`, a stream after the next. Each is a path or null. `nextEngine`,
/// `isNextStream` and `waitsForAddress` tell how to get the next ready. `stops_after` is whether the
/// user has asked to stop after this track.
///
/// # Safety
/// `queue` must be a live handle; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_upcoming(
    queue: *const RiseQueue,
    repeat: u8,
    shuffling: bool,
    stops_after: bool,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        let course = Course {
            repeat: repeat_arg(repeat)?,
            is_shuffling: shuffling,
            stops_after,
        };
        // SAFETY: caller contract.
        let upcoming = unsafe { with_queue(queue, |q| Ok(q.upcoming(course))) }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, json_buffer(&upcoming)?, "out") }
    })
}

/// Steps to `path`, which the player went on to by itself. Writes false, changing nothing, when
/// that is not what follows any more.
///
/// # Safety
/// `queue` must be a live handle; `path` a valid string; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_went_on_to(
    queue: *const RiseQueue,
    path: *const c_char,
    repeat_all: bool,
    shuffling: bool,
    out: *mut bool,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let path = unsafe { str_arg(path, "path") }?;
        // SAFETY: caller contract.
        let moved =
            unsafe { with_queue(queue, |q| Ok(q.went_on_to(path, repeat_all, shuffling))) }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, moved, "out") }
    })
}

/// Has the files of its folder (a JSON array) play around `path`, which was opened alone. Writes
/// false, changing nothing, when the queue holds something else by now.
///
/// # Safety
/// `queue` must be a live handle; `path` and `files_json` valid strings; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_fill_from_folder(
    queue: *const RiseQueue,
    path: *const c_char,
    files_json: *const c_char,
    shuffling: bool,
    out: *mut bool,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let path = unsafe { str_arg(path, "path") }?;
        // SAFETY: caller contract.
        let files: Vec<String> = unsafe { json_arg(files_json, "files_json") }?;
        // SAFETY: caller contract.
        let filled =
            unsafe { with_queue(queue, |q| Ok(q.fill_from_folder(path, files, shuffling))) }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, filled, "out") }
    })
}

/// Takes out the tracks on a drive that is about to be ejected. Writes `Everything`, changing
/// nothing, when the current track is on it: the player has to close it.
///
/// # Safety
/// `queue` must be a live handle; `root` a valid string; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_drop_under(
    queue: *const RiseQueue,
    root: *const c_char,
    out: *mut RiseQueueRemoval,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let root = unsafe { str_arg(root, "root") }?;
        // SAFETY: caller contract.
        let removal = unsafe { with_queue(queue, |q| Ok(q.drop_under(root))) }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, removal.into(), "out") }
    })
}

/// What else a queue does, by name, with its arguments as a JSON object and its answer as JSON:
/// those of `rise_core::playback::conductor`, and the queue's own. They are in the table in `run`.
///
/// # Safety
/// `queue` must be a live handle, `method` and `args` valid string arguments and `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_call(
    queue: *const RiseQueue,
    method: *const c_char,
    args: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (method, args) = unsafe { (str_arg(method, "method")?, Args(json_arg(args, "args")?)) };
        // SAFETY: caller contract.
        let queue = unsafe { handle_arg(queue, "queue") }?;
        let answer = run(&mut lock(&queue.0), method, &args)?;
        // SAFETY: caller contract.
        unsafe { write_out(out, answer, "out") }
    })
}

fn course(a: &Args) -> FfiResult<Course> {
    Ok(Course {
        repeat: repeat_arg(a.get("repeat")?)?,
        is_shuffling: a.get("shuffling")?,
        stops_after: a.get("stopsAfter")?,
    })
}

fn run(held: &mut Conducted, method: &str, a: &Args) -> FfiResult<RiseBuffer> {
    let Conducted { queue, conductor } = held;
    match method {
        "open" => json_buffer(&conductor.open(
            queue,
            a.get("isStreamingOn")?,
            a.get("hasYtDlp")?,
            a.get("isKnown")?,
        )),
        "newest" => json_buffer(&conductor.newest()),
        "opened" => json_buffer(&conductor.opened(a.get("number")?, a.get("repeats")?)),
        "failed" => json_buffer(&conductor.failed(a.get("number")?, a.get("why")?)),
        "playCopy" => json_buffer(&conductor.play_copy(
            queue,
            a.get("number")?,
            a.text("path")?,
            a.text("copy")?,
        )),
        "ended" => json_buffer(&conductor.ended(queue, a.get("engine")?, course(a)?)),
        "go" => json_buffer(&queue.go(a.get("move")?)),
        "resumeAt" => json_buffer(&conductor.resume_at(a.get("positionMs")?)),
        "toldRepeat" => json_buffer(&conductor.told_repeat(a.get("repeats")?)),
        "choseOtherSpeed" => json_buffer(&conductor.chose_other_speed()),
        "equaliserSet" => json_buffer(&conductor.equaliser_set(a.get("revision")?)),
        "equaliserChanged" => json_buffer(&conductor.equaliser_changed(a.get("revision")?)),
        "showOther" => json_buffer(&conductor.show_other()),
        "lookAgain" => json_buffer(&conductor.look_again()),
        "tick" => json_buffer(&conductor.tick(a.get("now")?, Instant::now())),
        // The songs of an album or playlist are looked up while its first one plays.
        "beginLoading" => json_buffer(&conductor.begin_loading()),
        "stopLoading" => json_buffer(&conductor.stop_loading()),
        "endLoading" => json_buffer(&conductor.end_loading(a.get("number")?)),
        "beginGathering" => {
            json_buffer(&queue.begin_gathering(a.text("path")?, a.get("place")?, a.get("total")?))
        }
        "nextToGather" => json_buffer(&queue.next_to_gather()),
        // Smart queue.
        "beginExtending" => json_buffer(&conductor.begin_extending(
            queue,
            repeat_arg(a.get("repeat")?)?,
            a.get("shuffling")?,
            a.get("isVideo")?,
        )),
        "endExtending" => json_buffer(&conductor.end_extending(queue)),
        // Songs that another of Spotify's apps put on.
        "sent" => json_buffer(&conductor.sent(
            queue,
            a.get("song")?,
            a.get("isBusy")?,
            a.get("hasMedia")?,
            a.get("shuffling")?,
        )?),
        "sentWhileBusy" => json_buffer(&conductor.sent_while_busy()),
        "endFollowing" => json_buffer(&conductor.end_following(a.get("turn")?)),
        "isFollowing" => json_buffer(&conductor.is_following()),
        "find" => json_buffer(&queue.find(a.text("path")?)),
        "jumpTo" => json_buffer(&queue.jump_to(a.get("index")?, a.get("shuffling")?)?),
        "forSpotify" => {
            let next: Option<String> = a.get("next")?;
            json_buffer(&queue.for_spotify(next.as_deref(), a.get("shuffling")?))
        }
        "takeFromSpotify" => {
            json_buffer(&queue.take_from_spotify(a.get("theirs")?, a.get("shuffling")?))
        }
        _ => Err(FfiError::invalid(format!("unknown method `{method}`"))),
    }
}

/// Writes the order tracks will play in as a JSON array of indices (the shuffle order when
/// shuffling, otherwise 0..len).
///
/// # Safety
/// `queue` must be a live handle; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_queue_playback_order(
    queue: *const RiseQueue,
    shuffling: bool,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let order = unsafe { with_queue(queue, |q| Ok(q.playback_order(shuffling))) }?;
        // SAFETY: caller contract.
        unsafe { write_out(out, json_buffer(&order)?, "out") }
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ffi::CString;

    #[test]
    fn a_queue_follows_the_player() {
        let text = |text: &str| CString::new(text).expect("text");
        let mut queue = std::ptr::null_mut();
        let mut out = RiseBuffer::empty();
        let mut did = false;
        let mut removal = RiseQueueRemoval::Nothing;
        let mut end = RiseTrackEnd::Stop;
        // SAFETY: valid pointers; destroyed at the end.
        unsafe {
            assert_eq!(rise_queue_create(7, &mut queue), RiseStatus::Ok);
            let paths = text(r#"["E:/b.mp3"]"#);
            rise_queue_replace(queue, paths.as_ptr(), 0, &mut did);
            let files = text(r#"["C:/a.mp3","E:/b.mp3","C:/c.mp3"]"#);
            let path = text("E:/b.mp3");
            rise_queue_fill_from_folder(queue, path.as_ptr(), files.as_ptr(), false, &mut did);
            assert!(did);
            assert_eq!(
                rise_queue_upcoming(queue, 0, false, false, &mut out),
                RiseStatus::Ok
            );
            let upcoming = std::slice::from_raw_parts(out.data, out.len).to_vec();
            let expected = br#"{"next":"C:/c.mp3","previous":"C:/a.mp3","later":null,"nextEngine":"player","isNextStream":false,"waitsForAddress":false}"#;
            assert_eq!(upcoming, expected);
            crate::abi::rise_buffer_free(out);
            rise_queue_track_end_action(queue, 0, false, true, &mut end);
            assert_eq!(end, RiseTrackEnd::Stop);
            let root = text("E:/");
            rise_queue_drop_under(queue, root.as_ptr(), &mut removal);
            assert_eq!(removal, RiseQueueRemoval::Everything);
            let next = text("C:/c.mp3");
            rise_queue_went_on_to(queue, next.as_ptr(), false, false, &mut did);
            assert!(did);
            rise_queue_drop_under(queue, root.as_ptr(), &mut removal);
            assert_eq!(removal, RiseQueueRemoval::Removed);
            rise_queue_destroy(queue);
        }
    }

    #[test]
    fn queue_round_trip_through_the_abi() {
        let paths = CString::new(r#"["a.mp3","b.mp3","c.mp3"]"#).expect("json");
        let mut queue = std::ptr::null_mut();
        let (mut changed, mut moved, mut has, mut index) = (false, false, false, 0usize);
        // SAFETY: valid pointers; destroyed at the end.
        unsafe {
            assert_eq!(rise_queue_create(7, &mut queue), RiseStatus::Ok);
            assert_eq!(
                rise_queue_replace(queue, paths.as_ptr(), 1, &mut changed),
                RiseStatus::Ok
            );
            assert!(changed);
            assert_eq!(
                rise_queue_step_next(queue, false, false, &mut moved),
                RiseStatus::Ok
            );
            assert!(moved);
            assert_eq!(
                rise_queue_next_index(queue, false, false, &mut has, &mut index),
                RiseStatus::Ok
            );
            assert!(!has);
            assert_eq!(rise_queue_set_index(queue, 9), RiseStatus::InvalidArgument);

            let mut buffer = RiseBuffer::empty();
            assert_eq!(
                rise_queue_snapshot(queue, u64::MAX, &mut buffer),
                RiseStatus::Ok
            );
            let json = String::from_utf8_lossy(std::slice::from_raw_parts(buffer.data, buffer.len))
                .into_owned();
            crate::abi::rise_buffer_free(buffer);
            let snapshot: serde_json::Value = serde_json::from_str(&json).expect("snapshot");
            assert_eq!(snapshot["index"], 2);
            assert_eq!(snapshot["files"][0], "a.mp3");

            let revision = snapshot["revision"].as_u64().expect("revision");
            let mut buffer = RiseBuffer::empty();
            assert_eq!(
                rise_queue_snapshot(queue, revision, &mut buffer),
                RiseStatus::Ok
            );
            let json = String::from_utf8_lossy(std::slice::from_raw_parts(buffer.data, buffer.len))
                .into_owned();
            crate::abi::rise_buffer_free(buffer);
            assert!(
                serde_json::from_str::<serde_json::Value>(&json).expect("snapshot")["files"]
                    .is_null()
            );

            let mut mode = 0;
            assert_eq!(rise_repeat_mode_next(0, true, &mut mode), RiseStatus::Ok);
            assert_eq!(mode, 1);
            assert_eq!(
                rise_repeat_mode_next(7, true, &mut mode),
                RiseStatus::InvalidArgument
            );
            rise_queue_destroy(queue);
        }
    }
}
