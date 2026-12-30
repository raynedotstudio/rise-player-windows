//! Runs work that spends its time waiting for the shell's answers, without a thread of its own: a
//! task moves on whenever something it waits for arrives, on the thread that brought it.

use std::collections::{HashMap, VecDeque};
use std::future::{poll_fn, Future};
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::pin::{pin, Pin};
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
use std::task::{Context, Poll, Wake, Waker};

/// Work that can be started and left to finish.
pub type Work = Pin<Box<dyn Future<Output = ()> + Send>>;

/// Locks a mutex whose data stays valid even if a panic interrupted its last holder.
pub(crate) fn lock<T: ?Sized>(mutex: &Mutex<T>) -> MutexGuard<'_, T> {
    mutex.lock().unwrap_or_else(PoisonError::into_inner)
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Stage {
    Waiting,
    Running,
    /// Something arrived while it was running, so it runs once more.
    RunAgain,
    Over,
}

struct Run {
    /// Taken out while it runs, so nothing is locked during that.
    work: Option<Work>,
    stage: Stage,
}

/// Work that was started.
pub struct Task(Mutex<Run>);

impl std::fmt::Debug for Task {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_tuple("Task").field(&lock(&self.0).stage).finish()
    }
}

impl Task {
    /// Starts work on this thread, and returns once it is over or waiting.
    pub fn start(work: impl Future<Output = ()> + Send + 'static) -> Arc<Self> {
        let task = Arc::new(Self(Mutex::new(Run {
            work: Some(Box::pin(work)),
            stage: Stage::Waiting,
        })));
        Arc::clone(&task).wake();
        task
    }

    pub(crate) fn is_over(&self) -> bool {
        lock(&self.0).stage == Stage::Over
    }

    /// Stops the work where it is waiting, and drops it.
    pub fn cancel(&self) {
        let work = {
            let mut run = lock(&self.0);
            run.stage = Stage::Over;
            run.work.take()
        };
        drop(work);
    }
}

impl Wake for Task {
    fn wake(self: Arc<Self>) {
        let waker = Waker::from(Arc::clone(&self));
        loop {
            let mut work = {
                let mut run = lock(&self.0);
                match (run.stage, run.work.take()) {
                    (Stage::Waiting, Some(work)) => {
                        run.stage = Stage::Running;
                        work
                    }
                    (Stage::Running, _) => {
                        run.stage = Stage::RunAgain;
                        return;
                    }
                    _ => return,
                }
            };
            // Work that panics is over; what it would have answered is told by its being dropped.
            let polled = catch_unwind(AssertUnwindSafe(|| {
                work.as_mut().poll(&mut Context::from_waker(&waker))
            }));
            let mut run = lock(&self.0);
            if run.stage == Stage::Over || !matches!(polled, Ok(Poll::Pending)) {
                run.stage = Stage::Over;
                drop(run);
                drop(work);
                return;
            }
            let again = run.stage == Stage::RunAgain;
            run.work = Some(work);
            run.stage = Stage::Waiting;
            if !again {
                return;
            }
        }
    }
}

/// An answer that any number of tasks can wait for. A task that is stopped before it answers gives
/// everyone `T::default()`.
#[derive(Debug)]
pub struct Shared<T>(Mutex<(Option<T>, Vec<Waker>)>);

impl<T: Clone + Default + Send + 'static> Shared<T> {
    /// Starts `work`, which runs to its end whoever waits for it.
    pub fn start(work: impl Future<Output = T> + Send + 'static) -> Arc<Self> {
        let shared = Self::empty();
        shared.run(work);
        shared
    }

    /// An answer whose work has yet to be started with [`Shared::run`].
    pub(crate) fn empty() -> Arc<Self> {
        Arc::new(Self(Mutex::new((None, Vec::new()))))
    }

    pub(crate) fn run(self: &Arc<Self>, work: impl Future<Output = T> + Send + 'static) {
        let promise = Promise(Arc::clone(self));
        Task::start(async move {
            let answer = work.await;
            promise.0.finish(answer);
        });
    }

    pub(crate) fn finish(&self, answer: T) {
        let waiting = {
            let mut state = lock(&self.0);
            if state.0.is_some() {
                return;
            }
            state.0 = Some(answer);
            std::mem::take(&mut state.1)
        };
        waiting.into_iter().for_each(Waker::wake);
    }

    /// The answer, if it is here already.
    pub(crate) fn known(&self) -> Option<T> {
        lock(&self.0).0.clone()
    }

    /// Waits for the answer.
    pub async fn get(&self) -> T {
        poll_fn(|context| {
            let mut state = lock(&self.0);
            if let Some(answer) = &state.0 {
                return Poll::Ready(answer.clone());
            }
            if !state.1.iter().any(|w| w.will_wake(context.waker())) {
                state.1.push(context.waker().clone());
            }
            Poll::Pending
        })
        .await
    }
}

struct Promise<T: Clone + Default + Send + 'static>(Arc<Shared<T>>);

impl<T: Clone + Default + Send + 'static> Drop for Promise<T> {
    fn drop(&mut self) {
        self.0.finish(T::default());
    }
}

/// What a lookup gives: `None` when there was no answer.
pub type Found<T, E> = Result<Option<T>, E>;

/// How a lookup that was stopped answers.
#[derive(Debug, Clone)]
struct Kept<T, E>(Found<T, E>);

impl<T, E> Default for Kept<T, E> {
    fn default() -> Self {
        Self(Ok(None))
    }
}

type Lookup<T, E> = Arc<Shared<Kept<T, E>>>;

/// Answers kept for the session, by key. Callers that ask for the same key share one lookup, which
/// runs to its end even when the caller that started it stops waiting. A lookup that gave no answer
/// or failed is not kept: asking again tries again.
#[derive(Debug)]
pub struct Lookups<T, E> {
    kept: Mutex<HashMap<String, Lookup<T, E>>>,
    capacity: usize,
}

impl<T: Clone + Send + 'static, E: Clone + Send + 'static> Lookups<T, E> {
    /// Keeps at most `capacity` answers. A full cache is emptied, not trimmed: what was dropped is
    /// only looked up again when it is next asked for.
    pub fn new(capacity: usize) -> Self {
        Self {
            kept: Mutex::default(),
            capacity,
        }
    }

    pub async fn get<F>(&self, key: String, look_up: impl FnOnce() -> F) -> Found<T, E>
    where
        F: Future<Output = Found<T, E>> + Send + 'static,
    {
        let (shared, is_new) = {
            let mut kept = lock(&self.kept);
            let known = kept
                .get(&key)
                .filter(|kept| !matches!(kept.known(), Some(Kept(Ok(None) | Err(_)))))
                .cloned();
            if known.is_none() && kept.len() >= self.capacity {
                kept.clear();
            }
            let is_new = known.is_none();
            let shared = known.unwrap_or_else(|| {
                let shared = Shared::empty();
                kept.insert(key, Arc::clone(&shared));
                shared
            });
            (shared, is_new)
        };
        if is_new {
            let work = look_up();
            shared.run(async move { Kept(work.await) });
        }
        shared.get().await.0
    }

    /// The answer for `key` if it is here already.
    pub fn known(&self, key: &str) -> Option<T> {
        lock(&self.kept).get(key)?.known()?.0.ok()?
    }

    /// Forgets the answer for `key`, so that the next caller looks it up afresh.
    pub fn remove(&self, key: &str) {
        lock(&self.kept).remove(key);
    }

    /// Forgets every answer.
    pub fn clear(&self) {
        lock(&self.kept).clear();
    }
}

/// Does what keeps the processor or a disk busy on a thread of its own, which goes on to the end even
/// when nobody waits for it any more. `None` when it panicked.
pub async fn aside<T>(work: impl FnOnce() -> T + Send + 'static) -> Option<T>
where
    T: Clone + Send + 'static,
{
    let shared = Shared::<Option<T>>::empty();
    let promise = Promise(Arc::clone(&shared));
    // Without a thread the promise is dropped, which answers too.
    let _ = std::thread::Builder::new().spawn(move || promise.0.finish(Some(work())));
    shared.get().await
}

/// Lets a limited number of tasks through at the same time; the rest wait their turn.
#[derive(Debug)]
pub struct Slots(Mutex<(usize, Vec<Waker>)>);

/// A place among [`Slots`], given up when it is dropped.
#[derive(Debug)]
pub struct Slot<'a>(&'a Slots);

impl Slots {
    pub fn new(count: usize) -> Self {
        Self(Mutex::new((count, Vec::new())))
    }

    pub async fn take(&self) -> Slot<'_> {
        poll_fn(|context| {
            let mut state = lock(&self.0);
            if state.0 > 0 {
                state.0 -= 1;
                return Poll::Ready(Slot(self));
            }
            state.1.push(context.waker().clone());
            Poll::Pending
        })
        .await
    }
}

impl Drop for Slot<'_> {
    fn drop(&mut self) {
        // All are told, since the first in line may have been stopped meanwhile. Whoever finds no
        // place waits on, in the same order.
        let waiting = {
            let mut state = lock(&self.0 .0);
            state.0 += 1;
            std::mem::take(&mut state.1)
        };
        waiting.into_iter().for_each(Waker::wake);
    }
}

/// Waits for all of `work`, running at most `limit` pieces of it at the same time. The answers are
/// in the order of the work.
pub async fn at_once<F: Future>(limit: usize, work: impl IntoIterator<Item = F>) -> Vec<F::Output> {
    let mut left: VecDeque<_> = work.into_iter().enumerate().collect();
    let mut done: Vec<Option<F::Output>> = left.iter().map(|_| None).collect();
    let mut running: Vec<(usize, Pin<Box<F>>)> = Vec::new();
    poll_fn(|context| loop {
        while running.len() < limit.max(1) {
            let Some((place, next)) = left.pop_front() else {
                break;
            };
            running.push((place, Box::pin(next)));
        }
        let before = running.len();
        running.retain_mut(|(place, work)| match work.as_mut().poll(context) {
            Poll::Ready(answer) => {
                done[*place] = Some(answer);
                false
            }
            Poll::Pending => true,
        });
        if running.is_empty() && left.is_empty() {
            return Poll::Ready(());
        }
        // Whatever takes the place of finished work has to be started before waiting.
        if running.len() == before || left.is_empty() {
            return Poll::Pending;
        }
    })
    .await;
    done.into_iter().flatten().collect()
}

/// Work of any kind that gives a `T`.
pub type Asked<'a, T> = Pin<Box<dyn Future<Output = T> + Send + 'a>>;

/// Does all of `work` at the same time, and gives the answer of the first in order that has one, as
/// soon as those before it are known to have none. The rest is then dropped.
pub async fn first_with_answer<T>(work: Vec<Asked<'_, Option<T>>>) -> Option<T> {
    let mut work: Vec<_> = work.into_iter().map(|work| (Some(work), None)).collect();
    poll_fn(|context| {
        let mut is_first = true;
        for (running, answer) in &mut work {
            if let Some(future) = running {
                match future.as_mut().poll(context) {
                    Poll::Ready(result) => (*running, *answer) = (None, result),
                    Poll::Pending => is_first = false,
                }
            }
            if is_first && answer.is_some() {
                return Poll::Ready(answer.take());
            }
        }
        if is_first {
            Poll::Ready(None)
        } else {
            Poll::Pending
        }
    })
    .await
}

/// Waits for two different things at the same time.
pub async fn both<A: Future, B: Future>(a: A, b: B) -> (A::Output, B::Output) {
    let (mut a, mut b) = (pin!(a), pin!(b));
    let (mut first, mut second) = (None, None);
    poll_fn(|context| {
        if first.is_none() {
            if let Poll::Ready(answer) = a.as_mut().poll(context) {
                first = Some(answer);
            }
        }
        if second.is_none() {
            if let Poll::Ready(answer) = b.as_mut().poll(context) {
                second = Some(answer);
            }
        }
        match (first.take(), second.take()) {
            (Some(a), Some(b)) => Poll::Ready((a, b)),
            (a, b) => {
                (first, second) = (a, b);
                Poll::Pending
            }
        }
    })
    .await
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::atomic::{AtomicUsize, Ordering};

    /// Something to wait for that the test decides.
    #[derive(Default)]
    struct Gate(Mutex<(bool, Vec<Waker>)>);

    impl Gate {
        fn open(&self) {
            let waiting = {
                let mut state = lock(&self.0);
                state.0 = true;
                std::mem::take(&mut state.1)
            };
            waiting.into_iter().for_each(Waker::wake);
        }

        async fn pass(&self) {
            poll_fn(|context| {
                let mut state = lock(&self.0);
                if state.0 {
                    return Poll::Ready(());
                }
                state.1.push(context.waker().clone());
                Poll::Pending
            })
            .await;
        }
    }

    fn answer_of<T: Send + 'static>(work: impl Future<Output = T> + Send + 'static) -> Option<T> {
        let answer = Arc::new(Mutex::new(None));
        let out = Arc::clone(&answer);
        Task::start(async move {
            let value = work.await;
            *lock(&out) = Some(value);
        });
        let value = lock(&answer).take();
        value
    }

    #[test]
    fn a_task_moves_on_when_what_it_waits_for_arrives() {
        let gate = Arc::new(Gate::default());
        let steps = Arc::new(AtomicUsize::new(0));
        let (g, s) = (Arc::clone(&gate), Arc::clone(&steps));
        Task::start(async move {
            s.store(1, Ordering::SeqCst);
            g.pass().await;
            s.store(2, Ordering::SeqCst);
        });
        assert_eq!(steps.load(Ordering::SeqCst), 1);
        gate.open();
        assert_eq!(steps.load(Ordering::SeqCst), 2);
    }

    #[test]
    fn a_cancelled_task_is_dropped_and_does_not_run_again() {
        let gate = Arc::new(Gate::default());
        let held = Arc::new(());
        let (g, h) = (Arc::clone(&gate), Arc::clone(&held));
        let task = Task::start(async move {
            g.pass().await;
            let _ = &h;
            unreachable!("it was cancelled");
        });
        task.cancel();
        assert_eq!(Arc::strong_count(&held), 1);
        gate.open();
    }

    #[test]
    fn no_more_than_the_limit_runs_at_the_same_time() {
        let gates: Vec<_> = (0..5).map(|_| Arc::new(Gate::default())).collect();
        let running = Arc::new(AtomicUsize::new(0));
        let most = Arc::new(AtomicUsize::new(0));
        let answer = Arc::new(Mutex::new(None));
        let work: Vec<_> = gates
            .iter()
            .enumerate()
            .map(|(index, gate)| {
                let (gate, running, most) = (gate.clone(), running.clone(), most.clone());
                async move {
                    let now = running.fetch_add(1, Ordering::SeqCst) + 1;
                    most.fetch_max(now, Ordering::SeqCst);
                    gate.pass().await;
                    running.fetch_sub(1, Ordering::SeqCst);
                    index
                }
            })
            .collect();
        let out = Arc::clone(&answer);
        Task::start(async move {
            let all = at_once(2, work).await;
            *lock(&out) = Some(all);
        });
        for index in [1, 0, 2, 4, 3] {
            gates[index].open();
        }
        assert_eq!(lock(&answer).take(), Some(vec![0, 1, 2, 3, 4]));
        assert_eq!(most.load(Ordering::SeqCst), 2);
        assert_eq!(
            answer_of(at_once(2, Vec::<std::future::Ready<i32>>::new())),
            Some(vec![])
        );
    }

    #[test]
    fn a_slot_that_is_given_up_goes_to_the_next_in_line() {
        let slots = Arc::new(Slots::new(1));
        let gates: Vec<_> = (0..3).map(|_| Arc::new(Gate::default())).collect();
        let entered = Arc::new(Mutex::new(Vec::new()));
        let tasks: Vec<_> = gates
            .iter()
            .enumerate()
            .map(|(index, gate)| {
                let (slots, gate, entered) = (slots.clone(), gate.clone(), entered.clone());
                Task::start(async move {
                    let _slot = slots.take().await;
                    lock(&entered).push(index);
                    gate.pass().await;
                })
            })
            .collect();
        assert_eq!(*lock(&entered), [0]);
        tasks[1].cancel();
        gates[0].open();
        assert_eq!(*lock(&entered), [0, 2]);
        gates[2].open();
        assert_eq!(lock(&slots.0).0, 1);
    }

    #[test]
    fn callers_share_a_lookup_and_no_answer_is_asked_for_again() {
        let lookups = Arc::new(Lookups::<i32, String>::new(8));
        let gate = Arc::new(Gate::default());
        let asked = Arc::new(AtomicUsize::new(0));
        let ask = |answer: Found<i32, String>| {
            let (lookups, gate, asked) = (lookups.clone(), gate.clone(), asked.clone());
            async move {
                lookups
                    .get("key".to_owned(), || async move {
                        asked.fetch_add(1, Ordering::SeqCst);
                        gate.pass().await;
                        answer
                    })
                    .await
            }
        };
        // Both wait; the one that started the lookup gives up, and it goes on for the other.
        let first = Task::start({
            let ask = ask(Ok(None));
            async move { drop(ask.await) }
        });
        first.cancel();
        assert_eq!(lookups.known("key"), None);
        gate.open();
        assert_eq!(asked.load(Ordering::SeqCst), 1);
        assert_eq!(answer_of(ask(Err("no".into()))), Some(Err("no".into())));
        assert_eq!(answer_of(ask(Ok(Some(7)))), Some(Ok(Some(7))));
        assert_eq!(answer_of(ask(Ok(Some(8)))), Some(Ok(Some(7))));
        assert_eq!(asked.load(Ordering::SeqCst), 3);
        lookups.remove("key");
        assert_eq!(answer_of(ask(Ok(Some(8)))), Some(Ok(Some(8))));
    }

    #[test]
    fn a_lookup_that_panics_gives_no_answer() {
        let lookups = Arc::new(Lookups::<i32, String>::new(8));
        let answer = answer_of(async move {
            lookups
                .get("key".to_owned(), || async { panic!("a bug") })
                .await
        });
        assert_eq!(answer, Some(Ok(None)));
    }
}
