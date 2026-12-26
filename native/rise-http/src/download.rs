//! Files too large to be held whole, such as the software of a phone.

use std::fs::{self, File};
use std::io::Write;
use std::path::Path;
use std::time::Duration;

use tokio::runtime::Builder;

use crate::{new_client, ProxyScript, BODY_PATIENCE, HEADERS_PATIENCE};

/// How often it is asked whether to go on while nothing arrives.
const STOP_CHECK: Duration = Duration::from_millis(100);

/// Why there is no file.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Failure {
    /// It was asked to stop.
    Stopped,
    /// In words for the listener.
    Failed(String),
}

fn failed(error: impl std::fmt::Display) -> Failure {
    Failure::Failed(error.to_string())
}

/// Downloads `url` to `path`, over what is there. `goes_on` is told how much has arrived, and how
/// much there is when the server says, and gives whether to go on. Until the file is whole it has
/// `.part` after its name, and nothing is left of one that failed.
///
/// The calling thread waits for all of it.
pub fn download(
    url: &str,
    path: &Path,
    proxy: Option<ProxyScript>,
    mut goes_on: impl FnMut(u64, Option<u64>) -> bool,
) -> Result<(), Failure> {
    if let Some(folder) = path.parent() {
        fs::create_dir_all(folder).map_err(failed)?;
    }
    let mut part = path.as_os_str().to_owned();
    part.push(".part");
    let part = Path::new(&part);
    let runtime = Builder::new_current_thread()
        .enable_all()
        .build()
        .map_err(failed)?;
    let result = File::create(part)
        .map_err(failed)
        .and_then(|file| runtime.block_on(fetch(url, file, proxy, &mut goes_on)))
        .and_then(|()| fs::rename(part, path).map_err(failed));
    if result.is_err() {
        // It runs to several gigabytes. One that cannot be deleted is written over the next time.
        let _ = fs::remove_file(part);
    }
    result
}

/// Whether the server gives the byte at this place of a file. The calling thread waits for it.
pub fn has_byte(url: &str, at: i64, proxy: Option<ProxyScript>) -> bool {
    let ask = async {
        let client = new_client(proxy)?;
        let request = client
            .get(url)
            .header("Range", format!("bytes={at}-{at}"))
            .send();
        let answer = tokio::time::timeout(HEADERS_PATIENCE, request).await.ok()?;
        Some(answer.ok()?.status().is_success())
    };
    Builder::new_current_thread()
        .enable_all()
        .build()
        .ok()
        .and_then(|runtime| runtime.block_on(ask))
        .unwrap_or(false)
}

async fn fetch(
    url: &str,
    mut file: File,
    proxy: Option<ProxyScript>,
    goes_on: &mut impl FnMut(u64, Option<u64>) -> bool,
) -> Result<(), Failure> {
    let client = new_client(proxy).ok_or_else(|| failed("The network cannot be used."))?;
    let asked = client.get(url).send();
    let mut answer = patiently(asked, HEADERS_PATIENCE, || goes_on(0, None))
        .await?
        .and_then(reqwest::Response::error_for_status)
        .map_err(|error| failed(error.without_url()))?;
    let (mut received, total) = (0, answer.content_length().filter(|total| *total > 0));
    loop {
        let next = patiently(answer.chunk(), BODY_PATIENCE, || goes_on(received, total)).await?;
        let Some(chunk) = next.map_err(|error| failed(error.without_url()))? else {
            break;
        };
        file.write_all(&chunk).map_err(failed)?;
        received += chunk.len() as u64;
        if !goes_on(received, total) {
            return Err(Failure::Stopped);
        }
    }
    file.sync_all().map_err(failed)
}

/// Waits for one step, and asks now and then whether to go on.
async fn patiently<T>(
    step: impl std::future::Future<Output = T>,
    patience: Duration,
    mut goes_on: impl FnMut() -> bool,
) -> Result<T, Failure> {
    let mut step = std::pin::pin!(step);
    let mut waited = Duration::ZERO;
    loop {
        if let Ok(done) = tokio::time::timeout(STOP_CHECK, &mut step).await {
            return Ok(done);
        }
        if !goes_on() {
            return Err(Failure::Stopped);
        }
        waited += STOP_CHECK;
        if waited >= patience {
            return Err(failed("The server does not answer."));
        }
    }
}
