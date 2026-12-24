//! What Windows says about a device that is plugged in.

use std::fs::File;
use std::path::Path;

use windows::core::{w, HSTRING, PCWSTR, PWSTR};
use windows::Win32::Devices::DeviceAndDriverInstallation::{
    CM_Get_Device_IDW, CM_Get_Device_Interface_PropertyW, CM_Get_Parent, CM_Locate_DevNodeW,
    CM_Request_Device_EjectW, CM_LOCATE_DEVNODE_NORMAL, CR_SUCCESS, PNP_VETO_TYPE,
};
use windows::Win32::Devices::PortableDevices::{
    IPortableDevice, IPortableDeviceKeyCollection, IPortableDeviceValues, PortableDeviceFTM,
    PortableDeviceKeyCollection, PortableDeviceValues, WPD_CLIENT_MAJOR_VERSION,
    WPD_CLIENT_MINOR_VERSION, WPD_CLIENT_NAME, WPD_CLIENT_REVISION, WPD_DEVICE_FIRMWARE_VERSION,
    WPD_DEVICE_FRIENDLY_NAME, WPD_DEVICE_MODEL, WPD_DEVICE_SERIAL_NUMBER,
};
use windows::Win32::Devices::Properties::{DEVPKEY_Device_InstanceId, DEVPROPTYPE};
use windows::Win32::Foundation::{FreeLibrary, HMODULE};
use windows::Win32::Storage::FileSystem::{GetVolumeInformationW, SetVolumeLabelW};
use windows::Win32::System::Com::{
    CoCreateInstance, CoInitializeEx, CoTaskMemFree, CoUninitialize, CLSCTX_INPROC_SERVER,
    COINIT_MULTITHREADED,
};
use windows::Win32::System::LibraryLoader::{
    FindResourceW, LoadLibraryExW, LoadResource, LockResource, SizeofResource,
    LOAD_LIBRARY_AS_DATAFILE, LOAD_LIBRARY_SEARCH_SYSTEM32,
};
use windows::Win32::UI::Shell::PropertiesSystem::PROPERTYKEY;

use super::{disk_in, usb_identity_in, Disk, Portable, UsbIdentity};
use crate::win::{control, open_device, text_of};

const GENERIC_READ_WRITE: u32 = 0xC000_0000;
const IOCTL_STORAGE_QUERY_PROPERTY: u32 = 0x002D_1400;
const IOCTL_STORAGE_EJECT_MEDIA: u32 = 0x002D_4808;
const FSCTL_LOCK_VOLUME: u32 = 0x0009_0018;
const FSCTL_DISMOUNT_VOLUME: u32 = 0x0009_0020;
/// How far above its storage the USB device is, at most.
const MOST_PARENTS: usize = 6;

/// A device in the system's tree of them.
#[derive(Clone, Copy)]
struct Node(u32);

impl Node {
    /// The device behind an interface.
    fn of(interface: &str) -> Option<Self> {
        let mut instance = [0_u16; 512];
        let mut size = size_of_val(&instance) as u32;
        let mut kind = DEVPROPTYPE::default();
        // SAFETY: the buffer is as long as is said, and everything outlives the call.
        let found = unsafe {
            CM_Get_Device_Interface_PropertyW(
                &HSTRING::from(interface),
                &DEVPKEY_Device_InstanceId,
                &mut kind,
                Some(instance.as_mut_ptr().cast()),
                &mut size,
                0,
            )
        };
        let mut node = 0;
        // SAFETY: the text ends with a zero, as the buffer started as zeros and has room to spare.
        let located = found == CR_SUCCESS
            && instance[511] == 0
            && unsafe {
                let instance = PCWSTR(instance.as_ptr());
                CM_Locate_DevNodeW(&mut node, instance, CM_LOCATE_DEVNODE_NORMAL)
            } == CR_SUCCESS;
        located.then_some(Self(node))
    }

    fn parent(self) -> Option<Self> {
        let mut parent = 0;
        // SAFETY: `parent` is writable.
        let found = unsafe { CM_Get_Parent(&mut parent, self.0, 0) } == CR_SUCCESS;
        found.then_some(Self(parent))
    }

    fn instance(self) -> Option<String> {
        let mut instance = [0; 512];
        // SAFETY: the buffer is as long as is said.
        let found = unsafe { CM_Get_Device_IDW(self.0, &mut instance, 0) } == CR_SUCCESS;
        found.then(|| text_of(&instance))
    }

    fn eject(self) -> bool {
        // With a place for the reason, Windows does not tell the listener itself.
        let mut reason = PNP_VETO_TYPE::default();
        // SAFETY: `reason` is writable.
        unsafe { CM_Request_Device_EjectW(self.0, Some(&mut reason), None, 0) == CR_SUCCESS }
    }
}

pub fn usb_identity(id: &str) -> Option<UsbIdentity> {
    let nodes = std::iter::successors(Node::of(id), |node| node.parent());
    nodes
        .take(MOST_PARENTS)
        .find_map(|node| usb_identity_in(&node.instance()?))
}

pub fn eject(id: &str, root: Option<&Path>) -> bool {
    if let Some(node) = Node::of(id) {
        if node.parent().is_some_and(Node::eject) || node.eject() {
            return true;
        }
    }
    let Some(volume) = root.and_then(|root| open_volume(root, GENERIC_READ_WRITE)) else {
        return false;
    };
    let ask = |code| control(&volume, code, &[], &mut []).is_ok();
    // The lock keeps others from opening files meanwhile. It is refused when one is open already.
    ask(FSCTL_LOCK_VOLUME);
    ask(FSCTL_DISMOUNT_VOLUME);
    ask(IOCTL_STORAGE_EJECT_MEDIA)
}

/// The letter of a drive's root, such as `E:\`; `None` for any other path.
fn letter(root: &Path) -> Option<&str> {
    let letter = root.to_str()?.trim_end_matches('\\');
    let bytes = letter.as_bytes();
    (bytes.len() == 2 && bytes[0].is_ascii_alphabetic() && bytes[1] == b':').then_some(letter)
}

fn open_volume(root: &Path, access: u32) -> Option<File> {
    open_device(&format!(r"\\.\{}", letter(root)?), access).ok()
}

pub fn disk(root: &Path) -> Option<Disk> {
    let volume = open_volume(root, 0)?;
    // A STORAGE_PROPERTY_QUERY for the descriptor of the device is all zeros.
    let mut descriptor = [0; 512];
    let query = [0; 12];
    let length = control(
        &volume,
        IOCTL_STORAGE_QUERY_PROPERTY,
        &query,
        &mut descriptor,
    );
    disk_in(&descriptor[..length.ok()?])
}

pub fn label(root: &Path) -> Option<String> {
    let root = HSTRING::from(format!(r"{}\", letter(root)?));
    let mut label = [0; 261];
    // SAFETY: the root is a terminated string, and the buffer as long as is said.
    unsafe { GetVolumeInformationW(&root, Some(&mut label), None, None, None, None) }.ok()?;
    Some(text_of(&label)).filter(|label| !label.trim().is_empty())
}

pub fn set_label(root: &Path, label: &str) -> bool {
    let Some(letter) = letter(root) else {
        return false;
    };
    let root = HSTRING::from(format!(r"{letter}\"));
    // SAFETY: both are terminated strings.
    unsafe { SetVolumeLabelW(&root, &HSTRING::from(label)) }.is_ok()
}

/// COM on this thread, until it is dropped.
struct Com(bool);

impl Com {
    fn enter() -> Self {
        // SAFETY: a plain call. A thread that is set up differently already has COM.
        Self(unsafe { CoInitializeEx(None, COINIT_MULTITHREADED) }.is_ok())
    }
}

impl Drop for Com {
    fn drop(&mut self) {
        if self.0 {
            // SAFETY: matches the successful initialisation in `enter`.
            unsafe { CoUninitialize() };
        }
    }
}

pub fn portable(id: &str) -> Option<Portable> {
    // Dropped last, after every object below.
    let _com = Com::enter();
    ask_portable(id).ok()
}

fn ask_portable(id: &str) -> windows::core::Result<Portable> {
    const ASKED: [PROPERTYKEY; 4] = [
        WPD_DEVICE_FRIENDLY_NAME,
        WPD_DEVICE_MODEL,
        WPD_DEVICE_FIRMWARE_VERSION,
        WPD_DEVICE_SERIAL_NUMBER,
    ];
    // SAFETY: COM is set up on this thread, and every string and key outlives the call it is for.
    unsafe {
        let device: IPortableDevice =
            CoCreateInstance(&PortableDeviceFTM, None, CLSCTX_INPROC_SERVER)?;
        let client: IPortableDeviceValues =
            CoCreateInstance(&PortableDeviceValues, None, CLSCTX_INPROC_SERVER)?;
        client.SetStringValue(&WPD_CLIENT_NAME, w!("Rise Media Player"))?;
        client.SetUnsignedIntegerValue(&WPD_CLIENT_MAJOR_VERSION, 1)?;
        client.SetUnsignedIntegerValue(&WPD_CLIENT_MINOR_VERSION, 0)?;
        client.SetUnsignedIntegerValue(&WPD_CLIENT_REVISION, 0)?;
        device.Open(&HSTRING::from(id), &client)?;

        let keys: IPortableDeviceKeyCollection =
            CoCreateInstance(&PortableDeviceKeyCollection, None, CLSCTX_INPROC_SERVER)?;
        for key in &ASKED {
            keys.Add(key)?;
        }
        let properties = device.Content()?.Properties()?;
        let values = properties.GetValues(w!("DEVICE"), &keys)?;
        // A device need not have them all.
        let text = |key| values.GetStringValue(key).map(take).unwrap_or_default();
        let portable = Portable {
            name: text(&WPD_DEVICE_FRIENDLY_NAME),
            model: text(&WPD_DEVICE_MODEL),
            firmware: text(&WPD_DEVICE_FIRMWARE_VERSION),
            serial: text(&WPD_DEVICE_SERIAL_NUMBER),
        };
        let _ = device.Close();
        Ok(portable)
    }
}

/// The text COM allocated, which is freed.
fn take(text: PWSTR) -> String {
    if text.is_null() {
        return String::new();
    }
    // SAFETY: COM gave a terminated string, for the caller to free.
    unsafe {
        let taken = text.to_string().unwrap_or_default();
        CoTaskMemFree(Some(text.0.cast()));
        taken
    }
}

/// A picture of 256 pixels among the system's for devices, as a PNG.
pub fn icon(number: u16) -> Option<Vec<u8>> {
    const RT_ICON: u16 = 3;
    const RT_GROUP_ICON: u16 = 14;
    const HEADER: usize = 6;
    const ENTRY: usize = 14;
    let flags = LOAD_LIBRARY_AS_DATAFILE | LOAD_LIBRARY_SEARCH_SYSTEM32;
    // SAFETY: only the resources of the system's library are read; none of it runs.
    let library = unsafe { LoadLibraryExW(w!("ddores.dll"), None, flags) }.ok()?;
    let png = resource(library, number, RT_GROUP_ICON).and_then(|group| {
        let entries = group.get(HEADER..)?.chunks_exact(ENTRY);
        // 0 stands for 256.
        let mut large = entries.filter(|entry| entry[0] == 0 && entry[1] == 0);
        large.find_map(|entry| {
            let icon = resource(library, u16::from_le_bytes([entry[12], entry[13]]), RT_ICON)?;
            icon.starts_with(b"\x89PNG").then_some(icon)
        })
    });
    // SAFETY: the library was loaded above, and nothing of it is kept.
    let _ = unsafe { FreeLibrary(library) };
    png
}

fn resource(library: HMODULE, name: u16, kind: u16) -> Option<Vec<u8>> {
    // Windows takes a small number for a pointer to a name.
    let number = |number: u16| PCWSTR(usize::from(number) as *const u16);
    // SAFETY: the library is loaded, and the bytes are copied before it is let go.
    unsafe {
        let found = FindResourceW(library, number(name), number(kind));
        if found.is_invalid() {
            return None;
        }
        let size = SizeofResource(library, found) as usize;
        let bytes = LockResource(LoadResource(library, found).ok()?);
        let is_there = size > 0 && !bytes.is_null();
        is_there.then(|| std::slice::from_raw_parts(bytes.cast::<u8>(), size).to_vec())
    }
}
