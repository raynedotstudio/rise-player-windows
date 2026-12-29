//! The song as Windows' media engine wants to have it: a source that hands over one encrypted sample
//! after another. It has only the part of the song in memory that is about to be played.

use std::collections::{BTreeMap, HashSet, VecDeque};
use std::ffi::c_void;
use std::sync::atomic::{fence, AtomicU32, Ordering};
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};

use rise_core::streaming::apple::song::{SoundFormat, SoundPiece, SoundSample};
use rise_core::streaming::client::DirectSong;
use windows::core::{
    implement, ComObject, ComObjectInner, IUnknown, IUnknownImpl, Interface, Result, GUID, HRESULT,
    PROPVARIANT,
};
use windows::Win32::Foundation::{BOOL, E_FAIL, E_NOINTERFACE, E_NOTIMPL, E_POINTER, S_OK};
use windows::Win32::Media::Audio::WAVEFORMATEX;
use windows::Win32::Media::MediaFoundation::*;

/// How many pieces, of about ten seconds each, are had besides the one that is played.
const AHEAD: usize = 2;
/// The fastest a source may be asked to be; the engine only ever plays at 1.
const FASTEST: f32 = 8.0;
const AAC: u16 = 0x1610;

fn lock<T>(mutex: &Mutex<T>) -> MutexGuard<'_, T> {
    mutex.lock().unwrap_or_else(PoisonError::into_inner)
}

/// A place in the song: a piece and a sample in it.
#[derive(Default)]
struct State {
    pieces: BTreeMap<usize, Arc<SoundPiece>>,
    asked: HashSet<usize>,
    piece: usize,
    sample: usize,
    /// The place is this time instead, which has yet to be found in the piece.
    moved_to: Option<i64>,
    /// The samples the engine wants, each with the token it gave.
    wanted: VecDeque<Option<IUnknown>>,
    is_running: bool,
    has_begun: bool,
    /// Whether the engine knows the stream.
    is_known: bool,
    has_ended: bool,
}

/// The song, for both the player and the engine.
pub(super) struct Track {
    source_events: IMFMediaEventQueue,
    stream_events: IMFMediaEventQueue,
    about: IMFStreamDescriptor,
    key: GUID,
    starts: Vec<i64>,
    /// In units of 100 ns.
    duration: u64,
    module: IMFContentDecryptionModule,
    need: Box<dyn Fn(usize) + Send + Sync>,
    state: Mutex<State>,
    /// What decrypts the song, once the engine has asked for it.
    trust: Mutex<Option<(IMFTrustedInput, IUnknown)>>,
    /// The stream refers to the source, and both to this, until it is closed.
    ends: Mutex<Option<(IMFMediaSource, IMFMediaStream)>>,
}

// SAFETY: Media Foundation's own objects can be used on any thread, and the rest is locked.
unsafe impl Send for Track {}
// SAFETY: as above.
unsafe impl Sync for Track {}

fn media_type(format: &SoundFormat) -> Result<IMFMediaType> {
    let (channels, rate) = (format.channels, format.rate);
    let mut wave = Vec::new();
    wave.extend(AAC.to_le_bytes());
    wave.extend(channels.to_le_bytes());
    wave.extend(rate.to_le_bytes());
    wave.extend((rate * u32::from(channels) * 2).to_le_bytes());
    wave.extend(1_u16.to_le_bytes());
    wave.extend(16_u16.to_le_bytes());
    // Raw samples of any profile, then what the decoder is told.
    let mut rest = vec![0, 0, 0xFE, 0, 0, 0, 0, 0, 0, 0, 0, 0];
    rest.extend(&format.config);
    wave.extend((rest.len() as u16).to_le_bytes());
    wave.extend(rest);
    // SAFETY: the bytes are a `WAVEFORMATEX`, which may be unaligned, and as many as it says it has.
    unsafe {
        let kind = MFCreateMediaType()?;
        let length = wave.len() as u32;
        MFInitMediaTypeFromWaveFormatEx(&kind, wave.as_ptr().cast::<WAVEFORMATEX>(), length)?;
        Ok(kind)
    }
}

impl Track {
    /// `need` is told each piece that is wanted, once, and given to [`Track::add`] later.
    pub fn new(
        song: &DirectSong,
        module: IMFContentDecryptionModule,
        need: Box<dyn Fn(usize) + Send + Sync>,
    ) -> Result<Arc<Self>> {
        let kind = media_type(&song.format)?;
        // SAFETY: the objects are alive.
        let (source_events, stream_events, about) = unsafe {
            let about = MFCreateStreamDescriptor(0, &[Some(kind)])?;
            about.SetUINT32(&MF_SD_PROTECTED, 1)?;
            (MFCreateEventQueue()?, MFCreateEventQueue()?, about)
        };
        let state = State {
            pieces: BTreeMap::from([(song.first, Arc::clone(&song.piece))]),
            piece: song.first,
            ..State::default()
        };
        let track = Arc::new(Self {
            source_events,
            stream_events,
            about,
            key: GUID::from_u128(u128::from_be_bytes(song.key_id)),
            starts: song.starts.clone(),
            duration: u64::try_from(song.duration).unwrap_or(0) * 10_000,
            module,
            need,
            state: Mutex::new(state),
            trust: Mutex::new(None),
            ends: Mutex::new(None),
        });
        let source = Source::make(Arc::clone(&track));
        let stream = Stream(Arc::clone(&track)).into();
        *lock(&track.ends) = Some((source, stream));
        Ok(track)
    }

    /// The source, for as long as the song is open.
    pub fn source(&self) -> IUnknown {
        let ends = lock(&self.ends);
        // It is only taken away by `close`, after which nobody asks.
        ends.as_ref().map_or_else(
            || self.source_events.clone().into(),
            |ends| ends.0.clone().into(),
        )
    }

    fn ends(&self) -> Result<(IMFMediaSource, IMFMediaStream)> {
        lock(&self.ends).clone().ok_or_else(|| MF_E_SHUTDOWN.into())
    }

    /// Lets go of the song. What still refers to it has nothing any more.
    pub fn close(&self) {
        *lock(&self.state) = State::default();
        // SAFETY: the queues are alive, and may be shut down more than once.
        unsafe {
            let _ = self.source_events.Shutdown();
            let _ = self.stream_events.Shutdown();
        }
        // Dropped without the locks, as that can lead back here.
        let ends = lock(&self.ends).take();
        let trust = lock(&self.trust).take();
        drop((ends, trust));
    }

    pub fn add(&self, index: usize, piece: Arc<SoundPiece>) {
        {
            let mut state = lock(&self.state);
            // The listener may have gone elsewhere in the song since it was asked for.
            if state.asked.remove(&index) && (state.piece..=state.piece + AHEAD).contains(&index) {
                state.pieces.insert(index, piece);
            }
        }
        self.serve();
    }

    /// Gives the engine what it wants, as far as it is there, and asks for what comes next.
    fn serve(&self) {
        let missing = {
            let mut state = lock(&self.state);
            if let Err(error) = self.hand_over(&mut state) {
                // SAFETY: the queue is alive.
                let _ = unsafe {
                    self.source_events.QueueEventParamVar(
                        MEError.0 as u32,
                        &GUID::zeroed(),
                        error.code(),
                        std::ptr::null(),
                    )
                };
                return;
            }
            let state = &mut *state;
            if !state.has_begun {
                return;
            }
            let window = state.piece..(state.piece + AHEAD + 1).min(self.starts.len());
            state.pieces.retain(|index, _| window.contains(index));
            let missing = window
                .filter(|index| !state.pieces.contains_key(index) && state.asked.insert(*index));
            missing.collect::<Vec<_>>()
        };
        for index in missing {
            (self.need)(index);
        }
    }

    fn hand_over(&self, state: &mut State) -> Result<()> {
        while state.is_running && !state.wanted.is_empty() {
            if state.piece >= self.starts.len() {
                return self.end(state);
            }
            let Some(piece) = state.pieces.get(&state.piece).cloned() else {
                return Ok(());
            };
            if let Some(time) = state.moved_to.take() {
                let before = |s: &SoundSample| s.time + s.duration <= time;
                state.sample = piece.samples.partition_point(before);
            }
            let Some(sample) = piece.samples.get(state.sample) else {
                state.piece += 1;
                state.sample = 0;
                continue;
            };
            state.sample += 1;
            let token = state.wanted.pop_front().flatten();
            let made = self.sample(&piece.bytes, sample, token.as_ref())?;
            // SAFETY: the queue is alive, and holds on to the sample.
            unsafe {
                self.stream_events.QueueEventParamUnk(
                    MEMediaSample.0 as u32,
                    &GUID::zeroed(),
                    S_OK,
                    &made,
                )
            }?;
        }
        Ok(())
    }

    fn end(&self, state: &mut State) -> Result<()> {
        if std::mem::replace(&mut state.has_ended, true) {
            return Ok(());
        }
        tell(&self.stream_events, MEEndOfStream, std::ptr::null())?;
        tell(&self.source_events, MEEndOfPresentation, std::ptr::null())
    }

    fn sample(
        &self,
        bytes: &[u8],
        sample: &SoundSample,
        token: Option<&IUnknown>,
    ) -> Result<IMFSample> {
        let bytes = bytes
            .get(sample.start..sample.start + sample.length)
            .ok_or(E_FAIL)?;
        let length = bytes.len() as u32;
        // SAFETY: the buffer has room for `length` bytes while it is locked, and the objects are
        // alive.
        unsafe {
            let buffer = MFCreateMemoryBuffer(length)?;
            let mut place = std::ptr::null_mut();
            buffer.Lock(&mut place, None, None)?;
            std::ptr::copy_nonoverlapping(bytes.as_ptr(), place, bytes.len());
            buffer.Unlock()?;
            buffer.SetCurrentLength(length)?;
            let made = MFCreateSample()?;
            made.AddBuffer(&buffer)?;
            made.SetSampleTime(sample.time)?;
            made.SetSampleDuration(sample.duration)?;
            made.SetUINT32(&MFSampleExtension_CleanPoint, 1)?;
            if !sample.marker.is_empty() {
                const COUNTER_MODE: u32 = 1;
                made.SetUINT32(&MFSampleExtension_Encryption_ProtectionScheme, COUNTER_MODE)?;
                made.SetGUID(&MFSampleExtension_Content_KeyID, &self.key)?;
                made.SetBlob(&MFSampleExtension_Encryption_SampleID, &sample.marker)?;
                if !sample.map.is_empty() {
                    let map: Vec<u8> = sample.map.iter().flat_map(|n| n.to_le_bytes()).collect();
                    made.SetBlob(&MFSampleExtension_Encryption_SubSample_Mapping, &map)?;
                }
            }
            if let Some(token) = token {
                made.SetUnknown(&MFSampleExtension_Token, token)?;
            }
            Ok(made)
        }
    }

    fn start(&self, at: *const PROPVARIANT) -> Result<()> {
        let (_, stream) = self.ends()?;
        let time = time_of(at);
        let (was_known, is_seek) = {
            let mut state = lock(&self.state);
            let is_seek = state.has_begun && time.is_some();
            if let Some(time) = time {
                let after = self.starts.partition_point(|start| *start <= time);
                state.piece = after.saturating_sub(1);
                state.sample = 0;
                state.moved_to = Some(time);
                state.wanted.clear();
                state.has_ended = false;
            }
            state.has_begun = true;
            state.is_running = true;
            (std::mem::replace(&mut state.is_known, true), is_seek)
        };
        let news = if was_known {
            MEUpdatedStream
        } else {
            MENewStream
        };
        // SAFETY: the queue is alive, and holds on to the stream.
        unsafe {
            self.source_events
                .QueueEventParamUnk(news.0 as u32, &GUID::zeroed(), S_OK, &stream)
        }?;
        let (of_stream, of_source) = if is_seek {
            (MEStreamSeeked, MESourceSeeked)
        } else {
            (MEStreamStarted, MESourceStarted)
        };
        tell(&self.stream_events, of_stream, at)?;
        tell(&self.source_events, of_source, at)?;
        self.serve();
        Ok(())
    }

    fn stop(&self) -> Result<()> {
        {
            let mut state = lock(&self.state);
            state.is_running = false;
            state.has_begun = false;
            state.wanted.clear();
        }
        tell(&self.source_events, MESourceStopped, std::ptr::null())?;
        tell(&self.stream_events, MEStreamStopped, std::ptr::null())
    }

    fn pause(&self) -> Result<()> {
        lock(&self.state).is_running = false;
        tell(&self.source_events, MESourcePaused, std::ptr::null())?;
        tell(&self.stream_events, MEStreamPaused, std::ptr::null())
    }

    fn describe(&self) -> Result<IMFPresentationDescriptor> {
        // SAFETY: the objects are alive.
        unsafe {
            let about = MFCreatePresentationDescriptor(Some(&[Some(self.about.clone())]))?;
            about.SelectStream(0)?;
            // Without it, the engine does not let the song be moved.
            about.SetUINT64(&MF_PD_DURATION, self.duration)?;
            Ok(about)
        }
    }

    /// What decrypts the song, for the engine to put in its protected process.
    fn authority(&self, stream: u32, iid: *const GUID) -> Result<IUnknown> {
        let mut trust = lock(&self.trust);
        if let Some((_, authority)) = &*trust {
            return Ok(authority.clone());
        }
        // SAFETY: the module is alive, and writes an object that is owned here.
        let (input, authority) = unsafe {
            let mut input = std::ptr::null_mut();
            let create = Interface::vtable(&self.module).CreateTrustedInput;
            create(self.module.as_raw(), std::ptr::null(), 0, &mut input).ok()?;
            let input = IMFTrustedInput::from_raw(input);
            let authority = input.GetInputTrustAuthority(stream, iid)?;
            (input, authority)
        };
        *trust = Some((input, authority.clone()));
        Ok(authority)
    }
}

fn tell(
    events: &IMFMediaEventQueue,
    event: MF_EVENT_TYPE,
    value: *const PROPVARIANT,
) -> Result<()> {
    // SAFETY: the queue is alive, and `value` is null or came from Windows during this call.
    unsafe { events.QueueEventParamVar(event.0 as u32, &GUID::zeroed(), S_OK, value) }
}

/// The time to start at; `None` to go on from where it is.
fn time_of(value: *const PROPVARIANT) -> Option<i64> {
    const TIME: u16 = 20;
    if value.is_null() {
        return None;
    }
    let bytes = value.cast::<u8>();
    // SAFETY: a `PROPVARIANT` starts with its kind, and has its value 8 bytes in.
    unsafe { (*bytes.cast::<u16>() == TIME).then(|| *bytes.add(8).cast::<i64>()) }
}

macro_rules! events {
    ($type:ty, $track:tt, $queue:ident) => {
        impl IMFMediaEventGenerator_Impl for $type {
            fn GetEvent(
                &self,
                flags: MEDIA_EVENT_GENERATOR_GET_EVENT_FLAGS,
            ) -> Result<IMFMediaEvent> {
                // SAFETY: the queue is alive, as in the functions below.
                unsafe { self.$track.$queue.GetEvent(flags.0) }
            }

            fn BeginGetEvent(
                &self,
                callback: Option<&IMFAsyncCallback>,
                state: Option<&IUnknown>,
            ) -> Result<()> {
                // SAFETY: Windows gave the callback and its state.
                unsafe { self.$track.$queue.BeginGetEvent(callback, state) }
            }

            fn EndGetEvent(&self, result: Option<&IMFAsyncResult>) -> Result<IMFMediaEvent> {
                // SAFETY: Windows gave the result.
                unsafe { self.$track.$queue.EndGetEvent(result) }
            }

            fn QueueEvent(
                &self,
                event: u32,
                kind: *const GUID,
                status: HRESULT,
                value: *const PROPVARIANT,
            ) -> Result<()> {
                // SAFETY: Windows gave the pointers, valid during the call.
                unsafe {
                    self.$track
                        .$queue
                        .QueueEventParamVar(event, kind, status, value)
                }
            }
        }
    };
}

#[implement(IMFMediaStream)]
struct Stream(Arc<Track>);

events!(Stream_Impl, 0, stream_events);

impl IMFMediaStream_Impl for Stream_Impl {
    fn GetMediaSource(&self) -> Result<IMFMediaSource> {
        Ok(self.0.ends()?.0)
    }

    fn GetStreamDescriptor(&self) -> Result<IMFStreamDescriptor> {
        Ok(self.0.about.clone())
    }

    fn RequestSample(&self, token: Option<&IUnknown>) -> Result<()> {
        self.0.ends()?;
        lock(&self.0.state).wanted.push_back(token.cloned());
        self.0.serve();
        Ok(())
    }
}

/// The source itself. It is laid out by hand as `implement` would do it, but for one thing: it does
/// not say that it can be used on any thread. Windows hands one that says so to its protected
/// process in a way that fails.
#[repr(C)]
struct Source {
    media: &'static IMFMediaSource_Vtbl,
    trusted: &'static IMFTrustedInput_Vtbl,
    services: &'static IMFGetService_Vtbl,
    rates: &'static IMFRateSupport_Vtbl,
    rate: &'static IMFRateControl_Vtbl,
    track: Arc<Track>,
    count: AtomicU32,
}

impl Source {
    // Each table is told how many pointers it is into the object.
    const MEDIA: IMFMediaSource_Vtbl = IMFMediaSource_Vtbl::new::<Self, 0>();
    const TRUSTED: IMFTrustedInput_Vtbl = IMFTrustedInput_Vtbl::new::<Self, -1>();
    const SERVICES: IMFGetService_Vtbl = IMFGetService_Vtbl::new::<Self, -2>();
    const RATES: IMFRateSupport_Vtbl = IMFRateSupport_Vtbl::new::<Self, -3>();
    const RATE: IMFRateControl_Vtbl = IMFRateControl_Vtbl::new::<Self, -4>();

    fn make(track: Arc<Track>) -> IMFMediaSource {
        let source = Box::new(Self {
            media: &Self::MEDIA,
            trusted: &Self::TRUSTED,
            services: &Self::SERVICES,
            rates: &Self::RATES,
            rate: &Self::RATE,
            track,
            count: AtomicU32::new(1),
        });
        // SAFETY: the object starts with the table of this interface, and has the one reference that
        // is given away here.
        unsafe { IMFMediaSource::from_raw(Box::into_raw(source).cast()) }
    }
}

impl IUnknownImpl for Source {
    type Impl = Self;

    fn get_impl(&self) -> &Self {
        self
    }

    fn get_impl_mut(&mut self) -> &mut Self {
        self
    }

    fn into_inner(self) -> Self {
        self
    }

    unsafe fn QueryInterface(&self, iid: *const GUID, out: *mut *mut c_void) -> HRESULT {
        if iid.is_null() || out.is_null() {
            return E_POINTER;
        }
        // SAFETY: the caller gave a valid id.
        let iid = unsafe { &*iid };
        let place: *const c_void = if *iid == IUnknown::IID || IMFMediaSource_Vtbl::matches(iid) {
            (&raw const self.media).cast()
        } else if IMFTrustedInput_Vtbl::matches(iid) {
            (&raw const self.trusted).cast()
        } else if IMFGetService_Vtbl::matches(iid) {
            (&raw const self.services).cast()
        } else if IMFRateSupport_Vtbl::matches(iid) {
            (&raw const self.rates).cast()
        } else if IMFRateControl_Vtbl::matches(iid) {
            (&raw const self.rate).cast()
        } else {
            std::ptr::null()
        };
        // SAFETY: the caller gave a place for a pointer.
        unsafe { *out = place.cast_mut() };
        if place.is_null() {
            return E_NOINTERFACE;
        }
        self.AddRef();
        S_OK
    }

    fn AddRef(&self) -> u32 {
        self.count.fetch_add(1, Ordering::Relaxed) + 1
    }

    unsafe fn Release(this: *mut Self) -> u32 {
        // SAFETY: the caller has a reference, so the object is there.
        let left = unsafe { &(*this).count }.fetch_sub(1, Ordering::Release) - 1;
        if left == 0 {
            fence(Ordering::Acquire);
            // SAFETY: that was the last reference to what `make` put in a box.
            drop(unsafe { Box::from_raw(this) });
        }
        left
    }

    fn is_reference_count_one(&self) -> bool {
        self.count.load(Ordering::Acquire) == 1
    }

    unsafe fn GetTrustLevel(&self, _: *mut i32) -> HRESULT {
        E_NOTIMPL
    }

    unsafe fn from_inner_ref(inner: &Self) -> &Self {
        inner
    }

    fn to_object(&self) -> ComObject<Self> {
        self.AddRef();
        // SAFETY: the object is in a box, and the reference was just counted.
        unsafe { ComObject::from_raw(std::ptr::NonNull::from(self)) }
    }

    const INNER_OFFSET_IN_POINTERS: usize = 0;
}

impl ComObjectInner for Source {
    type Outer = Self;

    fn into_object(self) -> ComObject<Self> {
        // SAFETY: the box is given away with the reference it was made with.
        unsafe { ComObject::from_raw(std::ptr::NonNull::from(Box::leak(Box::new(self)))) }
    }
}

events!(Source, track, source_events);

impl IMFMediaSource_Impl for Source {
    fn GetCharacteristics(&self) -> Result<u32> {
        Ok(MFMEDIASOURCE_CAN_SEEK.0 as u32)
    }

    fn CreatePresentationDescriptor(&self) -> Result<IMFPresentationDescriptor> {
        self.track.describe()
    }

    fn Start(
        &self,
        _: Option<&IMFPresentationDescriptor>,
        _: *const GUID,
        at: *const PROPVARIANT,
    ) -> Result<()> {
        self.track.start(at)
    }

    fn Stop(&self) -> Result<()> {
        self.track.stop()
    }

    fn Pause(&self) -> Result<()> {
        self.track.pause()
    }

    fn Shutdown(&self) -> Result<()> {
        self.track.close();
        Ok(())
    }
}

impl IMFTrustedInput_Impl for Source {
    fn GetInputTrustAuthority(&self, stream: u32, iid: *const GUID) -> Result<IUnknown> {
        self.track.authority(stream, iid)
    }
}

impl IMFGetService_Impl for Source {
    fn GetService(
        &self,
        service: *const GUID,
        iid: *const GUID,
        out: *mut *mut c_void,
    ) -> Result<()> {
        // SAFETY: Windows gave the pointers, valid during the call.
        unsafe {
            if *service != MF_RATE_CONTROL_SERVICE {
                return Err(MF_E_UNSUPPORTED_SERVICE.into());
            }
            self.QueryInterface(iid, out).ok()
        }
    }
}

impl IMFRateSupport_Impl for Source {
    fn GetSlowestRate(&self, direction: MFRATE_DIRECTION, _: BOOL) -> Result<f32> {
        if direction == MFRATE_REVERSE {
            Err(MF_E_REVERSE_UNSUPPORTED.into())
        } else {
            Ok(0.0)
        }
    }

    fn GetFastestRate(&self, direction: MFRATE_DIRECTION, _: BOOL) -> Result<f32> {
        if direction == MFRATE_REVERSE {
            Err(MF_E_REVERSE_UNSUPPORTED.into())
        } else {
            Ok(FASTEST)
        }
    }

    fn IsRateSupported(&self, skips: BOOL, rate: f32, nearest: *mut f32) -> Result<()> {
        if skips.as_bool() {
            return Err(MF_E_THINNING_UNSUPPORTED.into());
        }
        if !(0.0..=FASTEST).contains(&rate) {
            return Err(MF_E_UNSUPPORTED_RATE.into());
        }
        if !nearest.is_null() {
            // SAFETY: Windows gave a place for a number.
            unsafe { *nearest = rate };
        }
        Ok(())
    }
}

impl IMFRateControl_Impl for Source {
    fn SetRate(&self, _: BOOL, rate: f32) -> Result<()> {
        let rate = PROPVARIANT::from(rate);
        tell(&self.track.source_events, MESourceRateChanged, &rate)
    }

    fn GetRate(&self, skips: *mut BOOL, rate: *mut f32) -> Result<()> {
        // SAFETY: Windows gave places for the answers, the first of which may be missing.
        unsafe {
            if !skips.is_null() {
                *skips = BOOL(0);
            }
            *rate = 1.0;
        }
        Ok(())
    }
}
