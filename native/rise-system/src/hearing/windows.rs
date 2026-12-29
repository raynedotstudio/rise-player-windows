//! Windows gives an app what a process and its children play, without anything else that plays.

use std::ffi::c_void;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::mpsc::{channel, Sender};
use std::sync::{Arc, PoisonError};
use std::thread::JoinHandle;
use std::time::Duration;

use windows::core::{implement, IUnknown, Interface, Result, PROPVARIANT};
use windows::Win32::Foundation::{CloseHandle, HANDLE, WAIT_OBJECT_0};
use windows::Win32::Media::Audio::{
    ActivateAudioInterfaceAsync, IActivateAudioInterfaceAsyncOperation,
    IActivateAudioInterfaceCompletionHandler, IActivateAudioInterfaceCompletionHandler_Impl,
    IAudioCaptureClient, IAudioClient, AUDCLNT_BUFFERFLAGS_SILENT, AUDCLNT_SHAREMODE_SHARED,
    AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM, AUDCLNT_STREAMFLAGS_EVENTCALLBACK,
    AUDCLNT_STREAMFLAGS_LOOPBACK, AUDIOCLIENT_ACTIVATION_PARAMS, AUDIOCLIENT_ACTIVATION_PARAMS_0,
    AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK, AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS,
    PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE, VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK,
    WAVEFORMATEX,
};
use windows::Win32::System::Com::{CoInitializeEx, CoUninitialize, COINIT_MULTITHREADED};
use windows::Win32::System::Threading::{CreateEventW, WaitForSingleObject};

use super::{Memory, SAMPLE_RATE};

/// Asked for anything finer, Windows gives a process's sound as silence.
const WHOLE_SAMPLES: u16 = 1;
const BLOB: u16 = 65;
/// 20 ms, in the 100 ns that Windows counts in.
const BUFFER: i64 = 200_000;
const PATIENCE: Duration = Duration::from_secs(3);

/// A `PROPVARIANT` that has a block of bytes, which the bindings have no safe way to make.
#[repr(C)]
struct Blob {
    kind: u16,
    reserved: [u16; 3],
    length: u32,
    bytes: *const c_void,
    // The struct Windows reads is as large as its largest variant.
    rest: usize,
}

#[implement(IActivateAudioInterfaceCompletionHandler)]
struct Done(Sender<()>);

impl IActivateAudioInterfaceCompletionHandler_Impl for Done_Impl {
    fn ActivateCompleted(&self, _: Option<&IActivateAudioInterfaceAsyncOperation>) -> Result<()> {
        // Nobody waits any more when it took too long.
        let _ = self.0.send(());
        Ok(())
    }
}

#[derive(Debug)]
pub(super) struct Listening {
    is_over: Arc<AtomicBool>,
    thread: Option<JoinHandle<()>>,
}

impl Listening {
    pub fn start(process: u32, memory: Memory) -> Option<Self> {
        let is_over = Arc::new(AtomicBool::new(false));
        let (started, is_started) = channel();
        let is_done = Arc::clone(&is_over);
        let thread = std::thread::Builder::new()
            .name("Rise hearing".into())
            .stack_size(128 * 1024)
            .spawn(move || {
                // SAFETY: undone below, on this thread.
                let _ = unsafe { CoInitializeEx(None, COINIT_MULTITHREADED) };
                match Stream::open(process) {
                    Ok(stream) => {
                        let _ = started.send(true);
                        while !is_done.load(Ordering::Relaxed) {
                            if stream.listen(&memory).is_err() {
                                break;
                            }
                        }
                    }
                    Err(_) => {
                        let _ = started.send(false);
                    }
                }
                // SAFETY: goes with the call above, and everything made since is gone.
                unsafe { CoUninitialize() };
            })
            .ok()?;
        let listening = Self {
            is_over,
            thread: Some(thread),
        };
        is_started
            .recv_timeout(PATIENCE * 2)
            .unwrap_or(false)
            .then_some(listening)
    }
}

impl Drop for Listening {
    fn drop(&mut self) {
        self.is_over.store(true, Ordering::Relaxed);
        if let Some(thread) = self.thread.take() {
            let _ = thread.join();
        }
    }
}

struct Stream {
    client: IAudioClient,
    capture: IAudioCaptureClient,
    ready: HANDLE,
}

impl Stream {
    fn open(process: u32) -> Result<Self> {
        let client = activate(process)?;
        let format = WAVEFORMATEX {
            wFormatTag: WHOLE_SAMPLES,
            nChannels: 2,
            nSamplesPerSec: SAMPLE_RATE,
            nAvgBytesPerSec: SAMPLE_RATE * 4,
            nBlockAlign: 4,
            wBitsPerSample: 16,
            cbSize: 0,
        };
        let flags = AUDCLNT_STREAMFLAGS_LOOPBACK
            | AUDCLNT_STREAMFLAGS_EVENTCALLBACK
            | AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM;
        // SAFETY: the format lives through the call, and the event through the stream.
        unsafe {
            client.Initialize(AUDCLNT_SHAREMODE_SHARED, flags, BUFFER, 0, &format, None)?;
            let capture = client.GetService()?;
            let ready = CreateEventW(None, false, false, None)?;
            let stream = Self {
                client,
                capture,
                ready,
            };
            stream.client.SetEventHandle(ready)?;
            stream.client.Start()?;
            Ok(stream)
        }
    }

    /// Waits for sound, and remembers it.
    fn listen(&self, memory: &Memory) -> Result<()> {
        // SAFETY: the event is this stream's.
        if unsafe { WaitForSingleObject(self.ready, 200) } != WAIT_OBJECT_0 {
            return Ok(());
        }
        loop {
            let mut bytes = std::ptr::null_mut();
            let (mut count, mut flags) = (0, 0);
            // SAFETY: Windows owns the buffer until it is given back below. It has two samples of 2
            // bytes for each of `count`.
            unsafe {
                if self.capture.GetNextPacketSize()? == 0 {
                    return Ok(());
                }
                self.capture
                    .GetBuffer(&mut bytes, &mut count, &mut flags, None, None)?;
                let length = count as usize * 2;
                let is_silent = flags & AUDCLNT_BUFFERFLAGS_SILENT.0 as u32 != 0;
                let mut heard = memory.lock().unwrap_or_else(PoisonError::into_inner);
                if is_silent || bytes.is_null() {
                    heard.add(std::iter::repeat(0).take(length));
                } else {
                    let samples = std::slice::from_raw_parts(bytes.cast::<i16>(), length);
                    heard.add(samples.iter().copied());
                }
                drop(heard);
                self.capture.ReleaseBuffer(count)?;
            }
        }
    }
}

impl Drop for Stream {
    fn drop(&mut self) {
        // SAFETY: both are this stream's, and are not used again.
        unsafe {
            let _ = self.client.Stop();
            let _ = CloseHandle(self.ready);
        }
    }
}

fn activate(process: u32) -> Result<IAudioClient> {
    let wanted = AUDIOCLIENT_ACTIVATION_PARAMS {
        ActivationType: AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK,
        Anonymous: AUDIOCLIENT_ACTIVATION_PARAMS_0 {
            ProcessLoopbackParams: AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS {
                TargetProcessId: process,
                ProcessLoopbackMode: PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE,
            },
        },
    };
    let blob = Blob {
        kind: BLOB,
        reserved: [0; 3],
        length: size_of::<AUDIOCLIENT_ACTIVATION_PARAMS>() as u32,
        bytes: std::ptr::from_ref(&wanted).cast(),
        rest: 0,
    };
    let (done, is_done) = channel();
    let handler: IActivateAudioInterfaceCompletionHandler = Done(done).into();
    let mut answer = windows::core::HRESULT(0);
    let mut client: Option<IUnknown> = None;
    // SAFETY: `blob` is laid out as Windows lays out a PROPVARIANT with bytes, and both it and what
    // it points at live until the answer has come.
    unsafe {
        let operation = ActivateAudioInterfaceAsync(
            VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK,
            &IAudioClient::IID,
            Some(std::ptr::from_ref(&blob).cast::<PROPVARIANT>()),
            &handler,
        )?;
        let _ = is_done.recv_timeout(PATIENCE);
        operation.GetActivateResult(&mut answer, &mut client)?;
    }
    answer.ok()?;
    client
        .ok_or_else(windows::core::Error::empty)?
        .cast::<IAudioClient>()
}
