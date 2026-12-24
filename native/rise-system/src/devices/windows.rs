//! What Windows says about a device that is plugged in.

use std::ffi::c_void;
use std::fs::File;
use std::path::{Path, PathBuf};
use std::time::Duration;

use rise_core::devices::portable::Item;
use rise_core::devices::DeviceDescriptor;

use windows::core::{w, GUID, HSTRING, PCWSTR, PWSTR};
use windows::Win32::Devices::DeviceAndDriverInstallation::{
    CM_Get_DevNode_PropertyW, CM_Get_Device_IDW, CM_Get_Device_Interface_ListW,
    CM_Get_Device_Interface_List_SizeW, CM_Get_Device_Interface_PropertyW, CM_Get_Parent,
    CM_Locate_DevNodeW, CM_Register_Notification, CM_Request_Device_EjectW,
    CM_Unregister_Notification, CM_GET_DEVICE_INTERFACE_LIST_PRESENT, CM_LOCATE_DEVNODE_NORMAL,
    CM_NOTIFY_ACTION, CM_NOTIFY_EVENT_DATA, CM_NOTIFY_FILTER, CM_NOTIFY_FILTER_0,
    CM_NOTIFY_FILTER_0_2, CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE, CR_SUCCESS, HCMNOTIFICATION,
    PNP_VETO_TYPE,
};
use windows::Win32::Devices::PortableDevices::{
    IPortableDevice, IPortableDeviceContent, IPortableDeviceKeyCollection,
    IPortableDeviceProperties, IPortableDeviceValues, PortableDeviceFTM,
    PortableDeviceKeyCollection, PortableDeviceValues, GUID_DEVINTERFACE_WPD,
    WPD_CLIENT_MAJOR_VERSION, WPD_CLIENT_MINOR_VERSION, WPD_CLIENT_NAME, WPD_CLIENT_REVISION,
    WPD_CONTENT_TYPE_FOLDER, WPD_CONTENT_TYPE_FUNCTIONAL_OBJECT, WPD_DEVICE_FIRMWARE_VERSION,
    WPD_DEVICE_FRIENDLY_NAME, WPD_DEVICE_MANUFACTURER, WPD_DEVICE_MODEL, WPD_DEVICE_SERIAL_NUMBER,
    WPD_DEVICE_TYPE, WPD_OBJECT_CONTENT_TYPE, WPD_OBJECT_NAME, WPD_OBJECT_ORIGINAL_FILE_NAME,
    WPD_RESOURCE_DEFAULT, WPD_RESOURCE_THUMBNAIL, WPD_STORAGE_CAPACITY,
    WPD_STORAGE_FREE_SPACE_IN_BYTES,
};
use windows::Win32::Devices::Properties::{
    DEVPKEY_Device_CompatibleIds, DEVPKEY_Device_DeviceDesc, DEVPKEY_Device_FriendlyName,
    DEVPKEY_Device_HardwareIds, DEVPKEY_Device_InstanceId, DEVPKEY_Device_Manufacturer, DEVPROPKEY,
    DEVPROPTYPE,
};
use windows::Win32::Foundation::{FreeLibrary, HMODULE};
use windows::Win32::Storage::FileSystem::{
    GetDiskFreeSpaceExW, GetDriveTypeW, GetLogicalDrives, GetVolumeInformationW, SetVolumeLabelW,
};
use windows::Win32::System::Com::{
    CoCreateInstance, CoInitializeEx, CoTaskMemFree, CoUninitialize, CLSCTX_INPROC_SERVER,
    COINIT_MULTITHREADED,
};
use windows::Win32::System::LibraryLoader::{
    FindResourceW, LoadLibraryExW, LoadResource, LockResource, SizeofResource,
    LOAD_LIBRARY_AS_DATAFILE, LOAD_LIBRARY_SEARCH_SYSTEM32,
};
use windows::Win32::UI::Shell::PropertiesSystem::PROPERTYKEY;

use super::files::Files;
use super::{disk_in, signs_of, usb_identity_in, About, Disk, Portable, Seen, UsbIdentity};
use crate::win::{control, open_device, text_of};

const GENERIC_READ_WRITE: u32 = 0xC000_0000;
const IOCTL_STORAGE_QUERY_PROPERTY: u32 = 0x002D_1400;
const IOCTL_STORAGE_EJECT_MEDIA: u32 = 0x002D_4808;
const IOCTL_STORAGE_GET_DEVICE_NUMBER: u32 = 0x002D_1080;
const FSCTL_LOCK_VOLUME: u32 = 0x0009_0018;
const FSCTL_DISMOUNT_VOLUME: u32 = 0x0009_0020;
/// How far above its storage the USB device is, at most.
const MOST_PARENTS: usize = 6;

/// As a drive tells its kind.
const REMOVABLE: u32 = 2;
const FIXED: u32 = 3;
/// The interface of a drive's volumes.
const VOLUMES: GUID = GUID::from_u128(0x53f5_630d_b6bf_11d0_94f2_00a0_c91e_fb8b);
const WATCHED: [GUID; 2] = [GUID_DEVINTERFACE_WPD, VOLUMES];

/// Windows tells of a change itself. This is only for one that was missed.
pub const REST: Duration = Duration::from_secs(60);

type Ring = Box<dyn Fn() + Send + Sync>;

/// Rings when a device comes or goes, until it is dropped.
pub struct Bell {
    asked: Vec<HCMNOTIFICATION>,
    /// What Windows was given, so that it stays where it is.
    ring: *mut Ring,
}

impl Bell {
    pub fn new(ring: impl Fn() + Send + Sync + 'static) -> Self {
        let ring: *mut Ring = Box::into_raw(Box::new(Box::new(ring)));
        let mut asked = Vec::new();
        for class in WATCHED {
            let filter = CM_NOTIFY_FILTER {
                cbSize: size_of::<CM_NOTIFY_FILTER>() as u32,
                FilterType: CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE,
                u: CM_NOTIFY_FILTER_0 {
                    DeviceInterface: CM_NOTIFY_FILTER_0_2 { ClassGuid: class },
                },
                ..CM_NOTIFY_FILTER::default()
            };
            let mut handle = HCMNOTIFICATION::default();
            // SAFETY: `ring` stays valid until these are taken back in `drop`.
            let done = unsafe {
                CM_Register_Notification(&filter, Some(ring.cast()), Some(rung), &mut handle)
            };
            if done == CR_SUCCESS {
                asked.push(handle);
            }
        }
        Self { asked, ring }
    }
}

impl Drop for Bell {
    fn drop(&mut self) {
        for handle in self.asked.drain(..) {
            // SAFETY: it was given in `new`. This waits for a call in progress.
            unsafe { CM_Unregister_Notification(handle) };
        }
        // SAFETY: made in `new`, and nothing calls it any more.
        drop(unsafe { Box::from_raw(self.ring) });
    }
}

unsafe extern "system" fn rung(
    _: HCMNOTIFICATION,
    ring: *const c_void,
    _: CM_NOTIFY_ACTION,
    _: *const CM_NOTIFY_EVENT_DATA,
    _: u32,
) -> u32 {
    // SAFETY: this is the pointer given in `Bell::new`, which outlives every call.
    let ring = unsafe { &*ring.cast::<Ring>() };
    // It must not unwind into Windows.
    let _ = std::panic::catch_unwind(std::panic::AssertUnwindSafe(ring));
    0
}

/// The interfaces of a class that are there now.
fn interfaces(class: &GUID) -> Option<Vec<String>> {
    const TRIES: usize = 5;
    let which = CM_GET_DEVICE_INTERFACE_LIST_PRESENT;
    // There can be more of them than a moment before.
    for _ in 0..TRIES {
        let mut length = 0;
        // SAFETY: `length` is writable, and the class outlives the call.
        let asked = unsafe {
            CM_Get_Device_Interface_List_SizeW(&mut length, class, PCWSTR::null(), which)
        };
        if asked != CR_SUCCESS {
            return None;
        }
        let mut list = vec![0; length as usize];
        // SAFETY: the buffer is as long as is said.
        let read =
            unsafe { CM_Get_Device_Interface_ListW(class, PCWSTR::null(), &mut list, which) };
        if read == CR_SUCCESS {
            return Some(texts_of(&list));
        }
    }
    None
}

/// Texts that each end with a zero.
fn texts_of(list: &[u16]) -> Vec<String> {
    let texts = list
        .split(|unit| *unit == 0)
        .filter(|text| !text.is_empty());
    texts.map(String::from_utf16_lossy).collect()
}

/// The devices whose files Windows gives, and the drives that are plugged in over USB. Windows also
/// makes a device of the first kind for each of those, which is left out.
fn ids() -> Option<(Vec<String>, Vec<String>)> {
    let has = |id: &str, word: &str| id.to_ascii_lowercase().contains(word);
    let mut portable = interfaces(&GUID_DEVINTERFACE_WPD)?;
    portable.retain(|id| !has(id, "wpdbusenum"));
    let mut drives = interfaces(&VOLUMES)?;
    drives.retain(|id| has(id, "usbstor"));
    Some((portable, drives))
}

/// Differs once a device has come or gone, or a drive has got its letter.
pub fn signs() -> u64 {
    // SAFETY: a plain call.
    let letters = unsafe { GetLogicalDrives() };
    signs_of(&(ids(), letters))
}

pub fn present() -> Option<Vec<Seen>> {
    let (portable, drives) = ids()?;
    let portable = portable.into_iter().map(|id| Seen {
        id,
        root: None,
        is_drive: false,
    });
    let drives = drives.into_iter().map(|id| Seen {
        root: root_of(&id),
        id,
        is_drive: true,
    });
    Some(portable.chain(drives).collect())
}

/// Which part of which disk a volume is.
fn number_of(volume: &File) -> Option<[u8; 12]> {
    let mut number = [0; 12];
    let length = control(volume, IOCTL_STORAGE_GET_DEVICE_NUMBER, &[], &mut number);
    (length.ok()? == number.len()).then_some(number)
}

/// The drive with a letter that a volume is, such as `E:\`.
fn root_of(volume: &str) -> Option<PathBuf> {
    let number = number_of(&open_device(volume, 0).ok()?)?;
    // SAFETY: a plain call.
    let letters = unsafe { GetLogicalDrives() };
    let letters = (0..26_u8).filter(|place| letters >> place & 1 == 1);
    let mut roots = letters.map(|place| format!("{}:\\", char::from(b'A' + place)));
    let is_it = |root: &String| {
        // SAFETY: the root is a terminated string.
        let kind = unsafe { GetDriveTypeW(&HSTRING::from(root)) };
        let volume = || open_volume(Path::new(root), 0);
        matches!(kind, REMOVABLE | FIXED)
            && volume().and_then(|volume| number_of(&volume)) == Some(number)
    };
    roots.find(is_it).map(PathBuf::from)
}

pub fn space(root: &Path) -> Option<(u64, u64)> {
    let (mut free, mut total) = (0, 0);
    // SAFETY: the root is a terminated string, and both numbers are writable.
    let asked = unsafe {
        let root = HSTRING::from(root);
        GetDiskFreeSpaceExW(&root, Some(&mut free), Some(&mut total), None)
    };
    (asked.is_ok() && total > 0).then_some((total, free))
}

pub fn about(seen: &Seen) -> About {
    let node = Node::of(&seen.id);
    let text = |key| node.and_then(|node| node.text(key)).unwrap_or_default();
    let texts = |key| node.map(|node| node.texts(key)).unwrap_or_default();
    let mut hardware = texts(&DEVPKEY_Device_HardwareIds);
    // A volume says nothing of what it is on.
    let disk = node.filter(|_| seen.is_drive).and_then(Node::parent);
    hardware.extend(disk.and_then(Node::instance));
    let mut portable = if seen.is_drive {
        Portable::default()
    } else {
        self::portable(&seen.id).unwrap_or_default()
    };
    let or = |own: &mut String, key| {
        let own = std::mem::take(own);
        if own.trim().is_empty() {
            text(key)
        } else {
            own
        }
    };
    let name = [DEVPKEY_Device_FriendlyName, DEVPKEY_Device_DeviceDesc];
    let name = name.iter().map(text).find(|name| !name.trim().is_empty());
    // The name in Explorer of a drive is its own.
    let label = seen.root.as_deref().and_then(label);
    About {
        device: DeviceDescriptor {
            id: seen.id.clone(),
            name: label.or(name).unwrap_or_default(),
            manufacturer: or(&mut portable.manufacturer, &DEVPKEY_Device_Manufacturer),
            model: portable.model.clone(),
            hardware_ids: hardware,
            compatible_ids: texts(&DEVPKEY_Device_CompatibleIds),
            wpd_device_type: portable.kind,
            is_mass_storage: seen.is_drive,
            has_ipod_control: false,
        },
        own_name: portable.name,
        model_number: portable.model,
        firmware: portable.firmware,
        serial: portable.serial,
        space: portable.space,
    }
}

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

    /// What Windows keeps about it, in the units of text.
    fn property(self, key: &DEVPROPKEY) -> Option<Vec<u16>> {
        let mut data = [0_u16; 4096];
        let mut size = size_of_val(&data) as u32;
        let mut kind = DEVPROPTYPE::default();
        // SAFETY: the buffer is as long as is said, and everything outlives the call.
        let found = unsafe {
            let buffer = Some(data.as_mut_ptr().cast());
            CM_Get_DevNode_PropertyW(self.0, key, &mut kind, buffer, &mut size, 0)
        };
        (found == CR_SUCCESS).then(|| data[..size as usize / 2].to_vec())
    }

    fn text(self, key: &DEVPROPKEY) -> Option<String> {
        self.property(key).map(|text| text_of(&text))
    }

    fn texts(self, key: &DEVPROPKEY) -> Vec<String> {
        self.property(key)
            .map(|list| texts_of(&list))
            .unwrap_or_default()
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

/// Opens a device to be asked about itself. COM has to be set up on this thread.
fn open_portable(id: &str) -> windows::core::Result<IPortableDevice> {
    // SAFETY: COM is set up, and every string outlives the call it is for.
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
        Ok(device)
    }
}

fn keys_of(keys: &[PROPERTYKEY]) -> windows::core::Result<IPortableDeviceKeyCollection> {
    // SAFETY: COM is set up on this thread, and the keys are copied.
    unsafe {
        let list: IPortableDeviceKeyCollection =
            CoCreateInstance(&PortableDeviceKeyCollection, None, CLSCTX_INPROC_SERVER)?;
        keys.iter().try_for_each(|key| list.Add(key))?;
        Ok(list)
    }
}

/// The ids of what is right in a folder of a device, for as long as there is time.
fn objects(
    content: &IPortableDeviceContent,
    folder: &str,
    goes_on: &dyn Fn() -> bool,
) -> Vec<String> {
    let mut all = Vec::new();
    let none = None::<&IPortableDeviceValues>;
    // SAFETY: the content is live, and the id outlives the call.
    let Ok(list) = (unsafe { content.EnumObjects(0, &HSTRING::from(folder), none) }) else {
        return all;
    };
    while goes_on() {
        let mut ids = [PWSTR::null(); 32];
        let mut count = 0;
        // SAFETY: the list is live, and says how many of the texts it set.
        let more = unsafe { list.Next(&mut ids, &mut count) };
        // Each is freed, even when there was an error.
        all.extend(ids.into_iter().take(count as usize).map(take));
        // `S_FALSE` is for the last ones.
        if more.0 != 0 || count == 0 {
            break;
        }
    }
    all
}

/// All the space of a device, and what is free of it, over every storage it has.
fn space_in(
    content: &IPortableDeviceContent,
    properties: &IPortableDeviceProperties,
) -> Option<(u64, u64)> {
    let keys = keys_of(&[WPD_STORAGE_CAPACITY, WPD_STORAGE_FREE_SPACE_IN_BYTES]).ok()?;
    let mut all = None;
    for id in objects(content, DEVICE, &|| true) {
        // SAFETY: both are live, and the id outlives the call.
        let values = unsafe { properties.GetValues(&HSTRING::from(id), &keys) };
        let Ok(values) = values else { continue };
        // SAFETY: the values are live.
        let number = |key| unsafe { values.GetUnsignedLargeIntegerValue(key) }.ok();
        if let Some(total) = number(&WPD_STORAGE_CAPACITY).filter(|total| *total > 0) {
            let free = number(&WPD_STORAGE_FREE_SPACE_IN_BYTES).unwrap_or(0);
            let (t, f) = all.unwrap_or((0, 0));
            all = Some((total.saturating_add(t), free.saturating_add(f)));
        }
    }
    all
}

/// What everything on a device is in.
const DEVICE: &str = "DEVICE";

/// The files of a device.
struct Shelf {
    content: IPortableDeviceContent,
    properties: IPortableDeviceProperties,
    about: IPortableDeviceKeyCollection,
    device: IPortableDevice,
    /// Dropped last, after every object above.
    _com: Com,
}

pub fn files(id: &str) -> Option<Box<dyn Files>> {
    let com = Com::enter();
    let device = open_portable(id).ok()?;
    // SAFETY: the device is open.
    let content = unsafe { device.Content() }.ok()?;
    // SAFETY: as above.
    let properties = unsafe { content.Properties() }.ok()?;
    let about = [
        WPD_OBJECT_ORIGINAL_FILE_NAME,
        WPD_OBJECT_NAME,
        WPD_OBJECT_CONTENT_TYPE,
    ];
    Some(Box::new(Shelf {
        about: keys_of(&about).ok()?,
        content,
        properties,
        device,
        _com: com,
    }))
}

impl Drop for Shelf {
    fn drop(&mut self) {
        // SAFETY: it was opened when this was made.
        let _ = unsafe { self.device.Close() };
    }
}

impl Shelf {
    fn item(&self, id: String) -> Option<Item> {
        // SAFETY: both are live, and the id outlives the call.
        let values = unsafe { self.properties.GetValues(&HSTRING::from(&id), &self.about) }.ok()?;
        let text = |key| {
            // SAFETY: the values are live.
            unsafe { values.GetStringValue(key) }
                .map(take)
                .unwrap_or_default()
        };
        // SAFETY: as above.
        let kind = unsafe { values.GetGuidValue(&WPD_OBJECT_CONTENT_TYPE) }.ok()?;
        let name = Some(text(&WPD_OBJECT_ORIGINAL_FILE_NAME)).filter(|name| !name.is_empty());
        Some(Item {
            id,
            name: name.unwrap_or_else(|| text(&WPD_OBJECT_NAME)),
            is_folder: [WPD_CONTENT_TYPE_FOLDER, WPD_CONTENT_TYPE_FUNCTIONAL_OBJECT]
                .contains(&kind),
        })
    }

    fn read_as(
        &self,
        id: &str,
        what: &PROPERTYKEY,
        take: &mut dyn FnMut(&[u8]) -> bool,
    ) -> windows::core::Result<bool> {
        const READ: u32 = 0;
        const LARGEST: u32 = 4 << 20;
        let mut stream = None;
        let mut best = 0;
        // SAFETY: the content is live, the id outlives the call, and the rest is writable.
        unsafe {
            let resources = self.content.Transfer()?;
            resources.GetStream(&HSTRING::from(id), what, READ, &mut best, &mut stream)?;
        }
        let Some(stream) = stream else {
            return Ok(false);
        };
        let mut piece = vec![0_u8; best.clamp(4096, LARGEST) as usize];
        loop {
            let mut count = 0;
            // SAFETY: the buffer is as long as is said.
            unsafe {
                let buffer = piece.as_mut_ptr().cast();
                stream
                    .Read(buffer, piece.len() as u32, Some(&mut count))
                    .ok()?;
            }
            if count == 0 {
                return Ok(true);
            }
            if !take(&piece[..(count as usize).min(piece.len())]) {
                return Ok(false);
            }
        }
    }
}

impl Files for Shelf {
    fn root(&self) -> &str {
        DEVICE
    }

    fn list(&self, folder: &str, goes_on: &dyn Fn() -> bool) -> Vec<Item> {
        let ids = objects(&self.content, folder, goes_on).into_iter();
        ids.take_while(|_| goes_on())
            .filter_map(|id| self.item(id))
            .collect()
    }

    fn read(&self, id: &str, is_small: bool, take: &mut dyn FnMut(&[u8]) -> bool) -> bool {
        let what = if is_small {
            &WPD_RESOURCE_THUMBNAIL
        } else {
            &WPD_RESOURCE_DEFAULT
        };
        self.read_as(id, what, take).unwrap_or(false)
    }
}

fn ask_portable(id: &str) -> windows::core::Result<Portable> {
    const ASKED: [PROPERTYKEY; 6] = [
        WPD_DEVICE_FRIENDLY_NAME,
        WPD_DEVICE_MANUFACTURER,
        WPD_DEVICE_TYPE,
        WPD_DEVICE_MODEL,
        WPD_DEVICE_FIRMWARE_VERSION,
        WPD_DEVICE_SERIAL_NUMBER,
    ];
    // SAFETY: COM is set up on this thread, and every string and key outlives the call it is for.
    unsafe {
        let device = open_portable(id)?;
        let keys = keys_of(&ASKED)?;
        let content = device.Content()?;
        let properties = content.Properties()?;
        let values = properties.GetValues(&HSTRING::from(DEVICE), &keys)?;
        // A device need not have them all.
        let text = |key| values.GetStringValue(key).map(take).unwrap_or_default();
        let portable = Portable {
            name: text(&WPD_DEVICE_FRIENDLY_NAME),
            model: text(&WPD_DEVICE_MODEL),
            firmware: text(&WPD_DEVICE_FIRMWARE_VERSION),
            serial: text(&WPD_DEVICE_SERIAL_NUMBER),
            manufacturer: text(&WPD_DEVICE_MANUFACTURER),
            kind: values.GetUnsignedIntegerValue(&WPD_DEVICE_TYPE).ok(),
            space: space_in(&content, &properties),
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

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_volume_has_its_letter() {
        let volumes = interfaces(&VOLUMES).expect("volumes");
        let roots: Vec<_> = volumes.iter().filter_map(|id| root_of(id)).collect();
        let system = std::env::var("SystemDrive").expect("a system drive");
        let system = PathBuf::from(format!(r"{system}\"));
        assert!(roots.contains(&system), "{volumes:?} {roots:?}");
        let (total, free) = space(&system).expect("space");
        assert!(total > free);
    }

    #[test]
    fn a_device_says_what_it_is() {
        let volumes = interfaces(&VOLUMES).expect("volumes");
        let seen = Seen {
            id: volumes[0].clone(),
            root: None,
            is_drive: true,
        };
        let about = about(&seen);
        assert_eq!(about.device.id, seen.id);
        assert!(!about.device.hardware_ids.is_empty(), "{about:?}");
        assert_eq!(texts_of(&[65, 0, 66, 67, 0, 0]), ["A", "BC"]);
        assert_eq!(signs(), signs());
        assert!(present().is_some());
    }

    #[test]
    fn a_bell_is_put_up_and_taken_down() {
        let bell = Bell::new(|| {});
        assert_eq!(bell.asked.len(), WATCHED.len());
        drop(bell);
        assert!(files(r"\\?\usb#gone#{6ac27878-a6fa-4155-ba85-f98f491d4f33}").is_none());
    }
}
