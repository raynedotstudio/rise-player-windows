//! Which media devices are plugged in, now and as that changes.

use std::collections::HashMap;
use std::path::PathBuf;
use std::sync::{Arc, Condvar, Mutex, MutexGuard, PoisonError};
use std::thread;
use std::time::{Duration, Instant};

use rise_core::devices::apple::Hardware;
use rise_core::devices::{classify, MediaDeviceKind};
use rise_core::{CoreError, CoreResult};
use serde::{Deserialize, Serialize};

use super::{describe, first, icon, sys, Found, Seen};

/// After a change more are likely, such as the drive of a device that was just plugged in.
const SOON: Duration = Duration::from_secs(1);
const TIMES_SOON: u32 = 10;

/// Where things are.
#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Places {
    /// The folder with libimobiledevice in it.
    pub libraries: PathBuf,
    /// Where the system's pictures of devices are kept.
    pub icons: PathBuf,
}

/// A media device that is plugged in.
#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Device {
    pub id: String,
    pub name: String,
    pub manufacturer: String,
    pub model: String,
    pub kind: MediaDeviceKind,
    /// Where its files are, for one that shows up as a drive.
    pub root_path: Option<PathBuf>,
    pub total_bytes: Option<u64>,
    pub free_bytes: Option<u64>,
    /// Of an Apple device.
    pub hardware: Option<Hardware>,
    /// Of any other.
    pub system_icon_path: Option<PathBuf>,
}

/// The devices at one moment.
#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Now {
    /// Goes up with every change.
    pub version: u64,
    pub devices: Vec<Device>,
}

/// One that is plugged in, whether it has media or not.
struct Known {
    seen: Seen,
    /// Which reading of it counts. One that takes long can be overtaken by the next.
    reading: u64,
    device: Option<Device>,
    /// Whether it was ejected, and only waits to be unplugged.
    is_ejected: bool,
}

#[derive(Default)]
struct State {
    /// 0 until it was looked for the first time.
    version: u64,
    readings: u64,
    rings: u64,
    is_stopped: bool,
    known: HashMap<String, Known>,
}

#[derive(Default)]
struct Shared {
    state: Mutex<State>,
    changed: Condvar,
}

impl Shared {
    fn lock(&self) -> MutexGuard<'_, State> {
        self.state.lock().unwrap_or_else(PoisonError::into_inner)
    }

    fn change(&self, state: &mut State) {
        state.version += 1;
        self.changed.notify_all();
    }

    /// Waits while something is so, and at most until a time.
    fn wait(&self, until: Instant, is_so: impl Fn(&State) -> bool) -> MutexGuard<'_, State> {
        let left = until.saturating_duration_since(Instant::now());
        let waited = self
            .changed
            .wait_timeout_while(self.lock(), left, |state| is_so(state));
        waited.unwrap_or_else(PoisonError::into_inner).0
    }
}

/// Looks for devices until it is dropped.
pub struct Watch(Arc<Shared>);

impl std::fmt::Debug for Watch {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("Watch").finish_non_exhaustive()
    }
}

impl Watch {
    pub fn start(places: Places) -> CoreResult<Self> {
        let shared = Arc::<Shared>::default();
        let own = Arc::clone(&shared);
        let started = thread::Builder::new()
            .name("rise-devices".to_owned())
            .spawn(move || look(&own, &Arc::new(places)));
        started.map_err(|error| CoreError::Refused(error.to_string()))?;
        Ok(Self(shared))
    }

    /// The devices, once they are not those of this version any more, or after some time. `None`
    /// once it is stopped.
    pub fn after(&self, version: u64, limit: Duration) -> Option<Now> {
        let until = Instant::now() + limit;
        let state = self
            .0
            .wait(until, |state| state.version == version && !state.is_stopped);
        if state.is_stopped {
            return None;
        }
        let devices = state.known.values().filter_map(|k| k.device.clone());
        Some(Now {
            version: state.version,
            devices: devices.collect(),
        })
    }

    /// Leaves out a device that was ejected, until it is plugged in again.
    pub fn eject(&self, id: &str) {
        let mut state = self.0.lock();
        if let Some(known) = state.known.get_mut(id) {
            known.is_ejected = true;
            if known.device.take().is_some() {
                self.0.change(&mut state);
            }
        }
    }

    /// Gives a device the name it was just given, which saves reading it again.
    pub fn rename(&self, id: &str, name: &str) {
        let mut state = self.0.lock();
        let device = state.known.get_mut(id).and_then(|k| k.device.as_mut());
        if let Some(device) = device {
            name.clone_into(&mut device.name);
            self.0.change(&mut state);
        }
    }

    /// Ends it for those that wait too.
    pub fn stop(&self) {
        self.0.lock().is_stopped = true;
        self.0.changed.notify_all();
    }
}

impl Drop for Watch {
    fn drop(&mut self) {
        self.stop();
    }
}

fn look(shared: &Arc<Shared>, places: &Arc<Places>) {
    let own = Arc::clone(shared);
    let _bell = sys::Bell::new(move || {
        own.lock().rings += 1;
        own.changed.notify_all();
    });
    let (mut signs, mut rings, mut times) = (None, 0, 0);
    loop {
        let now = sys::signs();
        let has_rung = {
            let state = shared.lock();
            std::mem::replace(&mut rings, state.rings) != state.rings
        };
        if has_rung || signs != Some(now) {
            signs = Some(now);
            times = TIMES_SOON;
            if let Some(seen) = sys::present() {
                update(shared, places, seen);
            }
        }
        {
            let mut state = shared.lock();
            if state.version == 0 {
                shared.change(&mut state);
            }
        }
        let rest = if times > 0 { SOON } else { sys::REST };
        times = times.saturating_sub(1);
        let state = shared.wait(Instant::now() + rest.min(sys::REST), |state| {
            state.rings == rings && !state.is_stopped
        });
        if state.is_stopped {
            return;
        }
    }
}

/// Forgets those that are gone, and reads those that are new.
fn update(shared: &Arc<Shared>, places: &Arc<Places>, seen: Vec<Seen>) {
    let mut state = shared.lock();
    let before = state.known.values().filter(|k| k.device.is_some()).count();
    state.known.retain(|id, _| seen.iter().any(|s| s.id == *id));
    let after = state.known.values().filter(|k| k.device.is_some()).count();
    if after != before {
        shared.change(&mut state);
    }
    for seen in seen {
        let known = state.known.get(&seen.id);
        let is_new = known.map_or(true, |known| {
            // An ejected drive is gone from its place before it is unplugged.
            known.seen.root != seen.root && !(known.is_ejected && seen.root.is_none())
        });
        if !is_new {
            continue;
        }
        state.readings += 1;
        let reading = state.readings;
        let known = Known {
            seen: seen.clone(),
            reading,
            device: state.known.remove(&seen.id).and_then(|known| known.device),
            is_ejected: false,
        };
        state.known.insert(seen.id.clone(), known);
        let (shared, places) = (Arc::clone(shared), Arc::clone(places));
        // One that does not answer must not hold up the others.
        let name = "rise-device".to_owned();
        let started = thread::Builder::new().name(name).spawn(move || {
            let device = read(&seen, &places);
            let mut state = shared.lock();
            let known = state.known.get_mut(&seen.id);
            let Some(known) = known.filter(|k| k.reading == reading && !k.is_ejected) else {
                return;
            };
            let is_change = known.device.is_some() || device.is_some();
            known.device = device;
            if is_change {
                shared.change(&mut state);
            }
        });
        // It is read again when it is plugged in again.
        drop(started);
    }
}

/// Asks about a device. `None` when it has no media, such as a keyboard or a plain drive.
fn read(seen: &Seen, places: &Places) -> Option<Device> {
    let mut about = sys::about(seen);
    // Known from finding it, even when the system says no more.
    about.device.id.clone_from(&seen.id);
    about.device.is_mass_storage = seen.is_drive;
    let ipod = seen.root.as_deref().filter(|_| seen.is_drive);
    about.device.has_ipod_control = ipod.is_some_and(|root| root.join("iPod_Control").is_dir());
    let kind = classify(&about.device)?;
    let space = seen.root.as_deref().and_then(sys::space).or(about.space);
    let device = about.device;
    let mut read = Device {
        id: seen.id.clone(),
        name: first([
            &*about.own_name,
            &device.name,
            &device.model,
            "Media Device",
        ]),
        manufacturer: device.manufacturer,
        model: device.model,
        kind,
        root_path: seen.root.clone(),
        total_bytes: space.map(|(total, _)| total),
        free_bytes: space.map(|(_, free)| free),
        hardware: None,
        system_icon_path: None,
    };
    if kind != MediaDeviceKind::AppleDevice {
        // Without one, a sign stands for it.
        read.system_icon_path = icon(kind, &places.icons).ok().flatten();
        return Some(read);
    }
    let root = seen.root.as_ref().map(|root| root.to_string_lossy());
    let found = Found {
        id: seen.id.clone(),
        root: root.map(std::borrow::Cow::into_owned),
        name: read.name,
        model: read.model.clone(),
        model_number: about.model_number,
        firmware: about.firmware,
        serial: about.serial,
        hardware_ids: device.hardware_ids,
    };
    let description = describe(&found, &places.libraries);
    read.name = description.name;
    read.hardware = Some(description.hardware);
    // The system only knows what an iPhone shares with any computer. What it says is more exact.
    let own = [description.total_bytes, description.free_bytes];
    if let [Some(total), Some(free)] = own.map(|n| n.and_then(|n| u64::try_from(n).ok())) {
        (read.total_bytes, read.free_bytes) = (Some(total), Some(free));
    }
    Some(read)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn places() -> Places {
        let folder = std::env::temp_dir();
        Places {
            libraries: PathBuf::new(),
            icons: folder.join(format!("rise-watch-{}", std::process::id())),
        }
    }

    fn drive(id: &str, root: Option<&std::path::Path>) -> Seen {
        Seen {
            id: id.to_owned(),
            root: root.map(std::path::Path::to_path_buf),
            is_drive: true,
        }
    }

    /// Waits for a change, and gives the names of the devices.
    fn next(watch: &Watch, version: &mut u64) -> Vec<String> {
        let now = watch
            .after(*version, Duration::from_secs(20))
            .expect("goes on");
        assert_ne!(now.version, *version, "nothing changed");
        *version = now.version;
        now.devices.into_iter().map(|device| device.name).collect()
    }

    #[test]
    fn devices_come_and_go() {
        let root = std::env::temp_dir().join(format!("rise-watched-{}", std::process::id()));
        std::fs::create_dir_all(root.join("iPod_Control/iTunes")).expect("folder");
        assert!(super::super::rename(&root, "Kitchen").expect("renamed"));
        let watch = Watch(Arc::default());
        let places = Arc::new(places());
        let see = |seen: &[Seen]| update(&watch.0, &places, seen.to_vec());
        let mut version = 0;

        let plain = drive("plain", Some(std::path::Path::new("/nowhere")));
        see(&[drive("ipod", Some(&root)), plain.clone()]);
        assert_eq!(next(&watch, &mut version), ["Kitchen"]);
        // Nothing new is not read again.
        see(&[drive("ipod", Some(&root)), plain.clone()]);
        let readings = || watch.0.lock().readings;
        assert_eq!(readings(), 2);
        watch.rename("ipod", "Hall");
        assert_eq!(next(&watch, &mut version), ["Hall"]);
        watch.eject("ipod");
        assert!(next(&watch, &mut version).is_empty());
        see(&[drive("ipod", None), plain.clone()]);
        assert_eq!(readings(), 2, "it only waits to be unplugged");
        see(&[]);
        see(&[drive("ipod", Some(&root))]);
        assert_eq!(next(&watch, &mut version), ["Kitchen"]);
        see(&[]);
        assert!(next(&watch, &mut version).is_empty());
        std::fs::remove_dir_all(&root).expect("removed");
        watch.stop();
        assert!(watch.after(version, Duration::from_secs(20)).is_none());
    }

    #[test]
    fn it_looks_for_devices() {
        let watch = Watch::start(places()).expect("started");
        let now = watch.after(0, Duration::from_secs(20)).expect("goes on");
        assert!(now.version > 0);
        // Without a change it answers all the same.
        let same = watch.after(u64::MAX, Duration::ZERO).expect("goes on");
        assert!(same.version >= now.version);
    }
}
