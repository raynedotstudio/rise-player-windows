use super::{Device, Problem, Seen, Tell};
use crate::said;
use std::sync::{Arc, Mutex, PoisonError};
use windows::core::{Result, HSTRING};
use windows::Devices::Enumeration::{
    DeviceInformation, DeviceInformationUpdate, DeviceWatcher, DeviceWatcherStatus,
};
use windows::Foundation::{TypedEventHandler, Uri};
use windows::Media::Casting::{
    CastingConnection, CastingConnectionErrorStatus, CastingDevice, CastingPlaybackTypes,
};
use windows::Media::Core::MediaSource;
use windows::Media::Playback::MediaPlayer;

/// Looks for devices until it is dropped.
#[derive(Debug)]
pub struct Look {
    watcher: DeviceWatcher,
}

struct State {
    seen: Seen,
    tell: Tell,
}

impl Look {
    /// `tell` is called on any thread, each time something has changed.
    pub fn start(tell: Tell) -> std::result::Result<Self, String> {
        Self::new(tell).map_err(|error| said(&error))
    }

    fn new(tell: Tell) -> Result<Self> {
        let kinds = CastingPlaybackTypes::Audio | CastingPlaybackTypes::Video;
        let watcher =
            DeviceInformation::CreateWatcherAqsFilter(&CastingDevice::GetDeviceSelector(kinds)?)?;
        let seen = Seen {
            devices: Vec::new(),
            is_looking: true,
        };
        let state = Arc::new(Mutex::new(State { seen, tell }));
        let change = move |change: &dyn Fn(&mut Seen)| {
            let mut state = state.lock().unwrap_or_else(PoisonError::into_inner);
            change(&mut state.seen);
            (state.tell)(&state.seen);
        };
        let change = Arc::new(change);

        let added = Arc::clone(&change);
        watcher.Added(&TypedEventHandler::new(
            move |_, device: &Option<DeviceInformation>| {
                let Some(device) = device else { return Ok(()) };
                let device = Device {
                    id: device.Id()?.to_string(),
                    name: device.Name()?.to_string(),
                };
                added(&|seen| {
                    if !seen.devices.iter().any(|known| known.id == device.id) {
                        seen.devices.push(device.clone());
                    }
                });
                Ok(())
            },
        ))?;
        // Without this the watcher does not say when one has gone.
        watcher.Updated(&TypedEventHandler::new(|_, _| Ok(())))?;
        let removed = Arc::clone(&change);
        watcher.Removed(&TypedEventHandler::new(
            move |_, device: &Option<DeviceInformationUpdate>| {
                let Some(device) = device else { return Ok(()) };
                let id = device.Id()?.to_string();
                removed(&|seen| seen.devices.retain(|known| known.id != id));
                Ok(())
            },
        ))?;
        watcher.EnumerationCompleted(&TypedEventHandler::new(move |_, _| {
            change(&|seen| seen.is_looking = false);
            Ok(())
        }))?;
        watcher.Start()?;
        Ok(Self { watcher })
    }
}

impl Drop for Look {
    fn drop(&mut self) {
        let is_going = matches!(
            self.watcher.Status(),
            Ok(DeviceWatcherStatus::Started | DeviceWatcherStatus::EnumerationCompleted)
        );
        if is_going {
            // One that does not stop goes with the app.
            let _ = self.watcher.Stop();
        }
    }
}

static NOW: Mutex<Option<(CastingConnection, MediaPlayer)>> = Mutex::new(None);

/// Plays something on a device, in place of what was cast before. Waits for the device.
pub fn cast(id: &str, path: &str) -> std::result::Result<(), Problem> {
    stop();
    let device = CastingDevice::FromIdAsync(&HSTRING::from(id))
        .and_then(|found| found.get())
        .map_err(|_| Problem::Gone)?;
    let start = || -> Result<CastingConnectionErrorStatus> {
        let player = MediaPlayer::new()?;
        let address = Uri::CreateUri(&HSTRING::from(path))?;
        player.SetSource(&MediaSource::CreateFromUri(&address)?)?;
        let connection = device.CreateCastingConnection()?;
        let source = player.GetAsCastingSource()?;
        // Kept from now on, so that stopping also ends one that is still being made.
        *NOW.lock().unwrap_or_else(PoisonError::into_inner) = Some((connection.clone(), player));
        connection.RequestStartCastingAsync(&source)?.get()
    };
    let problem = match start() {
        Ok(CastingConnectionErrorStatus::Succeeded) => return Ok(()),
        Ok(status) => format!("Windows answered {}", status.0),
        Err(error) => said(&error),
    };
    stop();
    Err(Problem::Refused(problem))
}

/// Ends it, and gives what went wrong with that.
pub fn stop() -> Option<String> {
    let (connection, player) = NOW.lock().unwrap_or_else(PoisonError::into_inner).take()?;
    let ended = connection.DisconnectAsync().and_then(|ending| ending.get());
    // Both are of no more use, whatever they say.
    let _ = connection.Close();
    let _ = player.Close();
    ended.err().map(|error| said(&error))
}
