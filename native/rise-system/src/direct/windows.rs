//! Windows' media engine with its `PlayReady` module, as Edge uses them. Windows decrypts and plays
//! the sound in a protected process of its own, which it starts as a child of this one.

use std::ffi::c_void;
use std::fs::File;
use std::path::{Path, PathBuf};
use std::sync::mpsc::{channel, Receiver, RecvTimeoutError, Sender};
use std::sync::{Arc, Mutex, PoisonError};
use std::time::Duration;

use rise_core::streaming::client::{DirectEvent, DirectOrder, DirectSong};
use windows::core::{
    implement, w, AgileReference, IUnknown, Interface, Result, BSTR, GUID, HSTRING, PCWSTR,
    PROPVARIANT,
};
use windows::Win32::Foundation::{BOOL, E_FAIL, S_OK};
use windows::Win32::Media::MediaFoundation::*;
use windows::Win32::System::Com::StructuredStorage::CreateStreamOnHGlobal;
use windows::Win32::System::Com::{
    CoCreateInstance, CoInitializeEx, CoUninitialize, IStream, CLSCTX_ALL, COINIT_MULTITHREADED,
    STATFLAG_NONAME, STATSTG, STREAM_SEEK_SET,
};
use windows::Win32::System::Time::{
    GetTimeZoneInformation, TIME_ZONE_ID_INVALID, TIME_ZONE_INFORMATION,
};
use windows::Win32::UI::Shell::PropertiesSystem::{
    IPropertyStore, PSCreateMemoryPropertyStore, PROPERTYKEY,
};

use super::Tell;
use crate::win::{interfaces, open_device};

#[path = "protection.rs"]
mod protection;
#[path = "source.rs"]
mod source;

use source::Track;

pub const IS_SUPPORTED: bool = true;

const KEY_SYSTEM: PCWSTR = w!("com.microsoft.playready.recommendation");
/// Tells what this app stores for its protection from what others do.
const ORIGIN: PCWSTR = w!("5b0f4f3d8c6e4a0c9f21d7a3b8e61c42");
/// Makes the parts of the protection inside Windows' protected process.
const PROTECTED_STORE: GUID = GUID::from_u128(0x2df7b51e_797b_4d06_be71_d14a52cf8421);
const CLASS_NAME: GUID = GUID::from_u128(0x77631a31_e5e7_4785_bf17_20f57b224802);
const CLASS_DATA: GUID = GUID::from_u128(0x3e73735c_e6c0_481d_8260_ee5db1343b5f);

/// Windows' "Trusted Audio Drivers", which protected sound goes through.
const TRUSTED_AUDIO: GUID = GUID::from_u128(0xffbb6e3f_ccfe_4d84_90d9_421418b03a8e);

// The kinds of values in a `PROPVARIANT`.
const NUMBER: u16 = 19;
const TEXT: u16 = 31;
const OBJECT: u16 = 13;
const LIST: u16 = 0x100C;

/// How often the volume changes while a song fades.
const FADE_STEP: Duration = Duration::from_millis(50);
/// The engine says where it is every quarter of a second, so this is soon enough to see a fade come.
const BEFORE_FADE: f64 = 0.5;

/// What the thread of the player hears.
enum Said {
    Order(DirectOrder),
    /// From the engine that plays the song with this number.
    Engine(u64, MF_MEDIA_ENGINE_EVENT, usize, u32),
    Challenge(u64, Vec<u8>),
}

pub struct Player {
    folder: PathBuf,
    tell: Tell,
    line: Mutex<Option<Sender<Said>>>,
    trusted_audio: Arc<Mutex<Option<File>>>,
}

impl Player {
    pub fn new(folder: &Path, tell: Tell) -> Self {
        Self {
            folder: folder.to_owned(),
            tell,
            line: Mutex::new(None),
            trusted_audio: Arc::default(),
        }
    }

    /// Windows takes its driver for protected sound away when nothing has used it for some minutes,
    /// and then needs five seconds to bring it back, which the next song would wait for. It stays
    /// as long as somebody has it open, which takes neither memory nor work.
    fn keep_ready(&self) {
        let kept = Arc::clone(&self.trusted_audio);
        let thread = std::thread::Builder::new().name("rise-direct-ready".into());
        // Songs only start later without it.
        let _ = thread.spawn(move || {
            let mut kept = kept.lock().unwrap_or_else(PoisonError::into_inner);
            if kept.is_none() {
                let paths = interfaces(&TRUSTED_AUDIO).unwrap_or_default();
                *kept = paths.iter().find_map(|path| open_device(path, 0).ok());
            }
        });
    }

    pub fn order(&self, order: &DirectOrder) {
        if matches!(order, DirectOrder::Ready) {
            self.keep_ready();
            return;
        }
        let mut line = self.line.lock().unwrap_or_else(PoisonError::into_inner);
        if matches!(order, DirectOrder::Open(_)) && line.is_none() {
            let (sender, receiver) = channel();
            let (own, folder, tell) = (sender.clone(), self.folder.clone(), Arc::clone(&self.tell));
            let thread = std::thread::Builder::new().name("rise-direct".into());
            if thread
                .spawn(move || run(&receiver, own, folder, tell))
                .is_err()
            {
                return;
            }
            *line = Some(sender);
        }
        if let Some(sender) = &*line {
            let _ = sender.send(Said::Order(order.clone()));
        }
        // The thread ends with this order.
        if matches!(order, DirectOrder::Close) {
            *line = None;
        }
    }
}

impl Drop for Player {
    fn drop(&mut self) {
        self.order(&DirectOrder::Close);
    }
}

/// How far the clock of this computer is ahead of UTC, in seconds.
pub fn utc_offset() -> Option<i32> {
    const DAYLIGHT: u32 = 2;
    let mut zone = TIME_ZONE_INFORMATION::default();
    // SAFETY: `zone` is valid for writes.
    let kind = unsafe { GetTimeZoneInformation(&mut zone) };
    if kind == TIME_ZONE_ID_INVALID {
        return None;
    }
    let extra = if kind == DAYLIGHT {
        zone.DaylightBias
    } else {
        zone.StandardBias
    };
    Some(-60 * (zone.Bias + extra))
}

fn run(receiver: &Receiver<Said>, sender: Sender<Said>, folder: PathBuf, tell: Tell) {
    // SAFETY: paired with `CoUninitialize` below, after everything made in between is gone.
    if unsafe { CoInitializeEx(None, COINIT_MULTITHREADED) }.is_err() {
        return;
    }
    // SAFETY: paired with `MFShutdown` below, likewise.
    if unsafe { MFStartup(MF_VERSION, MFSTARTUP_FULL) }.is_ok() {
        Work {
            sender,
            folder,
            tell,
            module: None,
            song: None,
        }
        .follow(receiver);
        // SAFETY: see above.
        let _ = unsafe { MFShutdown() };
    }
    // SAFETY: see above.
    unsafe { CoUninitialize() };
}

/// The player, on its thread.
struct Work {
    sender: Sender<Said>,
    folder: PathBuf,
    tell: Tell,
    module: Option<IMFContentDecryptionModule>,
    song: Option<Playing>,
}

/// The song that is open.
struct Playing {
    number: u64,
    session: IMFContentDecryptionModuleSession,
    engine: IMFMediaEngine,
    track: Arc<Track>,
    /// In seconds, as are the other lengths here.
    start_at: f64,
    duration: f64,
    volume: f64,
    crossfade: f64,
    is_licensed: bool,
    is_wanted: bool,
    is_heard: bool,
    /// Set until the song has faded in.
    fades_in: bool,
}

impl Drop for Playing {
    fn drop(&mut self) {
        // SAFETY: both are alive, and nothing uses them after this. Closing twice does no harm.
        unsafe {
            let _ = self.engine.Shutdown();
            let _ = self.session.Close();
        }
        self.track.close();
    }
}

impl Playing {
    fn position(&self) -> f64 {
        // SAFETY: the engine is alive until this is dropped.
        let position = unsafe { self.engine.GetCurrentTime() };
        if position.is_finite() {
            position
        } else {
            0.0
        }
    }

    fn position_ms(&self) -> i64 {
        (self.position() * 1000.0) as i64
    }

    /// Whether the volume has to change by itself about now.
    fn is_near_fade(&self) -> bool {
        let is_running = self.is_heard && self.is_wanted && self.crossfade > 0.0;
        is_running
            && (self.fades_in || self.duration - self.position() < self.crossfade + BEFORE_FADE)
    }

    /// Songs fade as they do in Apple's web player here: up over their first seconds, and down over
    /// their last.
    fn apply_volume(&mut self) {
        let position = self.position();
        let mut share = 1.0;
        if self.crossfade > 0.0 && self.duration > 2.0 * self.crossfade {
            self.fades_in &= position < self.crossfade;
            if self.fades_in {
                share = position / self.crossfade;
            }
            share = f64::min(share, (self.duration - position) / self.crossfade).clamp(0.0, 1.0);
        } else {
            self.fades_in = false;
        }
        // SAFETY: the engine is alive.
        let _ = unsafe { self.engine.SetVolume(self.volume * share * share) };
    }

    fn play(&self) -> Result<()> {
        // SAFETY: the engine is alive.
        unsafe { self.engine.Play() }
    }
}

impl Work {
    fn follow(&mut self, receiver: &Receiver<Said>) {
        loop {
            let is_near_fade = self.song.as_ref().is_some_and(Playing::is_near_fade);
            let said = if is_near_fade {
                receiver.recv_timeout(FADE_STEP)
            } else {
                receiver.recv().map_err(|_| RecvTimeoutError::Disconnected)
            };
            if is_near_fade {
                if let Some(song) = &mut self.song {
                    song.apply_volume();
                }
            }
            match said {
                Ok(Said::Order(DirectOrder::Close)) | Err(RecvTimeoutError::Disconnected) => return,
                Ok(Said::Order(order)) => self.obey(order),
                Ok(Said::Engine(number, event, why, code)) => {
                    self.on_event(number, event, why, code);
                }
                Ok(Said::Challenge(number, message)) => {
                    (self.tell)(number, DirectEvent::Challenge(message));
                }
                Err(RecvTimeoutError::Timeout) => {}
            }
        }
    }

    fn fail(&mut self, number: u64, what: &str, error: &windows::core::Error) {
        self.song = None;
        let why = format!("{what}: {} ({:?})", error.message(), error.code());
        (self.tell)(number, DirectEvent::Failed(why));
    }

    fn obey(&mut self, order: DirectOrder) {
        if let DirectOrder::Open(song) = order {
            let number = song.number;
            if let Err(error) = self.open(&song) {
                self.fail(number, "Windows did not open the song", &error);
            }
            return;
        }
        let Some(song) = &mut self.song else {
            return;
        };
        let number = song.number;
        let done = match order {
            DirectOrder::License { song: of, license } if of == number => song.license(&license),
            DirectOrder::Piece {
                song: of,
                index,
                piece,
            } if of == number => {
                song.track.add(index, piece);
                Ok(())
            }
            DirectOrder::Play => {
                song.is_wanted = true;
                if song.is_heard {
                    song.play()
                } else {
                    Ok(())
                }
            }
            DirectOrder::Pause => {
                song.is_wanted = false;
                // SAFETY: the engine is alive.
                unsafe { song.engine.Pause() }
            }
            DirectOrder::Seek(position) => {
                song.fades_in = false;
                // SAFETY: the engine is alive.
                unsafe { song.engine.SetCurrentTime(position as f64 / 1000.0) }
            }
            DirectOrder::Volume(volume) => {
                song.volume = f64::from(volume) / 1e6;
                song.apply_volume();
                Ok(())
            }
            DirectOrder::Crossfade(seconds) => {
                song.crossfade = f64::from(seconds);
                song.apply_volume();
                Ok(())
            }
            DirectOrder::Stop => {
                self.song = None;
                Ok(())
            }
            _ => Ok(()),
        };
        if let Err(error) = done {
            self.fail(number, "Windows' player failed", &error);
        }
    }

    fn open(&mut self, song: &DirectSong) -> Result<()> {
        self.song = None;
        let module = match &self.module {
            Some(module) => module.clone(),
            None => {
                let module = open_module(&self.folder)?;
                self.module.insert(module).clone()
            }
        };
        let number = song.number;
        let callbacks: IMFContentDecryptionModuleSessionCallbacks = OnSession {
            number,
            sender: self.sender.clone(),
        }
        .into();
        let tell = Arc::clone(&self.tell);
        let need = Box::new(move |index| tell(number, DirectEvent::Need(index)));
        let track = Track::new(song, module.clone(), need)?;
        // SAFETY: the module is alive, and Windows holds on to what it is given.
        let session =
            unsafe { module.CreateSession(MF_MEDIAKEYSESSION_TYPE_TEMPORARY, &callbacks) }?;
        let engine = self.engine(number, &module, &track)?;
        let mut playing = Playing {
            number,
            session,
            engine,
            track,
            start_at: song.start_at as f64 / 1000.0,
            duration: song.duration as f64 / 1000.0,
            volume: f64::from(song.volume) / 1e6,
            crossfade: f64::from(song.crossfade),
            is_licensed: false,
            is_wanted: true,
            is_heard: false,
            fades_in: song.start_at == 0,
        };
        playing.apply_volume();
        // SAFETY: the session is alive, and copies the bytes.
        unsafe {
            playing
                .session
                .GenerateRequest(w!("cenc"), &song.protection)
        }?;
        self.song = Some(playing);
        Ok(())
    }

    fn engine(
        &self,
        number: u64,
        module: &IMFContentDecryptionModule,
        track: &Arc<Track>,
    ) -> Result<IMFMediaEngine> {
        let callback: IMFMediaEngineNotify = OnEngine {
            number,
            sender: self.sender.clone(),
        }
        .into();
        let extension: IMFMediaEngineExtension = Extension(track.source().cast()?).into();
        // SAFETY: every object is alive, and the engine holds on to those it is given.
        unsafe {
            let factory: IMFMediaEngineClassFactory =
                CoCreateInstance(&CLSID_MFMediaEngineClassFactory, None, CLSCTX_ALL)?;
            let mut settings = None;
            MFCreateAttributes(&mut settings, 3)?;
            let settings = settings.ok_or(E_FAIL)?;
            settings.SetUnknown(&MF_MEDIA_ENGINE_CALLBACK, &callback)?;
            settings.SetUnknown(&MF_MEDIA_ENGINE_EXTENSION, &extension)?;
            settings.SetUINT32(
                &MF_MEDIA_ENGINE_CONTENT_PROTECTION_FLAGS,
                MF_MEDIA_ENGINE_ENABLE_PROTECTED_CONTENT.0 as u32,
            )?;
            let engine = factory.CreateInstance(MF_MEDIA_ENGINE_AUDIOONLY.0 as u32, &settings)?;
            engine
                .cast::<IMFMediaEngineProtectedContent>()?
                .SetContentProtectionManager(&protection::manager(module)?)?;
            Ok(engine)
        }
    }

    fn on_event(&mut self, number: u64, event: MF_MEDIA_ENGINE_EVENT, why: usize, code: u32) {
        let Some(song) = self.song.as_mut().filter(|song| song.number == number) else {
            return;
        };
        let position = song.position_ms();
        // SAFETY: the engine is alive.
        let is_seeking = unsafe { song.engine.IsSeeking() }.as_bool();
        let said = match event {
            MF_MEDIA_ENGINE_EVENT_LOADEDMETADATA if song.start_at > 0.0 => {
                // It is only heard once it is there.
                // SAFETY: the engine is alive.
                let moved = unsafe { song.engine.SetCurrentTime(song.start_at) };
                if let Err(error) = moved {
                    self.fail(number, "Windows did not go on where the song was", &error);
                }
                return;
            }
            MF_MEDIA_ENGINE_EVENT_SEEKED if !song.is_heard => {
                if let Err(error) = song.play() {
                    self.fail(number, "Windows did not play the song", &error);
                }
                return;
            }
            MF_MEDIA_ENGINE_EVENT_PLAYING if !song.is_heard => {
                song.is_heard = true;
                song.apply_volume();
                // It may have been paused while it was opened.
                if !song.is_wanted {
                    // SAFETY: the engine is alive.
                    let _ = unsafe { song.engine.Pause() };
                }
                DirectEvent::Started
            }
            MF_MEDIA_ENGINE_EVENT_PLAYING
            | MF_MEDIA_ENGINE_EVENT_TIMEUPDATE
            | MF_MEDIA_ENGINE_EVENT_SEEKED
                if !is_seeking =>
            {
                DirectEvent::At(position)
            }
            MF_MEDIA_ENGINE_EVENT_WAITING if song.is_heard && song.is_wanted => {
                DirectEvent::Waiting(position)
            }
            MF_MEDIA_ENGINE_EVENT_ENDED => DirectEvent::Ended,
            MF_MEDIA_ENGINE_EVENT_ERROR => {
                self.song = None;
                DirectEvent::Failed(format!("Windows' player gave error {why} (0x{code:08X})"))
            }
            _ => return,
        };
        (self.tell)(number, said);
    }
}

impl Playing {
    /// The first license lets the song start.
    fn license(&mut self, license: &[u8]) -> Result<()> {
        // SAFETY: the session and the engine are alive, and copy what they are given.
        unsafe {
            self.session.Update(license)?;
            if std::mem::replace(&mut self.is_licensed, true) {
                return Ok(());
            }
            // The engine asks the extension for what is at this address.
            let address = format!("rise-song:{}", self.number);
            self.engine.SetSource(&BSTR::from(address))?;
            self.engine.Load()?;
            if self.start_at <= 0.0 {
                self.engine.Play()?;
            }
        }
        Ok(())
    }
}

#[implement(IMFMediaEngineNotify)]
struct OnEngine {
    number: u64,
    sender: Sender<Said>,
}

impl IMFMediaEngineNotify_Impl for OnEngine_Impl {
    fn EventNotify(&self, event: u32, why: usize, code: u32) -> Result<()> {
        let event = MF_MEDIA_ENGINE_EVENT(event as i32);
        let said = Said::Engine(self.number, event, why, code);
        // Nobody listens any more once the player is closed.
        let _ = self.sender.send(said);
        Ok(())
    }
}

#[implement(IMFContentDecryptionModuleSessionCallbacks)]
struct OnSession {
    number: u64,
    sender: Sender<Said>,
}

impl IMFContentDecryptionModuleSessionCallbacks_Impl for OnSession_Impl {
    fn KeyMessage(
        &self,
        kind: MF_MEDIAKEYSESSION_MESSAGETYPE,
        message: *const u8,
        length: u32,
        _: &PCWSTR,
    ) -> Result<()> {
        let is_question = kind == MF_MEDIAKEYSESSION_MESSAGETYPE_LICENSE_REQUEST
            || kind == MF_MEDIAKEYSESSION_MESSAGETYPE_LICENSE_RENEWAL;
        if is_question && !message.is_null() {
            // SAFETY: Windows gives a message of this length, valid during the call.
            let message = unsafe { std::slice::from_raw_parts(message, length as usize) };
            let said = Said::Challenge(self.number, message.to_vec());
            let _ = self.sender.send(said);
        }
        Ok(())
    }

    fn KeyStatusChanged(&self) -> Result<()> {
        Ok(())
    }
}

/// Gives the engine the song when it asks what is at the address.
#[implement(IMFMediaEngineExtension)]
struct Extension(IUnknown);

impl IMFMediaEngineExtension_Impl for Extension_Impl {
    fn CanPlayType(&self, _: BOOL, _: &BSTR) -> Result<MF_MEDIA_ENGINE_CANPLAY> {
        Ok(MF_MEDIA_ENGINE_CANPLAY_NOT_SUPPORTED)
    }

    fn BeginCreateObject(
        &self,
        _: &BSTR,
        _: Option<&IMFByteStream>,
        kind: MF_OBJECT_TYPE,
        _: *mut Option<IUnknown>,
        callback: Option<&IMFAsyncCallback>,
        state: Option<&IUnknown>,
    ) -> Result<()> {
        if kind != MF_OBJECT_MEDIASOURCE {
            return Err(MF_E_UNEXPECTED.into());
        }
        // SAFETY: Windows gave the callback and its state, and holds on to the result.
        unsafe {
            let result = MFCreateAsyncResult(None::<&IUnknown>, callback, state)?;
            result.SetStatus(S_OK)?;
            MFInvokeCallback(&result)
        }
    }

    fn CancelObjectCreation(&self, _: Option<&IUnknown>) -> Result<()> {
        Ok(())
    }

    fn EndCreateObject(&self, _: Option<&IMFAsyncResult>) -> Result<IUnknown> {
        Ok(self.0.clone())
    }
}

/// Makes what the module asks for inside Windows' protected process.
#[implement(IMFPMPHostApp)]
struct Host(AgileReference<IMFPMPHost>);

impl IMFPMPHostApp_Impl for Host_Impl {
    fn LockProcess(&self) -> Result<()> {
        // SAFETY: the reference gives a host that works on this thread.
        unsafe { self.0.resolve()?.LockProcess() }
    }

    fn UnlockProcess(&self) -> Result<()> {
        // SAFETY: as above.
        unsafe { self.0.resolve()?.UnlockProcess() }
    }

    fn ActivateClassById(
        &self,
        id: &PCWSTR,
        data: Option<&IStream>,
        iid: *const GUID,
        out: *mut *mut c_void,
    ) -> Result<()> {
        // SAFETY: `id`, `data`, `iid` and `out` are as Windows gives them, valid during the call.
        // The buffer is as long as the stream says it is.
        unsafe {
            let mut about = None;
            MFCreateAttributes(&mut about, 2)?;
            let about = about.ok_or(E_FAIL)?;
            about.SetString(&CLASS_NAME, *id)?;
            if let Some(data) = data {
                let mut size = STATSTG::default();
                data.Stat(&mut size, STATFLAG_NONAME)?;
                let mut bytes = vec![0; size.cbSize as usize];
                let mut count = 0;
                let room = bytes.len() as u32;
                data.Read(bytes.as_mut_ptr().cast(), room, Some(&mut count))
                    .ok()?;
                bytes.truncate(count as usize);
                about.SetBlob(&CLASS_DATA, &bytes)?;
            }
            let stream = CreateStreamOnHGlobal(None, true)?;
            MFSerializeAttributesToStream(&about, 0, &stream)?;
            stream.Seek(0, STREAM_SEEK_SET, None)?;
            let made: IMFActivate = self
                .0
                .resolve()?
                .CreateObjectByCLSID(&PROTECTED_STORE, &stream)?;
            (Interface::vtable(&made).ActivateObject)(made.as_raw(), iid, out).ok()
        }
    }
}

/// A `PROPVARIANT` that only refers to what it has, for which the bindings have no safe way.
#[repr(C)]
struct Raw {
    kind: u16,
    reserved: [u16; 3],
    first: usize,
    second: usize,
}

fn set(store: &IPropertyStore, key: (u128, u32), kind: u16, value: (usize, usize)) -> Result<()> {
    let raw = Raw {
        kind,
        reserved: [0; 3],
        first: value.0,
        second: value.1,
    };
    let key = PROPERTYKEY {
        fmtid: GUID::from_u128(key.0),
        pid: key.1,
    };
    const { assert!(size_of::<Raw>() == size_of::<PROPVARIANT>()) };
    // SAFETY: the layout is that of a `PROPVARIANT`, what it refers to outlives the call, and the
    // store copies it. As it is only borrowed, nothing is freed here.
    unsafe { store.SetValue(&key, (&raw const raw).cast::<PROPVARIANT>()) }
}

fn new_store() -> Result<IPropertyStore> {
    let mut store = std::ptr::null_mut();
    // SAFETY: Windows writes an object of the type that is asked for, which is owned here.
    unsafe {
        PSCreateMemoryPropertyStore(&IPropertyStore::IID, &mut store)?;
        Ok(IPropertyStore::from_raw(store))
    }
}

/// Opens Windows' `PlayReady`, and the protected process it works in.
fn open_module(folder: &Path) -> Result<IMFContentDecryptionModule> {
    const AUDIO: (u128, u32) = (0x980fbb84_297d_4ea7_895f_bcf28a462881, 6);
    const VIDEO: (u128, u32) = (0xb172f83d_30dd_4c10_8006_ed53da4d3bdb, 7);
    const KEEPS_STATE: (u128, u32) = (0x5d4df6ae_9af1_4e3d_955b_0e4bd22fedf0, 5);
    const HAS_ID: (u128, u32) = (0x7dc9c4a5_12be_497e_8bff_9b60b2dc5845, 4);
    const ORIGIN_ID: (u128, u32) = (0x1218a3e2_cfb0_4c98_90e5_5f5818d4b67e, 2);
    const STORE_PATH: (u128, u32) = (0x77d993b9_ba61_4bb7_92c6_18c86a189c06, 2);

    std::fs::create_dir_all(folder)?;
    let folder = HSTRING::from(folder);
    // It wants to hear of one kind of video, which may be of any kind.
    let video = new_store()?;
    let videos = Raw {
        kind: OBJECT,
        reserved: [0; 3],
        first: video.as_raw() as usize,
        second: 0,
    };
    let wishes = new_store()?;
    set(&wishes, AUDIO, LIST, (0, 0))?;
    set(&wishes, VIDEO, LIST, (1, &raw const videos as usize))?;
    set(&wishes, KEEPS_STATE, NUMBER, (1, 0))?;
    set(&wishes, HAS_ID, NUMBER, (1, 0))?;
    let places = new_store()?;
    set(&places, ORIGIN_ID, TEXT, (ORIGIN.0 as usize, 0))?;
    set(&places, STORE_PATH, TEXT, (folder.as_ptr() as usize, 0))?;

    // SAFETY: every object is alive during the calls, and Windows writes objects of the types that
    // are asked for.
    unsafe {
        let factory: IMFMediaEngineClassFactory4 =
            CoCreateInstance(&CLSID_MFMediaEngineClassFactory, None, CLSCTX_ALL)?;
        let mut modules = std::ptr::null_mut();
        factory.CreateContentDecryptionModuleFactory(
            KEY_SYSTEM,
            &IMFContentDecryptionModuleFactory::IID,
            &mut modules,
        )?;
        let modules = IMFContentDecryptionModuleFactory::from_raw(modules);
        let access = modules.CreateContentDecryptionModuleAccess(KEY_SYSTEM, &[Some(wishes)])?;
        let module = access.CreateContentDecryptionModule(&places)?;
        let services: IMFGetService = module.cast()?;
        let host: IMFPMPHost = services.GetService(&MF_CONTENTDECRYPTIONMODULE_SERVICE)?;
        let host: IMFPMPHostApp = Host(AgileReference::new(&host)?).into();
        module.SetPMPHostApp(&host)?;
        Ok(module)
    }
}
