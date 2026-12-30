//! Downloads the software of an iPhone, iPad or iPod touch and puts it on the device. That takes
//! many minutes, so it goes on by itself, and is asked now and then how far it is.

use std::collections::HashMap;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicU32, Ordering};
use std::sync::{Arc, Condvar, Mutex, OnceLock, PoisonError};
use std::time::Duration;

use rise_core::devices::firmware::file_name;
use rise_core::CoreError;
use rise_http::Failure as DownloadFailure;
use rise_system::devices::apple::firmware::{restore, Failure, Restore};
use serde::{Deserialize, Serialize};

use crate::abi::lock;
use crate::system;

/// What is to be done.
#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Order {
    /// The folder with libimobiledevice in it.
    libraries: PathBuf,
    udid: String,
    is_erased: bool,
    /// The software, when the user has a file of it. Without it or an `update` the tool downloads
    /// the newest itself.
    file: Option<String>,
    update: Option<Update>,
}

/// Software to download first.
#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Update {
    url: String,
    /// Where it is kept.
    folder: PathBuf,
    product_type: String,
    version: String,
    build: String,
}

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Step {
    #[default]
    Downloading,
    /// The device must not be unplugged from here on.
    Restoring,
    Done,
    Stopped,
    Failed,
}

/// How far it is.
#[derive(Debug, Clone, Default, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Progress {
    pub step: Step,
    /// `None` while that is not known.
    pub percent: Option<f64>,
    /// What is being done, or why it failed.
    pub status: String,
}

#[derive(Default)]
struct Job {
    progress: Mutex<Progress>,
    changed: Condvar,
    is_stopped: AtomicBool,
}

impl Job {
    fn goes_on(&self) -> bool {
        !self.is_stopped.load(Ordering::Relaxed)
    }

    fn tell(&self, step: Step, percent: Option<f64>, status: impl Into<String>) {
        *lock(&self.progress) = Progress {
            step,
            percent,
            status: status.into(),
        };
        self.changed.notify_all();
    }
}

fn jobs() -> &'static Mutex<HashMap<u32, Arc<Job>>> {
    static JOBS: OnceLock<Mutex<HashMap<u32, Arc<Job>>>> = OnceLock::new();
    JOBS.get_or_init(Mutex::default)
}

/// Starts, and gives the number the other functions know it by.
pub fn start(order: Order) -> Result<u32, CoreError> {
    static NUMBER: AtomicU32 = AtomicU32::new(1);
    let number = NUMBER.fetch_add(1, Ordering::Relaxed);
    let job = Arc::new(Job::default());
    let first = order
        .update
        .as_ref()
        .map_or(Step::Restoring, |_| Step::Downloading);
    job.tell(first, None, "");
    let own = Arc::clone(&job);
    std::thread::Builder::new()
        .name("rise-firmware".to_owned())
        .spawn(move || {
            // A panic must still end it for whoever waits.
            let run = std::panic::AssertUnwindSafe(|| run(&order, &own));
            let result = std::panic::catch_unwind(run)
                .unwrap_or_else(|_| Err(Failure::Failed("Something went wrong.".to_owned())));
            match result {
                Ok(()) => own.tell(Step::Done, None, ""),
                Err(Failure::Stopped) => own.tell(Step::Stopped, None, ""),
                Err(Failure::Failed(why)) => own.tell(Step::Failed, None, why),
            }
        })
        .map_err(|error| CoreError::Refused(error.to_string()))?;
    lock(jobs()).insert(number, job);
    Ok(number)
}

/// How far it is, once that is not what is `known`, or after a while. Once it is `Done`, `Stopped` or
/// `Failed` the number is not known any more.
pub fn progress(number: u32, known: Option<Progress>) -> Result<Progress, CoreError> {
    /// A download gets on many times a second, which nobody can follow.
    const LEAST: Duration = Duration::from_millis(150);
    const MOST: Duration = Duration::from_secs(20);
    let job = lock(jobs()).get(&number).cloned();
    let job = job.ok_or_else(|| CoreError::InvalidArgument("number".to_owned()))?;
    let progress = if let Some(known) = known {
        std::thread::sleep(LEAST);
        let now = lock(&job.progress);
        let waited = job
            .changed
            .wait_timeout_while(now, MOST, |now| *now == known);
        waited.unwrap_or_else(PoisonError::into_inner).0.clone()
    } else {
        lock(&job.progress).clone()
    };
    if matches!(progress.step, Step::Done | Step::Stopped | Step::Failed) {
        lock(jobs()).remove(&number);
    }
    Ok(progress)
}

/// Asks it to stop, which `progress` tells once it has let go of the device.
pub fn stop(number: u32) {
    if let Some(job) = lock(jobs()).get(&number) {
        job.is_stopped.store(true, Ordering::Relaxed);
    }
}

fn run(order: &Order, job: &Job) -> Result<(), Failure> {
    let downloaded = order
        .update
        .as_ref()
        .map(|update| download(update, job))
        .transpose()?;
    job.tell(Step::Restoring, None, "");
    let what = Restore {
        libraries: &order.libraries,
        udid: &order.udid,
        file: downloaded.as_deref().or(order.file.as_deref()),
        is_erased: order.is_erased,
    };
    restore(&what, |said| {
        if let Some((line, percent)) = said {
            job.tell(Step::Restoring, percent, line);
        }
        job.goes_on()
    })
}

fn download(update: &Update, job: &Job) -> Result<String, Failure> {
    let name = file_name(
        &update.url,
        &update.product_type,
        &update.version,
        &update.build,
    );
    let path = Path::new(&update.folder).join(name);
    let done = rise_http::download(
        &update.url,
        &path,
        system::proxy_script(),
        |received, total| {
            if received > 0 {
                #[allow(clippy::cast_precision_loss)] // Only a part of it is shown.
                let of = |bytes: u64| bytes as f64 / (1024.0 * 1024.0);
                let whole = total
                    .map(|total| format!(" / {:.0}", of(total)))
                    .unwrap_or_default();
                let percent = total.map(|total| (of(received) / of(total) * 100.0).min(100.0));
                let status = format!("Downloading firmware ({:.0}{whole} MB)...", of(received));
                job.tell(Step::Downloading, percent, status);
            }
            job.goes_on()
        },
    );
    match done {
        Ok(()) => Ok(path.to_string_lossy().into_owned()),
        Err(DownloadFailure::Stopped) => Err(Failure::Stopped),
        Err(DownloadFailure::Failed(why)) => Err(Failure::Failed(why)),
    }
}

#[cfg(test)]
mod tests {
    use std::time::Instant;

    use super::*;

    #[test]
    fn a_failure_is_told_once() {
        let order: Order = serde_json::from_str(
            r#"{"libraries":"/nowhere","udid":"","isErased":false,"update":{"url":"http://127.0.0.1:9/a.ipsw",
                "folder":"FOLDER","productType":"iPhone1,1","version":"1","build":"1A"}}"#
                .replace(
                    "FOLDER",
                    &std::env::temp_dir().join("rise-firmware").display().to_string().replace('\\', "/"),
                )
                .as_str(),
        )
        .expect("an order");
        let number = start(order).expect("started");
        let since = Instant::now();
        let mut now = progress(number, None).expect("known");
        while now.step == Step::Downloading {
            assert!(since.elapsed() < Duration::from_secs(30));
            now = progress(number, Some(now)).expect("known");
        }
        let end = now;
        assert_eq!(end.step, Step::Failed);
        assert!(!end.status.is_empty());
        assert!(progress(number, None).is_err());
        stop(number);
        // Empty again, as nothing of the download is left.
        let _ = std::fs::remove_dir(std::env::temp_dir().join("rise-firmware"));
    }
}
