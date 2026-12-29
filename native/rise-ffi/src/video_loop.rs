//! A short silent video, played round and round as a picture (motion album art).
//!
//! The system's full media player costs about three times the memory for this: it brings a
//! graphics device and a pool of decoder threads. Here one caller asks for one frame at a time.
//! Windows has a decoder of its own; elsewhere it is libmpv, from where `mpv.useLibrary` says.

use std::sync::Mutex;

use crate::abi::{
    bytes_arg, bytes_mut_arg, guard, handle_arg, lock, write_out, FfiError, FfiResult, RiseStatus,
};

/// An open looping video. Opaque to callers.
#[derive(Debug)]
pub struct RiseVideoLoop {
    decoder: Mutex<decoder::Decoder>,
}

/// Opens the video file in `data` (an MP4), which is copied. Writes the size its frames are given in,
/// which is half a large video's own, and the handle, to be released with `rise_video_loop_close`.
/// Blocks while the file is examined.
///
/// # Safety
/// `data` must be valid for `len` bytes; the out-parameters writable.
#[no_mangle]
pub unsafe extern "C" fn rise_video_loop_open(
    data: *const u8,
    len: usize,
    out_width: *mut u32,
    out_height: *mut u32,
    out: *mut *mut RiseVideoLoop,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let decoder = decoder::Decoder::open(unsafe { bytes_arg(data, len, "data") }?)?;
        let (width, height) = decoder.size();
        let video = Box::new(RiseVideoLoop {
            decoder: Mutex::new(decoder),
        });
        // SAFETY: caller contract. The handle goes last, so a failure before it leaks nothing.
        unsafe {
            write_out(out_width, width, "out_width")?;
            write_out(out_height, height, "out_height")?;
            write_out(out, Box::into_raw(video), "out")
        }
    })
}

/// Closes a looping video. Null is ignored.
///
/// # Safety
/// `video` must be null or a handle from `rise_video_loop_open` that no other call is using and
/// that is not used again.
#[no_mangle]
pub unsafe extern "C" fn rise_video_loop_close(video: *mut RiseVideoLoop) {
    if !video.is_null() {
        // SAFETY: the caller hands back ownership of a pointer from Box::into_raw.
        drop(unsafe { Box::from_raw(video) });
    }
}

/// Decodes the next frame into `pixels` as tightly packed opaque BGRA, and writes when it is due,
/// in milliseconds from the start of the video. After the last frame comes the first again.
///
/// # Safety
/// `video` must be a live handle; `pixels` valid for `len` bytes; `out_time_ms` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_video_loop_next(
    video: *const RiseVideoLoop,
    pixels: *mut u8,
    len: usize,
    out_time_ms: *mut i64,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (video, pixels) = unsafe {
            (
                handle_arg(video, "video")?,
                bytes_mut_arg(pixels, len, "pixels")?,
            )
        };
        let time_ms = lock(&video.decoder).next(pixels)?;
        // SAFETY: caller contract.
        unsafe { write_out(out_time_ms, time_ms, "out_time_ms") }
    })
}

/// The libmpv that plays everything else. It takes more memory than a decoder alone would.
#[cfg(not(windows))]
mod decoder {
    use rise_mpv::{MpvError, VideoLoop};

    use super::{FfiError, FfiResult, RiseStatus};

    #[allow(clippy::needless_pass_by_value)] // It is what `map_err` gives.
    fn failed(error: MpvError) -> FfiError {
        FfiError::new(
            RiseStatus::Unsupported,
            format!("this video cannot be decoded: {error}"),
        )
    }

    #[derive(Debug)]
    pub(super) struct Decoder(VideoLoop);

    impl Decoder {
        pub(super) fn open(data: &[u8]) -> FfiResult<Self> {
            VideoLoop::open(data).map(Self).map_err(failed)
        }

        pub(super) fn size(&self) -> (u32, u32) {
            self.0.size()
        }

        pub(super) fn next(&mut self, pixels: &mut [u8]) -> FfiResult<i64> {
            let (width, height) = self.size();
            if pixels.len() < width as usize * height as usize * 4 {
                return Err(FfiError::invalid("`pixels` is too small for a frame"));
            }
            self.0.next(pixels).map_err(failed)
        }
    }
}

/// Media Foundation, without a graphics device: the pictures are small enough for the processor.
#[cfg(windows)]
mod decoder {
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

    use super::{FfiError, FfiResult, RiseStatus};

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
    /// Larger videos are given at half their size. Motion art is shown small, or faded.
    const MOST_SHOWN_PIXELS: u32 = 800 * 800;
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
            self.size.0 * self.size.1 > MOST_SHOWN_PIXELS && self.size.0.min(self.size.1) > 1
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

    #[test]
    fn something_that_is_not_a_video_is_refused() {
        let data = b"not a video at all";
        let (mut width, mut height, mut video) = (0, 0, std::ptr::null_mut());
        // SAFETY: live locals.
        let status = unsafe {
            rise_video_loop_open(
                data.as_ptr(),
                data.len(),
                &mut width,
                &mut height,
                &mut video,
            )
        };
        assert_eq!(status, RiseStatus::Unsupported);
        assert!(video.is_null());
    }

    /// Plays a real file past its end when `RISE_TEST_LOOP` names one.
    #[test]
    fn a_video_starts_again_after_its_last_frame() {
        let Some(path) = std::env::var_os("RISE_TEST_LOOP") else {
            return;
        };
        let data = std::fs::read(path).expect("the test video");
        let (mut width, mut height, mut video) = (0, 0, std::ptr::null_mut());
        // SAFETY: live locals, and a handle closed once at the end.
        unsafe {
            let opened = rise_video_loop_open(
                data.as_ptr(),
                data.len(),
                &mut width,
                &mut height,
                &mut video,
            );
            assert_eq!(opened, RiseStatus::Ok);
            let mut pixels = vec![0u8; width as usize * height as usize * 4];
            let (mut last, mut loops, mut frames) = (-1, 0, 0);
            while loops < 2 {
                let mut time = 0;
                let status =
                    rise_video_loop_next(video, pixels.as_mut_ptr(), pixels.len(), &mut time);
                assert_eq!(status, RiseStatus::Ok);
                if time < last {
                    loops += 1;
                }
                last = time;
                frames += 1;
            }
            println!("{width}x{height}, {frames} frames in two rounds");
            assert!(pixels.chunks_exact(4).all(|p| p[3] == 255));
            assert_eq!(
                rise_video_loop_next(video, pixels.as_mut_ptr(), 16, &mut last),
                RiseStatus::InvalidArgument
            );
            if let Some(out) = std::env::var_os("RISE_TEST_LOOP_OUT") {
                std::fs::write(out, &pixels).expect("the test picture");
            }
            rise_video_loop_close(video);
        }
    }
}
