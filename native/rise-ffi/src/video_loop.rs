//! A short silent video, played round and round as a picture (motion album art). It plays by itself,
//! and says when there is a picture to take.
//!
//! A full media player costs about three times the memory for this: it brings a graphics device and
//! a pool of decoder threads. So Windows' own small decoder is used where it can, and libmpv for all
//! else, from where `mpv.useLibrary` says.

use std::ffi::{c_char, c_void, CString};
use std::sync::{Arc, Condvar, Mutex, PoisonError};
use std::time::{Duration, Instant};

use rise_core::playback::pace::Pace;
use rise_mpv::{MpvError, VideoLoop};

use crate::abi::{
    bytes_arg, bytes_mut_arg, guard, handle_arg, lock, str_arg, write_out, FfiError, FfiResult,
    RiseStatus,
};

/// Larger videos are given at half their size by Windows' decoder. Motion art is shown small, or
/// faded. What is still larger is for the graphics card or libmpv to make smaller.
#[cfg(windows)]
const MOST_OWN_PIXELS: u32 = 800 * 800;
/// Of the thread that plays, which holds little.
const STACK: usize = 512 * 1024;

/// Told on the thread that plays when there is a picture to take, with null, and otherwise why the
/// video plays no more. `why` is valid during the call, which must not wait for the video.
pub type RiseVideoLoopHappened = extern "C" fn(context: *mut c_void, why: *const c_char);

/// An open looping video. Opaque to callers.
#[derive(Debug)]
pub struct RiseVideoLoop(Arc<Shared>);

#[derive(Debug)]
struct Shared {
    state: Mutex<State>,
    changed: Condvar,
    /// None once it is closed.
    listener: Mutex<Option<Listener>>,
}

#[derive(Debug, Default)]
struct State {
    is_playing: bool,
    is_over: bool,
    /// The picture that nobody has taken yet. There is no new one until somebody does.
    picture: Option<Vec<u8>>,
    /// Room for the next, once that was taken.
    room: Vec<u8>,
}

#[derive(Debug)]
struct Listener {
    call: RiseVideoLoopHappened,
    context: *mut c_void,
}

// SAFETY: the context is only handed back to the caller, who agreed to be called on any thread.
unsafe impl Send for Listener {}

/// Opens a video: the file in `data` (an MP4), which is copied, or if that is empty the one at
/// `address`, which is fetched again for each round. Writes the size of its pictures, of which the
/// longer side is at most `most` where libmpv plays it, and the handle, to be released with
/// `rise_video_loop_close`. It is held until `rise_video_loop_play`. Blocks while it is examined.
///
/// # Safety
/// `data` must be valid for `len` bytes, and `address` a valid string argument. `happened` must be
/// callable from any thread with `context` until the video is closed. The out-parameters must be
/// writable.
#[no_mangle]
#[allow(clippy::too_many_arguments)]
pub unsafe extern "C" fn rise_video_loop_open(
    data: *const u8,
    len: usize,
    address: *const c_char,
    most: u32,
    happened: RiseVideoLoopHappened,
    context: *mut c_void,
    out_width: *mut u32,
    out_height: *mut u32,
    out: *mut *mut RiseVideoLoop,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (data, address) =
            unsafe { (bytes_arg(data, len, "data")?, str_arg(address, "address")?) };
        let decoder = Decoder::open(data, address, most)?;
        let (width, height) = decoder.size();
        let shared = Arc::new(Shared {
            state: Mutex::new(State {
                room: vec![0; width as usize * height as usize * 4],
                ..State::default()
            }),
            changed: Condvar::new(),
            listener: Mutex::new(Some(Listener {
                call: happened,
                context,
            })),
        });
        // SAFETY: caller contract. The handle goes last, so a failure before it leaks nothing.
        unsafe {
            write_out(out_width, width, "out_width")?;
            write_out(out_height, height, "out_height")?;
        }
        let playing = Arc::clone(&shared);
        std::thread::Builder::new()
            .name("Cover video".to_owned())
            .stack_size(STACK)
            .spawn(move || playing.play(decoder))
            .map_err(|error| FfiError::new(RiseStatus::Io, error.to_string()))?;
        let video = Box::into_raw(Box::new(RiseVideoLoop(shared)));
        // SAFETY: caller contract.
        unsafe { write_out(out, video, "out") }
    })
}

/// Closes a looping video. It is told nothing more, and lets go of the rest by itself. Null is ignored.
///
/// # Safety
/// `video` must be null or a handle from `rise_video_loop_open` that no other call is using and
/// that is not used again.
#[no_mangle]
pub unsafe extern "C" fn rise_video_loop_close(video: *mut RiseVideoLoop) {
    if !video.is_null() {
        // SAFETY: the caller hands back ownership of a pointer from Box::into_raw.
        let video = unsafe { Box::from_raw(video) };
        lock(&video.0.listener).take();
        video.0.change(|state| state.is_over = true);
    }
}

/// Plays the video, or holds the picture it is at.
///
/// # Safety
/// `video` must be a live handle.
#[no_mangle]
pub unsafe extern "C" fn rise_video_loop_play(
    video: *const RiseVideoLoop,
    is_playing: bool,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let video = unsafe { handle_arg(video, "video") }?;
        video.0.change(|state| state.is_playing = is_playing);
        Ok(())
    })
}

/// Copies the picture to show now into `pixels`, as tightly packed opaque BGRA. Writes false when
/// there is none that was not taken before.
///
/// # Safety
/// `video` must be a live handle; `pixels` valid for `len` bytes; `out_new` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_video_loop_take(
    video: *const RiseVideoLoop,
    pixels: *mut u8,
    len: usize,
    out_new: *mut bool,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (video, pixels) = unsafe {
            (
                handle_arg(video, "video")?,
                bytes_mut_arg(pixels, len, "pixels")?,
            )
        };
        let is_new = video.0.take(pixels)?;
        // SAFETY: caller contract.
        unsafe { write_out(out_new, is_new, "out_new") }
    })
}

impl Shared {
    fn change(&self, how: impl FnOnce(&mut State)) {
        how(&mut lock(&self.state));
        self.changed.notify_all();
    }

    fn take(&self, pixels: &mut [u8]) -> FfiResult<bool> {
        let mut state = lock(&self.state);
        let Some(picture) = &state.picture else {
            return Ok(false);
        };
        let room = pixels
            .get_mut(..picture.len())
            .ok_or_else(|| FfiError::invalid("`pixels` is too small for a picture"))?;
        room.copy_from_slice(picture);
        state.room = state.picture.take().unwrap_or_default();
        self.changed.notify_all();
        Ok(true)
    }

    fn tell(&self, why: Option<&str>) {
        // Kept while it is told, so that nothing is told once the video is closed.
        if let Some(listener) = &*lock(&self.listener) {
            let why = why.map(|why| CString::new(why.replace('\0', " ")).unwrap_or_default());
            let text = why.as_ref().map_or(std::ptr::null(), |why| why.as_ptr());
            (listener.call)(listener.context, text);
        }
    }

    fn play(&self, mut decoder: Decoder) {
        rise_system::priority::give_way();
        if let Err(error) = self.play_until_over(&mut decoder) {
            self.tell(Some(error.message()));
        }
    }

    fn play_until_over(&self, decoder: &mut Decoder) -> FfiResult<()> {
        let since = Instant::now();
        let now = || since.elapsed().as_millis() as i64;
        let mut pace = Pace::default();
        while let Some(mut room) = self.room(&mut pace) {
            let due = decoder.next(&mut room)?;
            if self.is_over_after(pace.wait_for(due, now())) {
                break;
            }
            lock(&self.state).picture = Some(room);
            self.tell(None);
        }
        Ok(())
    }

    /// Waits until there is a use for another picture, and gives the room for it. None when the video
    /// is closed.
    fn room(&self, pace: &mut Pace) -> Option<Vec<u8>> {
        let mut state = lock(&self.state);
        while !state.is_over && (state.picture.is_some() || !state.is_playing) {
            if !state.is_playing {
                pace.hold();
            }
            state = self
                .changed
                .wait(state)
                .unwrap_or_else(PoisonError::into_inner);
        }
        (!state.is_over).then(|| std::mem::take(&mut state.room))
    }

    fn is_over_after(&self, milliseconds: i64) -> bool {
        let wait = Duration::from_millis(milliseconds.unsigned_abs());
        let waited = self
            .changed
            .wait_timeout_while(lock(&self.state), wait, |state| !state.is_over);
        waited.unwrap_or_else(PoisonError::into_inner).0.is_over
    }
}

enum Decoder {
    #[cfg(windows)]
    Own(own::Decoder),
    Mpv(VideoLoop),
}

#[allow(clippy::needless_pass_by_value)] // It is what `map_err` gives.
fn failed(error: MpvError) -> FfiError {
    FfiError::new(
        RiseStatus::Unsupported,
        format!("this video cannot be decoded: {error}"),
    )
}

impl Decoder {
    fn open(data: &[u8], address: &str, most: u32) -> FfiResult<Self> {
        if data.is_empty() {
            let video = VideoLoop::open_address(address, most);
            return video.map(Self::Mpv).map_err(failed);
        }
        #[cfg(windows)]
        if let Ok(own) = own::Decoder::open(data) {
            let (width, height) = own.size();
            if width * height <= MOST_OWN_PIXELS {
                return Ok(Self::Own(own));
            }
        }
        VideoLoop::open(data, most).map(Self::Mpv).map_err(failed)
    }

    fn size(&self) -> (u32, u32) {
        match self {
            #[cfg(windows)]
            Self::Own(own) => own.size(),
            Self::Mpv(video) => video.size(),
        }
    }

    /// Draws the next picture, and gives when it is due, in milliseconds from the start. After the last
    /// one comes the first again.
    fn next(&mut self, pixels: &mut [u8]) -> FfiResult<i64> {
        match self {
            #[cfg(windows)]
            Self::Own(own) => own.next(pixels),
            Self::Mpv(video) => video.next(pixels).map_err(failed),
        }
    }
}

/// Media Foundation, without a graphics device: the pictures are small enough for the processor.
#[cfg(windows)]
mod own {
    use rise_core::imaging::{nv12_to_bgra, Nv12Frame, YuvColours};
    use windows::core::{GUID, PROPVARIANT};
    use windows::Win32::Media::MediaFoundation::{
        IMFMediaType, IMFSample, IMFSourceReader, MFCreateAttributes, MFCreateMFByteStreamOnStream,
        MFCreateMediaType, MFCreateSourceReaderFromByteStream, MFMediaType_Video,
        MFNominalRange_0_255, MFShutdown, MFStartup, MFVideoArea, MFVideoFormat_NV12,
        MFVideoTransferMatrix_BT601, MFVideoTransferMatrix_BT709, MFSTARTUP_LITE, MF_LOW_LATENCY,
        MF_MT_DEFAULT_STRIDE, MF_MT_FRAME_SIZE, MF_MT_MAJOR_TYPE, MF_MT_MINIMUM_DISPLAY_APERTURE,
        MF_MT_SUBTYPE, MF_MT_VIDEO_NOMINAL_RANGE, MF_MT_YUV_MATRIX,
        MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED, MF_SOURCE_READERF_ENDOFSTREAM,
        MF_SOURCE_READER_ALL_STREAMS, MF_SOURCE_READER_FIRST_VIDEO_STREAM, MF_VERSION,
    };
    use windows::Win32::System::Com::{CoInitializeEx, CoUninitialize, COINIT_MULTITHREADED};
    use windows::Win32::UI::Shell::SHCreateMemStream;

    use super::{FfiError, FfiResult, RiseStatus, MOST_OWN_PIXELS};

    #[allow(clippy::cast_sign_loss)] // The API's own constants for its unsigned parameter.
    const VIDEO: u32 = MF_SOURCE_READER_FIRST_VIDEO_STREAM.0 as u32;
    #[allow(clippy::cast_sign_loss)]
    const EVERY_STREAM: u32 = MF_SOURCE_READER_ALL_STREAMS.0 as u32;
    #[allow(clippy::cast_sign_loss)]
    const END: u32 = MF_SOURCE_READERF_ENDOFSTREAM.0 as u32;
    #[allow(clippy::cast_sign_loss)]
    const TYPE_CHANGED: u32 = MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED.0 as u32;

    /// More pixels than any motion artwork; a file that claims more is not one.
    const MOST_PIXELS: u32 = 4096 * 4096;
    /// Reads without a frame in a row before a file is given up on. A decoder needs a few to start.
    const MOST_EMPTY_READS: u32 = 256;

    impl From<windows::core::Error> for FfiError {
        fn from(error: windows::core::Error) -> Self {
            Self::new(
                RiseStatus::Unsupported,
                format!("this video cannot be decoded: {error}"),
            )
        }
    }

    /// Keeps COM and Media Foundation started for as long as a decoder lives. Dropped last.
    #[derive(Debug)]
    struct Platform;

    impl Platform {
        fn start() -> FfiResult<Self> {
            // SAFETY: plain calls; `MFStartup` is matched by `MFShutdown` in `Drop`.
            unsafe { MFStartup(MF_VERSION, MFSTARTUP_LITE) }?;
            Ok(Self)
        }
    }

    impl Drop for Platform {
        fn drop(&mut self) {
            // SAFETY: matches the start. Nothing can be done about a failure here.
            let _ = unsafe { MFShutdown() };
        }
    }

    /// Makes sure this thread may use COM for the length of a call, whoever's thread it is.
    struct ComCall(bool);

    impl ComCall {
        fn enter() -> Self {
            // SAFETY: a plain call. A thread that is set up differently already has COM.
            Self(unsafe { CoInitializeEx(None, COINIT_MULTITHREADED) }.is_ok())
        }
    }

    impl Drop for ComCall {
        fn drop(&mut self) {
            if self.0 {
                // SAFETY: matches the successful initialisation in `enter`.
                unsafe { CoUninitialize() };
            }
        }
    }

    /// How the decoder lays out its frames, and which part of them is the picture.
    #[derive(Debug, Clone, Copy)]
    struct Layout {
        stride: usize,
        coded_height: usize,
        left: usize,
        top: usize,
        width: u32,
        height: u32,
        colours: YuvColours,
    }

    #[derive(Debug)]
    pub(super) struct Decoder {
        reader: IMFSourceReader,
        layout: Layout,
        /// Of the video; what is given may be half of it.
        size: (u32, u32),
        _platform: Platform,
    }

    // SAFETY: the source reader is free-threaded, and the mutex around the decoder lets one thread
    // use it at a time.
    unsafe impl Send for Decoder {}

    impl Decoder {
        pub(super) fn open(data: &[u8]) -> FfiResult<Self> {
            let _com = ComCall::enter();
            let platform = Platform::start()?;
            // SAFETY: every pointer passed is a live local or the borrowed data, which is copied.
            let (reader, layout) = unsafe {
                let stream = SHCreateMemStream(Some(data))
                    .ok_or_else(|| FfiError::new(RiseStatus::Io, "no memory for the video"))?;
                let bytes = MFCreateMFByteStreamOnStream(&stream)?;
                let mut attributes = None;
                MFCreateAttributes(&mut attributes, 1)?;
                // Fewer frames are held back, which also halves the decoder's threads.
                if let Some(attributes) = &attributes {
                    attributes.SetUINT32(&MF_LOW_LATENCY, 1)?;
                }
                let reader = MFCreateSourceReaderFromByteStream(&bytes, attributes.as_ref())?;
                reader.SetStreamSelection(EVERY_STREAM, false)?;
                reader.SetStreamSelection(VIDEO, true)?;
                let wanted = MFCreateMediaType()?;
                wanted.SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Video)?;
                wanted.SetGUID(&MF_MT_SUBTYPE, &MFVideoFormat_NV12)?;
                reader.SetCurrentMediaType(VIDEO, None, &wanted)?;
                let layout = Layout::read(&reader.GetCurrentMediaType(VIDEO)?)?;
                (reader, layout)
            };
            Ok(Self {
                reader,
                layout,
                size: (layout.width, layout.height),
                _platform: platform,
            })
        }

        pub(super) fn size(&self) -> (u32, u32) {
            let (width, height) = self.size;
            if self.is_halved() {
                (width / 2, height / 2)
            } else {
                (width, height)
            }
        }

        fn is_halved(&self) -> bool {
            self.size.0 * self.size.1 > MOST_OWN_PIXELS && self.size.0.min(self.size.1) > 1
        }

        pub(super) fn next(&mut self, pixels: &mut [u8]) -> FfiResult<i64> {
            let _com = ComCall::enter();
            let mut has_restarted = false;
            for _ in 0..MOST_EMPTY_READS {
                let (mut flags, mut time, mut sample) = (0, 0, None);
                // SAFETY: the out-parameters are live locals.
                unsafe {
                    self.reader.ReadSample(
                        VIDEO,
                        0,
                        None,
                        Some(&mut flags),
                        Some(&mut time),
                        Some(&mut sample),
                    )
                }?;
                if flags & TYPE_CHANGED != 0 {
                    // SAFETY: a plain call.
                    self.layout =
                        Layout::read(&unsafe { self.reader.GetCurrentMediaType(VIDEO) }?)?;
                    if (self.layout.width, self.layout.height) != self.size {
                        return Err(FfiError::new(
                            RiseStatus::Unsupported,
                            "the video changes size part way",
                        ));
                    }
                }
                if let Some(sample) = sample {
                    self.draw(&sample, pixels)?;
                    return Ok(time / 10_000);
                }
                if flags & END != 0 {
                    if has_restarted {
                        break;
                    }
                    has_restarted = true;
                    // SAFETY: the position lives for the length of the call.
                    unsafe {
                        self.reader
                            .SetCurrentPosition(&GUID::zeroed(), &PROPVARIANT::from(0i64))
                    }?;
                }
            }
            Err(FfiError::new(
                RiseStatus::Unsupported,
                "the video has no frames",
            ))
        }

        fn draw(&self, sample: &IMFSample, pixels: &mut [u8]) -> FfiResult<()> {
            let l = &self.layout;
            // SAFETY: the buffer stays locked, and so its memory valid, until the matching unlock.
            unsafe {
                let buffer = sample.ConvertToContiguousBuffer()?;
                let (mut data, mut len) = (std::ptr::null_mut(), 0);
                buffer.Lock(&mut data, None, Some(&mut len))?;
                let frame = Nv12Frame {
                    data: std::slice::from_raw_parts(data, len as usize),
                    stride: l.stride,
                    coded_height: l.coded_height,
                    left: l.left,
                    top: l.top,
                };
                let is_drawn = nv12_to_bgra(
                    &frame,
                    l.width as usize,
                    l.height as usize,
                    l.colours,
                    self.is_halved(),
                    pixels,
                );
                buffer.Unlock()?;
                if is_drawn {
                    Ok(())
                } else {
                    Err(FfiError::invalid("`pixels` is too small for a frame"))
                }
            }
        }
    }

    impl Layout {
        fn read(kind: &IMFMediaType) -> FfiResult<Self> {
            // SAFETY: plain attribute reads; the aperture is copied into a local of its own size.
            let (size, stride, aperture, matrix, range) = unsafe {
                let mut aperture = MFVideoArea::default();
                #[allow(clippy::cast_possible_truncation)] // 16 bytes.
                let mut bytes = [0u8; std::mem::size_of::<MFVideoArea>()];
                let has_aperture = kind
                    .GetBlob(&MF_MT_MINIMUM_DISPLAY_APERTURE, &mut bytes, None)
                    .is_ok();
                if has_aperture {
                    aperture = std::ptr::read_unaligned(bytes.as_ptr().cast());
                }
                (
                    kind.GetUINT64(&MF_MT_FRAME_SIZE)?,
                    kind.GetUINT32(&MF_MT_DEFAULT_STRIDE).ok(),
                    has_aperture.then_some(aperture),
                    kind.GetUINT32(&MF_MT_YUV_MATRIX).ok(),
                    kind.GetUINT32(&MF_MT_VIDEO_NOMINAL_RANGE).ok(),
                )
            };
            let bad = || FfiError::new(RiseStatus::Unsupported, "the video's size makes no sense");
            let coded_width = u32::try_from(size >> 32).map_err(|_| bad())?;
            let coded_height = u32::try_from(size & u64::from(u32::MAX)).map_err(|_| bad())?;
            let area = match aperture {
                Some(a) => (
                    u32::try_from(a.OffsetX.value).map_err(|_| bad())?,
                    u32::try_from(a.OffsetY.value).map_err(|_| bad())?,
                    u32::try_from(a.Area.cx).map_err(|_| bad())?,
                    u32::try_from(a.Area.cy).map_err(|_| bad())?,
                ),
                None => (0, 0, coded_width, coded_height),
            };
            let (left, top, width, height) = area;
            if width == 0
                || height == 0
                || width.saturating_mul(height) > MOST_PIXELS
                || left.saturating_add(width) > coded_width
                || top.saturating_add(height) > coded_height
            {
                return Err(bad());
            }
            let is = |value: Option<u32>, constant: i32| {
                value.is_some_and(|v| i64::from(v) == i64::from(constant))
            };
            // A file that does not say follows the usual rule: standard definition is BT.601.
            let is_bt709 = is(matrix, MFVideoTransferMatrix_BT709.0)
                || (!is(matrix, MFVideoTransferMatrix_BT601.0) && height > 576);
            Ok(Self {
                stride: stride.unwrap_or(coded_width) as usize,
                coded_height: coded_height as usize,
                left: left as usize,
                top: top as usize,
                width,
                height,
                colours: YuvColours {
                    is_bt709,
                    is_full_range: is(range, MFNominalRange_0_255.0),
                },
            })
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::path::Path;
    use std::sync::mpsc::{channel, Receiver, Sender};

    extern "C" fn hear(context: *mut c_void, why: *const c_char) {
        // SAFETY: the tests give one of these, which lives until the video is closed; and text that ends.
        unsafe {
            let why = (!why.is_null()).then(|| std::ffi::CStr::from_ptr(why));
            let why = why.map(|why| why.to_string_lossy().into_owned());
            let _ = (*context.cast::<Sender<Option<String>>>()).send(why);
        }
    }

    struct Open {
        video: *mut RiseVideoLoop,
        size: (u32, u32),
        heard: Receiver<Option<String>>,
        _tell: Box<Sender<Option<String>>>,
    }

    impl Drop for Open {
        fn drop(&mut self) {
            // SAFETY: it is closed once.
            unsafe { rise_video_loop_close(self.video) };
        }
    }

    fn open(data: &[u8], address: &str, most: u32) -> Result<Open, RiseStatus> {
        let (tell, heard) = channel();
        let tell = Box::new(tell);
        let address = CString::new(address).expect("text");
        let (mut width, mut height, mut video) = (0, 0, std::ptr::null_mut());
        // SAFETY: live locals, and a context that goes after the video.
        let status = unsafe {
            rise_video_loop_open(
                data.as_ptr(),
                data.len(),
                address.as_ptr(),
                most,
                hear,
                (&raw const *tell).cast_mut().cast(),
                &mut width,
                &mut height,
                &mut video,
            )
        };
        if status != RiseStatus::Ok {
            assert!(video.is_null());
            return Err(status);
        }
        Ok(Open {
            video,
            size: (width, height),
            heard,
            _tell: tell,
        })
    }

    impl Open {
        fn play(&self, is_playing: bool) {
            // SAFETY: a live handle.
            let status = unsafe { rise_video_loop_play(self.video, is_playing) };
            assert_eq!(status, RiseStatus::Ok);
        }

        fn take(&self, pixels: &mut [u8]) -> Result<bool, RiseStatus> {
            let mut is_new = false;
            // SAFETY: a live handle and live locals.
            let status = unsafe {
                rise_video_loop_take(self.video, pixels.as_mut_ptr(), pixels.len(), &mut is_new)
            };
            (status == RiseStatus::Ok).then_some(is_new).ok_or(status)
        }
    }

    const FILM: &[u8] = include_bytes!("../../rise-mpv/tests/five-greys.mp4");
    const SOON: Duration = Duration::from_secs(20);

    /// None where there is no libmpv.
    fn has_mpv() -> bool {
        if cfg!(windows) {
            let system = match std::env::consts::ARCH {
                "aarch64" => "ARM64",
                "x86_64" => "x64",
                _ => "x86",
            };
            let library = Path::new(env!("CARGO_MANIFEST_DIR"))
                .join("../../apps/Rise.Player.App/Native")
                .join(system)
                .join("libmpv-2.dll");
            rise_mpv::use_library(&library);
            return library.is_file();
        }
        VideoLoop::open(FILM, 64).is_ok()
    }

    #[test]
    fn something_that_is_not_a_video_is_refused() {
        let refused = open(b"not a video at all", "", 100).err();
        assert_eq!(refused, Some(RiseStatus::Unsupported));
    }

    #[test]
    fn a_video_plays_when_its_pictures_are_taken() {
        if !has_mpv() {
            return;
        }
        let film = concat!(
            env!("CARGO_MANIFEST_DIR"),
            "/../rise-mpv/tests/five-greys.mp4"
        );
        for (data, address) in [(FILM, ""), (&[][..], film)] {
            let video = open(data, address, 64).expect("a video");
            assert_eq!(video.size, (64, 48));
            let mut pixels = vec![0; 64 * 48 * 4];
            assert_eq!(video.take(&mut pixels), Ok(false));
            video.play(true);
            // Two rounds and a half.
            let mut greys = Vec::new();
            for _ in 0..12 {
                assert_eq!(video.heard.recv_timeout(SOON), Ok(None));
                assert_eq!(video.take(&mut [0; 16]), Err(RiseStatus::InvalidArgument));
                assert_eq!(video.take(&mut pixels), Ok(true));
                greys.push(pixels[0]);
            }
            assert!(greys[..5].windows(2).all(|two| two[0] < two[1]));
            assert_eq!(greys[..5], greys[5..10]);

            // One more may have been on its way. Nobody takes it, so there are no others.
            video.play(false);
            let _ = video.heard.recv_timeout(Duration::from_millis(300));
            let more = video.heard.recv_timeout(Duration::from_millis(300));
            assert!(more.is_err(), "it went on");
        }
    }

    /// Plays a real file past its end when `RISE_TEST_LOOP` names one.
    #[test]
    fn a_video_starts_again_after_its_last_frame() {
        let Some(path) = std::env::var_os("RISE_TEST_LOOP") else {
            return;
        };
        let data = std::fs::read(path).expect("the test video");
        let mut decoder = Decoder::open(&data, "", 1280).unwrap_or_else(|_| panic!("a video"));
        let (width, height) = decoder.size();
        let mut pixels = vec![0u8; width as usize * height as usize * 4];
        let (mut last, mut loops, mut frames) = (-1, 0, 0);
        while loops < 2 {
            let time = decoder
                .next(&mut pixels)
                .unwrap_or_else(|_| panic!("a frame"));
            if time < last {
                loops += 1;
            }
            last = time;
            frames += 1;
        }
        println!("{width}x{height}, {frames} frames in two rounds");
        assert!(pixels.chunks_exact(4).all(|p| p[3] == 255));
        if let Some(out) = std::env::var_os("RISE_TEST_LOOP_OUT") {
            std::fs::write(out, &pixels).expect("the test picture");
        }
    }
}
