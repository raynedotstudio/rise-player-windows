//! What the engine asks when it comes to a protected song: whether it may play it.

// The names are Windows' own.
#![allow(non_snake_case)]

use std::ffi::c_void;

use windows::core::{
    implement, IInspectable, IUnknown, IUnknown_Vtbl, Interface, Result, GUID, HRESULT, HSTRING,
};
use windows::Foundation::Collections::{IPropertySet, PropertySet};
use windows::Media::Protection::MediaProtectionPMPServer;
use windows::Win32::Foundation::{E_INVALIDARG, E_NOTIMPL, S_OK};
use windows::Win32::Media::MediaFoundation::{
    IMFActivate, IMFAsyncCallback, IMFAsyncResult, IMFContentDecryptionModule, IMFContentEnabler,
    IMFContentProtectionManager, IMFContentProtectionManager_Impl, IMFGetService, IMFTopology,
    MFCreateAsyncResult, MF_CONTENTDECRYPTIONMODULE_SERVICE,
};

/// Windows' `IMediaProtectionManager`, which the bindings have no way to implement. The engine only
/// reads its properties.
#[windows::core::interface("45694947-c741-434b-a79e-474c12d93d2f")]
unsafe trait IProtection: IUnknown {
    unsafe fn GetIids(&self, count: *mut u32, ids: *mut *mut GUID) -> HRESULT;
    unsafe fn GetRuntimeClassName(&self, name: *mut *mut c_void) -> HRESULT;
    unsafe fn GetTrustLevel(&self, level: *mut i32) -> HRESULT;
    unsafe fn AddServiceRequested(&self, handler: *mut c_void, token: *mut i64) -> HRESULT;
    unsafe fn RemoveServiceRequested(&self, token: i64) -> HRESULT;
    unsafe fn AddRebootNeeded(&self, handler: *mut c_void, token: *mut i64) -> HRESULT;
    unsafe fn RemoveRebootNeeded(&self, token: i64) -> HRESULT;
    unsafe fn AddComponentLoadFailed(&self, handler: *mut c_void, token: *mut i64) -> HRESULT;
    unsafe fn RemoveComponentLoadFailed(&self, token: i64) -> HRESULT;
    unsafe fn Properties(&self, out: *mut *mut c_void) -> HRESULT;
}

#[implement(IMFContentProtectionManager, IProtection)]
struct Manager {
    module: IMFContentDecryptionModule,
    properties: IPropertySet,
}

impl IMFContentProtectionManager_Impl for Manager_Impl {
    fn BeginEnableContent(
        &self,
        activate: Option<&IMFActivate>,
        _: Option<&IMFTopology>,
        callback: Option<&IMFAsyncCallback>,
        state: Option<&IUnknown>,
    ) -> Result<()> {
        let activate = activate.ok_or(E_INVALIDARG)?;
        // SAFETY: Windows gave the objects, and the module holds on to those it is given.
        unsafe {
            let result = MFCreateAsyncResult(None::<&IUnknown>, callback, state)?;
            let enabler: IMFContentEnabler = activate.ActivateObject()?;
            self.module.SetContentEnabler(&enabler, &result)
        }
    }

    fn EndEnableContent(&self, result: Option<&IMFAsyncResult>) -> Result<()> {
        // SAFETY: Windows gave the result.
        unsafe { result.ok_or(E_INVALIDARG)?.GetStatus() }
    }
}

impl IProtection_Impl for Manager_Impl {
    unsafe fn GetIids(&self, _: *mut u32, _: *mut *mut GUID) -> HRESULT {
        E_NOTIMPL
    }
    unsafe fn GetRuntimeClassName(&self, _: *mut *mut c_void) -> HRESULT {
        E_NOTIMPL
    }
    unsafe fn GetTrustLevel(&self, _: *mut i32) -> HRESULT {
        E_NOTIMPL
    }
    unsafe fn AddServiceRequested(&self, _: *mut c_void, _: *mut i64) -> HRESULT {
        E_NOTIMPL
    }
    unsafe fn RemoveServiceRequested(&self, _: i64) -> HRESULT {
        E_NOTIMPL
    }
    unsafe fn AddRebootNeeded(&self, _: *mut c_void, _: *mut i64) -> HRESULT {
        E_NOTIMPL
    }
    unsafe fn RemoveRebootNeeded(&self, _: i64) -> HRESULT {
        E_NOTIMPL
    }
    unsafe fn AddComponentLoadFailed(&self, _: *mut c_void, _: *mut i64) -> HRESULT {
        E_NOTIMPL
    }
    unsafe fn RemoveComponentLoadFailed(&self, _: i64) -> HRESULT {
        E_NOTIMPL
    }
    unsafe fn Properties(&self, out: *mut *mut c_void) -> HRESULT {
        // SAFETY: the caller has room for an object there, which it then owns.
        unsafe { *out = self.properties.clone().into_raw() };
        S_OK
    }
}

/// Lets the module say what may be played, in the protected process it works in.
pub(super) fn manager(module: &IMFContentDecryptionModule) -> Result<IMFContentProtectionManager> {
    let services: IMFGetService = module.cast()?;
    // SAFETY: the module is alive.
    let server: MediaProtectionPMPServer =
        unsafe { services.GetService(&MF_CONTENTDECRYPTIONMODULE_SERVICE) }?;
    let properties = PropertySet::new()?;
    let name = HSTRING::from("Windows.Media.Protection.MediaProtectionPMPServer");
    properties.Insert(&name, &server.cast::<IInspectable>()?)?;
    let manager = Manager {
        module: module.clone(),
        properties: properties.cast()?,
    };
    Ok(manager.into())
}
