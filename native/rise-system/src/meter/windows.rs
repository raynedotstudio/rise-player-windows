//! Windows keeps a meter for every output.

use std::marker::PhantomData;

use windows::Win32::Media::Audio::Endpoints::IAudioMeterInformation;
use windows::Win32::Media::Audio::{eMultimedia, eRender, IMMDeviceEnumerator, MMDeviceEnumerator};
use windows::Win32::System::Com::{
    CoCreateInstance, CoInitializeEx, CoUninitialize, CLSCTX_ALL, COINIT_MULTITHREADED,
};

/// COM on this thread. It has to outlive the outputs.
pub struct Session(PhantomData<*const ()>);

impl Session {
    pub fn start() -> Self {
        // SAFETY: undone when this is dropped, which can only be on this thread.
        let _ = unsafe { CoInitializeEx(None, COINIT_MULTITHREADED) };
        Self(PhantomData)
    }
}

impl Drop for Session {
    fn drop(&mut self) {
        // SAFETY: goes with the call in `start`, which cannot fail on a thread of our own.
        unsafe { CoUninitialize() };
    }
}

pub struct Output(IAudioMeterInformation);

impl Output {
    pub fn default_one() -> Option<Self> {
        // SAFETY: plain calls, on a thread that has COM.
        unsafe {
            let devices: IMMDeviceEnumerator =
                CoCreateInstance(&MMDeviceEnumerator, None, CLSCTX_ALL).ok()?;
            let output = devices.GetDefaultAudioEndpoint(eRender, eMultimedia).ok()?;
            output.Activate(CLSCTX_ALL, None).ok().map(Self)
        }
    }

    pub fn peak(&mut self) -> Option<f32> {
        // SAFETY: a plain call.
        unsafe { self.0.GetPeakValue() }.ok()
    }
}
