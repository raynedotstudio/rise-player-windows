//! A Core Audio process tap, which macOS has since 14.2. It hears what the app and its helpers play,
//! and changes nothing about how it sounds. macOS asks the listener for permission, for which the
//! app's `Info.plist` has to have `NSAudioCaptureUsageDescription`. Without it there is only silence.

use std::ffi::{c_char, c_void, CStr};
use std::sync::mpsc::{channel, Receiver, RecvTimeoutError, Sender};
use std::sync::PoisonError;
use std::time::Duration;

use libloading::os::unix::Library;
use objc2::rc::{autoreleasepool, Allocated, Retained};
use objc2::runtime::{AnyClass, AnyObject};
use objc2::{msg_send, ClassType};
use objc2_foundation::{NSArray, NSDictionary, NSNumber, NSString, NSUUID};

use super::{Memory, SAMPLE_RATE};

/// Between two looks for processes that began to play. A web view plays in one of its own.
const PAUSE: Duration = Duration::from_millis(500);

type Object = u32;
type Status = i32;
type Procedure = extern "C" fn(
    Object,
    *const c_void,
    *const Buffers,
    *const c_void,
    *mut c_void,
    *const c_void,
    *mut c_void,
) -> Status;
type ProcedureId = Option<Procedure>;
type CreateTap = unsafe extern "C" fn(*const AnyObject, *mut Object) -> Status;
type DestroyTap = unsafe extern "C" fn(Object) -> Status;
type ResponsibleFor = unsafe extern "C" fn(libc::pid_t) -> libc::pid_t;

const SYSTEM: Object = 1;
const EVERYWHERE: u32 = code(b"glob");
const PROCESSES: u32 = code(b"prs#");
const PROCESS_ID: u32 = code(b"ppid");
const TAP_FORMAT: u32 = code(b"tfmt");
/// Bits of a format's flags.
const IS_FLOAT: u32 = 1;
const LINEAR: u32 = code(b"lpcm");

const fn code(name: &[u8; 4]) -> u32 {
    u32::from_be_bytes(*name)
}

#[repr(C)]
struct Address {
    selector: u32,
    scope: u32,
    element: u32,
}

/// `AudioStreamBasicDescription`.
#[repr(C)]
#[derive(Debug, Clone, Copy, Default)]
struct Format {
    rate: f64,
    kind: u32,
    flags: u32,
    bytes_per_packet: u32,
    frames_per_packet: u32,
    bytes_per_frame: u32,
    channels: u32,
    bits: u32,
    reserved: u32,
}

/// `AudioBuffer`.
#[repr(C)]
struct Buffer {
    channels: u32,
    bytes: u32,
    data: *const c_void,
}

/// `AudioBufferList`, which goes on for as many as it says.
#[repr(C)]
struct Buffers {
    count: u32,
    first: Buffer,
}

#[link(name = "CoreAudio", kind = "framework")]
extern "C" {
    fn AudioObjectGetPropertyDataSize(
        object: Object,
        address: *const Address,
        qualifier_size: u32,
        qualifier: *const c_void,
        size: *mut u32,
    ) -> Status;
    fn AudioObjectGetPropertyData(
        object: Object,
        address: *const Address,
        qualifier_size: u32,
        qualifier: *const c_void,
        size: *mut u32,
        data: *mut c_void,
    ) -> Status;
    fn AudioHardwareCreateAggregateDevice(about: *const c_void, device: *mut Object) -> Status;
    fn AudioHardwareDestroyAggregateDevice(device: Object) -> Status;
    fn AudioDeviceCreateIOProcID(
        device: Object,
        procedure: Procedure,
        client: *mut c_void,
        id: *mut ProcedureId,
    ) -> Status;
    fn AudioDeviceDestroyIOProcID(device: Object, id: ProcedureId) -> Status;
    fn AudioDeviceStart(device: Object, id: ProcedureId) -> Status;
    fn AudioDeviceStop(device: Object, id: ProcedureId) -> Status;
}

/// What older systems do not have, so the app could not even start there if it were linked.
#[derive(Clone, Copy)]
struct Taps {
    description: &'static AnyClass,
    create: CreateTap,
    destroy: DestroyTap,
}

impl Taps {
    fn of_this_system() -> Option<Self> {
        Some(Self {
            description: AnyClass::get(c"CATapDescription")?,
            // SAFETY: these are the functions' signatures in `AudioHardwareTapping.h`.
            create: unsafe { look_up(c"AudioHardwareCreateProcessTap") }?,
            // SAFETY: as above.
            destroy: unsafe { look_up(c"AudioHardwareDestroyProcessTap") }?,
        })
    }
}

/// A function of what is already loaded.
///
/// # Safety
/// `F` must be its signature.
unsafe fn look_up<F: Copy>(name: &CStr) -> Option<F> {
    // SAFETY: the caller knows the signature. System libraries stay loaded.
    unsafe { Library::this().get::<F>(name.to_bytes_with_nul()) }
        .ok()
        .map(|function| *function)
}

#[derive(Debug)]
pub(super) struct Listening {
    /// The thread ends once this is gone.
    _until: Sender<()>,
}

impl Listening {
    pub fn start(process: u32, memory: Memory) -> Option<Self> {
        let taps = Taps::of_this_system()?;
        let process = libc::pid_t::try_from(process).ok()?;
        let (until, is_over) = channel();
        std::thread::Builder::new()
            .name("Rise hearing".into())
            .spawn(move || listen(taps, process, &memory, &is_over))
            .ok()?;
        Some(Self { _until: until })
    }
}

fn listen(taps: Taps, process: libc::pid_t, memory: &Memory, is_over: &Receiver<()>) {
    // SAFETY: the signature that macOS has had for long, though it is not written down. Without it only the
    // processes that the app started itself are found.
    let responsible = unsafe { look_up(c"responsibility_get_pid_responsible_for_pid") };
    let mut heard: Vec<Object> = Vec::new();
    let mut tap = None;
    loop {
        let playing = players(process, responsible);
        if playing != heard {
            // The old one goes first, so that nothing is heard twice.
            drop(tap.take());
            if !playing.is_empty() {
                tap = autoreleasepool(|_| Tap::open(taps, &playing, memory));
            }
            // One that could not be opened is tried again.
            heard = if tap.is_some() { playing } else { Vec::new() };
        }
        if is_over.recv_timeout(PAUSE) != Err(RecvTimeoutError::Timeout) {
            return;
        }
    }
}

/// Core Audio's numbers of the app and its helpers, of those that have to do with sound.
fn players(process: libc::pid_t, responsible: Option<ResponsibleFor>) -> Vec<Object> {
    let mut ours: Vec<Object> = processes()
        .into_iter()
        .filter(|object| {
            property::<libc::pid_t>(*object, PROCESS_ID)
                .is_some_and(|id| is_of(id, process, responsible))
        })
        .collect();
    ours.sort_unstable();
    ours
}

/// Whether a process is the app, was started by it, or works for it, as `WebKit`'s do.
fn is_of(mut id: libc::pid_t, process: libc::pid_t, responsible: Option<ResponsibleFor>) -> bool {
    const GENERATIONS: u32 = 8;
    // SAFETY: only takes and gives numbers.
    if responsible.is_some_and(|of| unsafe { of(id) } == process) {
        return true;
    }
    for _ in 0..GENERATIONS {
        if id == process {
            return true;
        }
        match parent_of(id) {
            Some(parent) => id = parent,
            None => return false,
        }
    }
    false
}

fn parent_of(process: libc::pid_t) -> Option<libc::pid_t> {
    // SAFETY: zeros are a valid value, which the call replaces.
    let mut about: libc::proc_bsdinfo = unsafe { std::mem::zeroed() };
    let size = libc::c_int::try_from(size_of_val(&about)).ok()?;
    let into = (&raw mut about).cast();
    // SAFETY: the place is writable and as large as is said.
    let read = unsafe { libc::proc_pidinfo(process, libc::PROC_PIDTBSDINFO, 0, into, size) };
    let parent = libc::pid_t::try_from(about.pbi_ppid).ok()?;
    (read == size && parent > 1).then_some(parent)
}

fn processes() -> Vec<Object> {
    let address = of(PROCESSES);
    let mut size = 0;
    // SAFETY: the pointers are to values that live through the call.
    let status =
        unsafe { AudioObjectGetPropertyDataSize(SYSTEM, &address, 0, std::ptr::null(), &mut size) };
    if status != 0 {
        return Vec::new();
    }
    let mut objects = vec![0; size as usize / size_of::<Object>()];
    let into = objects.as_mut_ptr().cast();
    // SAFETY: there is room for as many bytes as are asked for.
    let status = unsafe {
        AudioObjectGetPropertyData(SYSTEM, &address, 0, std::ptr::null(), &mut size, into)
    };
    // There can be fewer by now.
    objects.truncate(size as usize / size_of::<Object>());
    if status == 0 {
        objects
    } else {
        Vec::new()
    }
}

fn of(selector: u32) -> Address {
    Address {
        selector,
        scope: EVERYWHERE,
        element: 0,
    }
}

/// A property that is only numbers.
fn property<T: Copy + Default>(object: Object, selector: u32) -> Option<T> {
    let mut value = T::default();
    let mut size = u32::try_from(size_of::<T>()).ok()?;
    let into = (&raw mut value).cast();
    let address = of(selector);
    // SAFETY: the place is writable and as large as is said.
    let status = unsafe {
        AudioObjectGetPropertyData(object, &address, 0, std::ptr::null(), &mut size, into)
    };
    (status == 0 && size as usize == size_of::<T>()).then_some(value)
}

/// What the system calls with new sound.
struct Heir {
    memory: Memory,
    pace: Pace,
}

/// Undone from the last to the first when it is let go of, also when it was only opened in part.
struct Tap {
    taps: Taps,
    tap: Object,
    device: Object,
    procedure: ProcedureId,
    heir: *mut Heir,
}

impl Tap {
    fn open(taps: Taps, processes: &[Object], memory: &Memory) -> Option<Self> {
        let numbers: Vec<_> = processes.iter().map(|id| NSNumber::new_u32(*id)).collect();
        let numbers = NSArray::from_retained_slice(&numbers);
        // SAFETY: the class has these methods wherever it exists.
        let (description, uuid) = unsafe {
            let new: Allocated<AnyObject> = msg_send![taps.description, alloc];
            let new: Option<Retained<AnyObject>> =
                msg_send![new, initStereoMixdownOfProcesses: &*numbers];
            let new = new?;
            let _: () = msg_send![&*new, setPrivate: true];
            let uuid: Retained<NSUUID> = msg_send![&*new, UUID];
            (new, uuid.UUIDString())
        };
        let mut this = Self {
            taps,
            tap: 0,
            device: 0,
            procedure: None,
            heir: std::ptr::null_mut(),
        };
        // SAFETY: a description, and a place for the number.
        if unsafe { (taps.create)(&*description, &mut this.tap) } != 0 {
            return None;
        }
        let format: Format = property(this.tap, TAP_FORMAT)?;
        if format.kind != LINEAR || format.flags & IS_FLOAT == 0 || format.bits != 32 {
            return None;
        }
        let about = device_of(&uuid);
        // SAFETY: an `NSDictionary` can be used as a `CFDictionary`.
        let made = unsafe {
            AudioHardwareCreateAggregateDevice(Retained::as_ptr(&about).cast(), &mut this.device)
        };
        if made != 0 {
            return None;
        }
        this.heir = Box::into_raw(Box::new(Heir {
            memory: memory.clone(),
            pace: Pace::new(format.rate),
        }));
        // SAFETY: the heir is only let go of after the procedure is.
        let is_started = unsafe {
            AudioDeviceCreateIOProcID(this.device, take, this.heir.cast(), &mut this.procedure) == 0
                && AudioDeviceStart(this.device, this.procedure) == 0
        };
        is_started.then_some(this)
    }
}

impl Drop for Tap {
    fn drop(&mut self) {
        // SAFETY: each was made here and is let go of once. After the procedure is destroyed the
        // system does not call it any more, and so nobody uses the heir.
        unsafe {
            if self.procedure.is_some() {
                AudioDeviceStop(self.device, self.procedure);
                AudioDeviceDestroyIOProcID(self.device, self.procedure);
            }
            if self.device != 0 {
                AudioHardwareDestroyAggregateDevice(self.device);
            }
            if self.tap != 0 {
                (self.taps.destroy)(self.tap);
            }
            if !self.heir.is_null() {
                drop(Box::from_raw(self.heir));
            }
        }
    }
}

/// A device that nobody else sees, with the tap as all there is to hear. No microphone is in it.
fn device_of(tap: &NSString) -> Retained<NSDictionary<NSString, AnyObject>> {
    let word = |word: &str| -> Retained<AnyObject> { NSString::from_str(word).into() };
    let yes = || -> Retained<AnyObject> { NSNumber::new_bool(true).into() };
    let part = dictionary(&[("uid", word(&tap.to_string())), ("drift", yes())]);
    let parts: Retained<AnyObject> = NSArray::from_retained_slice(&[part]).into();
    dictionary(&[
        ("uid", word(&format!("rise-hearing-{tap}"))),
        ("name", word("Rise Player")),
        ("private", yes()),
        ("tapautostart", yes()),
        ("taps", parts),
    ])
}

fn dictionary(
    entries: &[(&str, Retained<AnyObject>)],
) -> Retained<NSDictionary<NSString, AnyObject>> {
    let keys: Vec<_> = entries
        .iter()
        .map(|(key, _)| NSString::from_str(key))
        .collect();
    let keys: Vec<&NSString> = keys.iter().map(|key| &**key).collect();
    let values: Vec<_> = entries.iter().map(|(_, value)| value.clone()).collect();
    NSDictionary::from_retained_objects(&keys, &values)
}

/// Called by the system on a thread of its own, some hundred times a second.
extern "C" fn take(
    _device: Object,
    _now: *const c_void,
    sound: *const Buffers,
    _time: *const c_void,
    _out: *mut c_void,
    _out_time: *const c_void,
    heir: *mut c_void,
) -> Status {
    // SAFETY: what was given with the procedure, which outlives it, and is used by one call at a
    // time.
    let Some(heir) = (unsafe { heir.cast::<Heir>().as_mut() }) else {
        return 0;
    };
    // SAFETY: null, or a list that is there during the call.
    let Some(sound) = (unsafe { sound.as_ref() }) else {
        return 0;
    };
    let first = &sound.first;
    if sound.count == 0 || first.data.is_null() || first.channels == 0 {
        return 0;
    }
    let count = first.bytes as usize / size_of::<f32>();
    // SAFETY: the format is of `f32`, and there are as many bytes as it says.
    let samples = unsafe { std::slice::from_raw_parts(first.data.cast::<f32>(), count) };
    let mut memory = heir.memory.lock().unwrap_or_else(PoisonError::into_inner);
    let pace = &mut heir.pace;
    for frame in samples.chunks_exact(first.channels as usize) {
        let right = frame.get(1).unwrap_or(&frame[0]);
        pace.add([frame[0], *right], |samples| {
            memory.add(samples.into_iter())
        });
    }
    0
}

/// Brings the sound of a device to the pace that is remembered.
#[derive(Debug)]
struct Pace {
    /// How far the device goes for each sample that is remembered.
    step: f64,
    /// How far the next one is after the last that came. 1 is where the next that comes will be.
    next: f64,
    last: [f32; 2],
}

impl Pace {
    fn new(rate: f64) -> Self {
        let step = rate / f64::from(SAMPLE_RATE);
        Self {
            // Nothing sensible is slower than this, and with 0 there would be no end to it.
            step: if step.is_finite() { step.max(0.1) } else { 1.0 },
            next: 1.0,
            last: [0.0; 2],
        }
    }

    fn add(&mut self, new: [f32; 2], mut keep: impl FnMut([i16; 2])) {
        while self.next <= 1.0 {
            let part = self.next as f32;
            let between = |side: usize| self.last[side] + (new[side] - self.last[side]) * part;
            // Too loud a sample stays at the loudest there is.
            keep([between(0), between(1)].map(|sample| (sample * 32_767.0) as i16));
            self.next += self.step;
        }
        self.next -= 1.0;
        self.last = new;
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_second_stays_a_second() {
        for rate in [44_100.0, 48_000.0, 96_000.0, 16_000.0] {
            let mut pace = Pace::new(rate);
            let mut count = 0_u32;
            for _ in 0..rate as u32 {
                pace.add([0.5, -2.0], |sample| {
                    count += 1;
                    if count > 10 {
                        assert_eq!(sample, [16_383, i16::MIN]);
                    }
                });
            }
            assert!(count.abs_diff(SAMPLE_RATE) <= 3, "{rate}: {count}");
        }
    }

    #[test]
    fn a_process_belongs_to_the_one_that_started_it() {
        let mut child = std::process::Command::new("sleep")
            .arg("5")
            .spawn()
            .expect("started");
        let id = |id: u32| libc::pid_t::try_from(id).expect("a number");
        let (this, other) = (id(std::process::id()), id(child.id()));
        assert!(is_of(this, this, None));
        assert!(is_of(other, this, None));
        assert!(!is_of(this, other, None));
        let _ = child.kill();
        let _ = child.wait();
    }
}
