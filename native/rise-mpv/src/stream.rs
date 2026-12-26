//! Lets mpv play what it cannot read itself: audio CDs, which the libmpv the player ships with has
//! no support for, and MIDI files. Both are given to it as WAV files, under schemes of their own.

use std::borrow::Cow;
use std::ffi::{c_char, c_int, c_void, CStr};
use std::fs::File;
use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex, PoisonError, Weak};

use rise_core::media::{formats, source};
use rise_core::playback::midi::MidiStream;
use rise_core::playback::sound_font::{self, SoundFont};
use rise_core::playback::wav::Source;
use rise_core::{CoreError, CoreResult};
use rise_system::cd::TrackStream;

const CD: &str = "risecd";
const MIDI: &str = "risemidi";
/// Every scheme, and what opens its addresses.
pub(crate) const SCHEMES: [(&CStr, Open); 2] = [(c"risecd", open_cd), (c"risemidi", open_midi)];
const ERROR_LOADING_FAILED: c_int = -13;

/// The instruments that play MIDI files.
struct Instruments {
    path: Option<PathBuf>,
    /// They take some 30 MB, so they are only kept while a file plays.
    loaded: Weak<SoundFont>,
}

static INSTRUMENTS: Mutex<Instruments> = Mutex::new(Instruments {
    path: None,
    loaded: Weak::new(),
});

/// Has MIDI files played with the instruments of a sound font. Without one none can be
/// played.
pub fn use_sound_font(path: &Path) {
    let mut instruments = INSTRUMENTS.lock().unwrap_or_else(PoisonError::into_inner);
    *instruments = Instruments {
        path: Some(path.to_owned()),
        loaded: Weak::new(),
    };
}

fn instruments() -> CoreResult<Arc<SoundFont>> {
    let mut instruments = INSTRUMENTS.lock().unwrap_or_else(PoisonError::into_inner);
    if let Some(loaded) = instruments.loaded.upgrade() {
        return Ok(loaded);
    }
    let path = instruments.path.as_ref();
    let path = path.ok_or_else(|| CoreError::Refused("There is no sound font.".into()))?;
    let file = File::open(path).map_err(|error| CoreError::io(path, error))?;
    let loaded = sound_font::read(file)?;
    instruments.loaded = Arc::downgrade(&loaded);
    Ok(loaded)
}

fn read(path: &Path) -> CoreResult<Vec<u8>> {
    std::fs::read(path).map_err(|error| CoreError::io(path, error))
}

/// What mpv opens for an address: a track on an audio CD and a MIDI file have others.
pub(crate) fn address_for(address: &str) -> Cow<'_, str> {
    if formats::is_midi_source(address) && !address.contains("://") {
        return format!("{MIDI}://{address}").into();
    }
    let is_cd = address
        .get(..7)
        .is_some_and(|scheme| scheme.eq_ignore_ascii_case("cdda://"));
    let disc = is_cd.then(|| source::disc_of(address));
    match disc.map(|disc| (disc.device, disc.track)) {
        Some((Some(device), track @ Some(_))) => source::disc_address(CD, &device, track).into(),
        _ => address.into(),
    }
}

/// What to call something that was opened by one of our own addresses. mpv would show the address.
pub(crate) fn name_for(opened: &str) -> Option<String> {
    match opened.split_once("://")? {
        (MIDI, path) => Some(source::display_name(path)),
        (CD, track) => Some(source::display_name(&format!("cdda://{track}"))),
        _ => None,
    }
}

/// An `mpv_stream_cb_info`.
#[repr(C)]
pub(crate) struct StreamInfo {
    cookie: *mut c_void,
    read: Option<unsafe extern "C" fn(*mut c_void, *mut c_char, u64) -> i64>,
    seek: Option<unsafe extern "C" fn(*mut c_void, i64) -> i64>,
    size: Option<unsafe extern "C" fn(*mut c_void) -> i64>,
    close: Option<unsafe extern "C" fn(*mut c_void)>,
    cancel: Option<unsafe extern "C" fn(*mut c_void)>,
}

/// Opens an address for mpv.
pub(crate) type Open = unsafe extern "C" fn(*mut c_void, *mut c_char, *mut StreamInfo) -> c_int;

unsafe extern "C" fn open_cd(_: *mut c_void, address: *mut c_char, info: *mut StreamInfo) -> c_int {
    // SAFETY: mpv gives a terminated string, and a place to write to.
    unsafe {
        open(address, info, |address| {
            Ok(Box::new(TrackStream::open(address)?))
        })
    }
}

unsafe extern "C" fn open_midi(
    _: *mut c_void,
    address: *mut c_char,
    info: *mut StreamInfo,
) -> c_int {
    // SAFETY: as above.
    unsafe {
        open(address, info, |address| {
            let path = address.split_once("://").map_or(address, |(_, path)| path);
            let file = read(Path::new(path))?;
            Ok(Box::new(MidiStream::new(&file, &instruments()?)?))
        })
    }
}

/// # Safety
/// `address` must be a terminated string, and `info` writable.
unsafe fn open(
    address: *const c_char,
    info: *mut StreamInfo,
    open: impl FnOnce(&str) -> CoreResult<Box<dyn Source>>,
) -> c_int {
    // SAFETY: the caller's promise.
    let address = unsafe { CStr::from_ptr(address) }.to_string_lossy();
    // Nothing may be thrown into mpv, and a damaged file could trip the reader of it.
    let opened = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| open(&address)));
    let Ok(Ok(source)) = opened else {
        return ERROR_LOADING_FAILED;
    };
    // SAFETY: the caller's promise.
    unsafe { info.write(StreamInfo::of(source)) };
    0
}

impl StreamInfo {
    /// Hands a file over to mpv, which closes it.
    pub(crate) fn of(source: Box<dyn Source>) -> Self {
        Self {
            // A pointer to it has two parts, so it gets a box of its own.
            cookie: Box::into_raw(Box::new(source)).cast(),
            read: Some(read_some),
            seek: Some(seek),
            size: Some(size),
            close: Some(close),
            cancel: None,
        }
    }
}

// SAFETY: for each of these, mpv gives back the cookie from `open`, on one thread at a time, and
// not again once it was closed.

unsafe extern "C" fn read_some(source: *mut c_void, buffer: *mut c_char, bytes: u64) -> i64 {
    // SAFETY: as above, and mpv allocated and may read `bytes` bytes.
    let (source, buffer) = unsafe {
        // The buffer may not be initialised, and a slice of it must be.
        buffer.write_bytes(0, bytes as usize);
        (
            &mut *source.cast::<Box<dyn Source>>(),
            std::slice::from_raw_parts_mut(buffer.cast::<u8>(), bytes as usize),
        )
    };
    let read = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| source.read(buffer)));
    read.ok().flatten().map_or(-1, |bytes| bytes as i64)
}

unsafe extern "C" fn seek(source: *mut c_void, position: i64) -> i64 {
    // SAFETY: as above.
    let source = unsafe { &mut *source.cast::<Box<dyn Source>>() };
    let went = u64::try_from(position).is_ok_and(|position| source.seek(position));
    if went {
        position
    } else {
        -1
    }
}

unsafe extern "C" fn size(source: *mut c_void) -> i64 {
    // SAFETY: as above.
    unsafe { &*source.cast::<Box<dyn Source>>() }.len() as i64
}

unsafe extern "C" fn close(source: *mut c_void) {
    // SAFETY: as above; the box is the one `of` made.
    drop(unsafe { Box::from_raw(source.cast::<Box<dyn Source>>()) });
}

#[cfg(test)]
pub(crate) mod tests {
    use std::time::Instant;

    use super::*;
    use crate::{Event, Mpv};

    /// Three seconds of sound that is not on any disc.
    unsafe extern "C" fn open_pretend(
        _: *mut c_void,
        _: *mut c_char,
        info: *mut StreamInfo,
    ) -> c_int {
        let read = |first: i32, _: i32, bytes: &mut [u8]| {
            bytes.fill(first as u8);
            true
        };
        let track = TrackStream::new(100..325, Box::new(read));
        // SAFETY: mpv gives a place to write to.
        unsafe { info.write(StreamInfo::of(Box::new(track))) };
        0
    }

    /// The libmpv the Windows app ships, or the one Linux has. Without one there is nothing to test.
    pub(crate) fn library() -> Option<PathBuf> {
        if cfg!(windows) {
            let system = if cfg!(target_arch = "aarch64") {
                "ARM64"
            } else if cfg!(target_arch = "x86") {
                "x86"
            } else {
                "x64"
            };
            let library = Path::new(env!("CARGO_MANIFEST_DIR"))
                .join("../../apps/Rise.Player.App/Native")
                .join(system)
                .join("libmpv-2.dll");
            return library.canonicalize().ok();
        }
        let library = if cfg!(target_os = "macos") {
            "libmpv.2.dylib"
        } else {
            "libmpv.so.2"
        };
        // SAFETY: loading libmpv runs its initialisers, which ask nothing of us.
        let is_there = unsafe { libloading::Library::new(library) }.is_ok();
        is_there.then(|| library.into())
    }

    /// A file that plays one held note for a second, twice.
    fn midi_file() -> Vec<u8> {
        let events = [
            0, 0xC0, 19, 0, 0x90, 60, 100, 0x81, 0x48, 0x80, 60, 0, 0, 0x90, 64, 100, 0x81, 0x48,
            0x80, 64, 0, 0, 0xFF, 0x2F, 0,
        ];
        let mut file = b"MThd\0\0\0\x06\0\0\0\x01\0\x64MTrk\0\0\0".to_vec();
        file.push(events.len() as u8);
        file.extend(events);
        file
    }

    #[test]
    fn mpv_plays_a_track_and_a_midi_file() {
        let Some(library) = library() else {
            return;
        };
        let options = [("vo", "null"), ("ao", "null"), ("pause", "yes")];
        let mpv = Mpv::new(&library, &options, &[]).expect("mpv");
        let wait = |wanted: fn(&Event) -> bool| {
            let since = Instant::now();
            std::iter::repeat_with(|| mpv.wait_event(1.0))
                .take_while(|_| since.elapsed().as_secs() < 20)
                .find(wanted)
                .expect("the event")
        };
        mpv.protocol(c"pretend", std::ptr::null_mut(), open_pretend)
            .expect("protocol");
        mpv.command(&["loadfile", "pretend://track"]).expect("load");
        wait(|event| matches!(event, Event::FileLoaded));
        assert_eq!(mpv.number("duration"), Some(3.0));
        assert_eq!(mpv.text("track-list/0/demux-samplerate"), "44100");
        mpv.command(&["seek", "2.5", "absolute+exact"])
            .expect("seek");
        mpv.set_property("pause", "no").expect("play");
        wait(|event| matches!(event, Event::Ended(_)));

        // A drive that is not there fails, and does not hang.
        let address = address_for("cdda://?device=B:&track=1");
        mpv.command(&["loadfile", &address]).expect("load");
        wait(|event| matches!(event, Event::Broken(..)));

        let folder = std::env::temp_dir().join(format!("rise-midi-{}", std::process::id()));
        std::fs::create_dir_all(&folder).expect("folder");
        let file = folder.join("é #1 %20.mid");
        std::fs::write(&file, midi_file()).expect("write");
        let address = address_for(file.to_str().expect("path")).into_owned();
        mpv.command(&["loadfile", &address]).expect("load");
        wait(|event| matches!(event, Event::Broken(..)));

        let font = "../assets/GeneralUser-GS.flac";
        use_sound_font(&Path::new(env!("CARGO_MANIFEST_DIR")).join(font));
        mpv.command(&["loadfile", &address]).expect("load");
        wait(|event| matches!(event, Event::FileLoaded));
        assert_eq!(mpv.number("duration"), Some(5.0));
        assert_eq!(mpv.text("track-list/0/codec"), "pcm_f32le");
        mpv.command(&["seek", "4.5", "absolute+exact"])
            .expect("seek");
        wait(|event| matches!(event, Event::Ended(_)));

        // What it cannot read fails too.
        std::fs::write(&file, "no notes").expect("write");
        mpv.command(&["loadfile", &address]).expect("load");
        wait(|event| matches!(event, Event::Broken(..)));
        std::fs::remove_dir_all(&folder).expect("remove");
    }

    #[test]
    fn what_has_another_address_keeps_its_name() {
        let name = |address| name_for(&address_for(address));
        assert_eq!(name("/music/One.mid").as_deref(), Some("One.mid"));
        let track = name("cdda://?device=E:&track=2");
        assert_eq!(track.as_deref(), Some("Audio CD (E:)"));
        assert_eq!(name("/music/One.wav"), None);
        assert_eq!(name("https://a.example/One.mp3"), None);
    }

    #[test]
    fn what_mpv_cannot_read_has_another_address() {
        for (address, opened) in [
            ("cdda://?device=e:&track=3", "risecd://?device=E:&track=3"),
            (
                "CDDA://?device=/dev/sr0&track=1",
                "risecd://?device=/dev/sr0&track=1",
            ),
            ("cdda://?device=E:", "cdda://?device=E:"),
            ("dvd://?device=E:&track=3", "dvd://?device=E:&track=3"),
            ("é.mp3", "é.mp3"),
            (r"C:\Music\é.MID", r"risemidi://C:\Music\é.MID"),
            ("https://example.com/a.mid", "https://example.com/a.mid"),
        ] {
            assert_eq!(address_for(address), opened);
        }
    }
}
