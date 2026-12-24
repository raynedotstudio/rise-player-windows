//! The parts of libimobiledevice and libplist that are used, loaded while the player runs. Devices
//! are talked to in C; everything that is unsafe about it is in this file.

use std::collections::HashMap;
use std::ffi::{c_char, c_int, c_uint, c_void, CStr, CString};
use std::path::{Path, PathBuf};
use std::ptr;
use std::sync::{Mutex, OnceLock, PoisonError};

use libloading::Library;

/// The name a device sees this computer under.
const LABEL: &CStr = c"RiseMediaPlayer";

type Object = *mut c_void;
type Text = *const c_char;

/// Declares functions of a C library that are looked up by name.
macro_rules! functions {
    ($(#[$about:meta])* $group:ident { $($name:ident($($argument:ty),*) $(-> $result:ty)?;)* }) => {
        $(#[$about])*
        #[derive(Clone, Copy)]
        pub(super) struct $group {
            $(pub(super) $name: unsafe extern "C" fn($($argument),*) $(-> $result)?,)*
        }

        impl $group {
            fn find(library: &Library) -> Result<Self, libloading::Error> {
                Ok(Self {
                    $($name: {
                        let name = concat!(stringify!($name), "\0").as_bytes();
                        // SAFETY: the type is the one in the library's header, and the library is
                        // never unloaded.
                        *unsafe { library.get(name) }?
                    },)*
                })
            }
        }
    };
}

functions! {
    Plist {
        plist_new_dict() -> Object;
        plist_new_array() -> Object;
        plist_new_string(Text) -> Object;
        plist_array_append_item(Object, Object);
        plist_dict_set_item(Object, Text, Object);
        plist_dict_get_item(Object, Text) -> Object;
        plist_get_string_val(Object, *mut *mut c_char);
        plist_get_data_val(Object, *mut *mut c_char, *mut u64);
        plist_to_xml(Object, *mut *mut c_char, *mut u32);
        plist_from_bin(*const c_char, u32, *mut Object);
        plist_free(Object);
        plist_mem_free(Object);
    }
}

functions! {
    /// Every one that gives a number gives 0 when it worked.
    Mobile {
        idevice_new(*mut Object, Text) -> c_int;
        idevice_free(Object) -> c_int;
        idevice_connect(Object, u16, *mut Object) -> c_int;
        idevice_disconnect(Object) -> c_int;
        idevice_connection_enable_ssl(Object) -> c_int;
        idevice_connection_receive_timeout(Object, *mut c_char, u32, *mut u32, c_uint) -> c_int;
        lockdownd_client_new(Object, *mut Object, Text) -> c_int;
        lockdownd_client_new_with_handshake(Object, *mut Object, Text) -> c_int;
        lockdownd_client_free(Object) -> c_int;
        lockdownd_pair(Object, Object) -> c_int;
        lockdownd_get_value(Object, Text, Text, *mut Object) -> c_int;
        lockdownd_set_value(Object, Text, Text, Object) -> c_int;
        lockdownd_start_service(Object, Text, *mut Object) -> c_int;
        lockdownd_service_descriptor_free(Object) -> c_int;
        instproxy_client_start_service(Object, *mut Object, Text) -> c_int;
        instproxy_browse(Object, Object, *mut Object) -> c_int;
        instproxy_client_free(Object) -> c_int;
        sbservices_client_start_service(Object, *mut Object, Text) -> c_int;
        sbservices_client_free(Object) -> c_int;
        sbservices_get_icon_pngdata(Object, Text, *mut *mut c_char, *mut u64) -> c_int;
        sbservices_get_home_screen_wallpaper_pngdata(Object, *mut *mut c_char, *mut u64) -> c_int;
        property_list_service_client_new(Object, Object, *mut Object) -> c_int;
        property_list_service_client_free(Object) -> c_int;
        property_list_service_send_binary_plist(Object, Object) -> c_int;
        property_list_service_receive_plist_with_timeout(Object, *mut Object, c_uint) -> c_int;
        house_arrest_client_start_service(Object, *mut Object, Text) -> c_int;
        house_arrest_client_free(Object) -> c_int;
        house_arrest_send_command(Object, Text, Text) -> c_int;
        house_arrest_get_result(Object, *mut Object) -> c_int;
        afc_client_new_from_house_arrest_client(Object, *mut Object) -> c_int;
    }
}

functions! {
    /// The files of a device. As above, 0 is success.
    Afc {
        afc_client_start_service(Object, *mut Object, Text) -> c_int;
        afc_client_free(Object) -> c_int;
        afc_read_directory(Object, Text, *mut *mut *mut c_char) -> c_int;
        afc_get_file_info(Object, Text, *mut *mut *mut c_char) -> c_int;
        afc_dictionary_free(*mut *mut c_char) -> c_int;
        afc_file_open(Object, Text, c_int, *mut u64) -> c_int;
        afc_file_read(Object, u64, *mut c_char, u32, *mut u32) -> c_int;
        afc_file_write(Object, u64, *const c_char, u32, *mut u32) -> c_int;
        afc_file_close(Object, u64) -> c_int;
        afc_remove_path_and_contents(Object, Text) -> c_int;
    }
}

/// The libraries, once they are loaded. They stay so.
pub(super) struct Api {
    plist: Plist,
    mobile: Mobile,
    afc: Afc,
}

impl Api {
    /// Those in a folder, on Windows; other systems have their own. `None` when they are not there.
    pub(super) fn load(folder: &Path) -> Option<&'static Self> {
        static LOADED: OnceLock<Mutex<HashMap<PathBuf, &'static Api>>> = OnceLock::new();
        let mut loaded = LOADED
            .get_or_init(Mutex::default)
            .lock()
            .unwrap_or_else(PoisonError::into_inner);
        if let Some(api) = loaded.get(folder) {
            return Some(api);
        }
        // libimobiledevice needs the other, so that is first.
        let plist = open(folder, "libplist-2.0", 4)?;
        let mobile = open(folder, "libimobiledevice-1.0", 6)?;
        let api = Self {
            plist: Plist::find(&plist).ok()?,
            mobile: Mobile::find(&mobile).ok()?,
            afc: Afc::find(&mobile).ok()?,
        };
        std::mem::forget((plist, mobile));
        let api: &'static Self = Box::leak(Box::new(api));
        loaded.insert(folder.to_path_buf(), api);
        Some(api)
    }

    /// Connects to the device with this identifier, or else the first there is.
    pub(super) fn device(&'static self, udid: &str) -> Option<Device> {
        let udid = with_dash(udid);
        let connect = |udid: Text| {
            self.owned(self.mobile.idevice_free, |device| {
                // SAFETY: the identifier is null or a terminated string.
                unsafe { (self.mobile.idevice_new)(device, udid) }
            })
        };
        let known = CString::new(udid).ok().filter(|udid| !udid.is_empty());
        known
            .and_then(|udid| connect(udid.as_ptr()))
            .or_else(|| connect(ptr::null()))
            .map(|device| Device { api: self, device })
    }

    /// Takes over an object that `make` writes, giving 0.
    fn owned(
        &'static self,
        free: unsafe extern "C" fn(Object) -> c_int,
        make: impl FnOnce(*mut Object) -> c_int,
    ) -> Option<Owned> {
        let mut object = ptr::null_mut();
        let made = make(&mut object) == 0;
        // Taken over even after an error, so that it is not lost.
        let object = Owned::new(object, Free::Checked(free))?;
        made.then_some(object)
    }

    /// Takes over a property list that `make` writes, giving 0.
    fn list(&'static self, make: impl FnOnce(*mut Object) -> c_int) -> Option<List> {
        let mut list = ptr::null_mut();
        let made = make(&mut list) == 0;
        let list = Owned::new(list, Free::Plain(self.plist.plist_free))?;
        made.then_some(List { api: self, list })
    }

    /// Copies the bytes `make` writes, giving 0, and frees them.
    fn bytes(
        &self,
        most: usize,
        make: impl FnOnce(*mut *mut c_char, *mut u64) -> c_int,
    ) -> Option<Vec<u8>> {
        let (mut data, mut size) = (ptr::null_mut(), 0);
        let made = make(&mut data, &mut size) == 0;
        let data = Owned::new(data.cast(), Free::Plain(self.plist.plist_mem_free))?;
        let size = usize::try_from(size).ok()?;
        // SAFETY: the library allocated `size` bytes there, which are copied before they are freed.
        (made && size > 0 && size <= most)
            .then(|| unsafe { std::slice::from_raw_parts(data.0.cast::<u8>(), size) }.to_vec())
    }

    /// Reads a list in Apple's binary form.
    fn read_list(&'static self, bytes: &[u8]) -> Option<List> {
        let size = u32::try_from(bytes.len()).ok()?;
        self.list(|list| {
            // SAFETY: the bytes are as many as is said.
            unsafe { (self.plist.plist_from_bin)(bytes.as_ptr().cast(), size, list) };
            0
        })
    }

    /// A dictionary of texts.
    fn dictionary(&'static self, entries: &[(&CStr, &CStr)]) -> Option<List> {
        // SAFETY: a plain call.
        let list = self.list(|list| unsafe {
            *list = (self.plist.plist_new_dict)();
            0
        })?;
        for (key, value) in entries {
            // SAFETY: both are terminated strings, which are copied. The list takes over the value.
            unsafe {
                let value = (self.plist.plist_new_string)(value.as_ptr());
                (self.plist.plist_dict_set_item)(list.list.0, key.as_ptr(), value);
            }
        }
        Some(list)
    }
}

/// The libraries call it `name`, and other systems add the number of its interface.
#[cfg(windows)]
fn open(folder: &Path, name: &str, _number: u32) -> Option<Library> {
    use libloading::os::windows::{Library as Open, LOAD_WITH_ALTERED_SEARCH_PATH};
    // With a whole path, the libraries it needs are found beside it.
    let path = folder.join(format!("{name}.dll"));
    if !path.is_absolute() || !path.is_file() {
        return None;
    }
    // SAFETY: loading it runs its initialisers, which ask nothing of us.
    let library = unsafe { Open::load_with_flags(path, LOAD_WITH_ALTERED_SEARCH_PATH) };
    library.ok().map(Into::into)
}

#[cfg(not(windows))]
fn open(_folder: &Path, name: &str, number: u32) -> Option<Library> {
    let name = if cfg!(target_os = "macos") {
        format!("{name}.{number}.dylib")
    } else {
        format!("{name}.so.{number}")
    };
    // SAFETY: as above.
    unsafe { Library::new(name) }.ok()
}

/// iOS writes a dash in the shorter kind of identifier, which USB leaves out.
fn with_dash(udid: &str) -> String {
    let udid = udid.trim();
    match (udid.len(), udid.get(..8), udid.get(8..)) {
        (24, Some(start), Some(end)) if !udid.contains('-') => format!("{start}-{end}"),
        _ => udid.to_owned(),
    }
}

#[derive(Clone, Copy)]
enum Free {
    Plain(unsafe extern "C" fn(Object)),
    Checked(unsafe extern "C" fn(Object) -> c_int),
}

/// An object of the libraries' that is freed with this.
struct Owned(Object, Free);

// SAFETY: the libraries let any thread use an object, one at a time. None is shared here.
unsafe impl Send for Owned {}

impl Owned {
    fn new(object: Object, free: Free) -> Option<Self> {
        (!object.is_null()).then_some(Self(object, free))
    }
}

impl Drop for Owned {
    fn drop(&mut self) {
        // SAFETY: the object is this one's own, and freed once, with the function made for it.
        unsafe {
            match self.1 {
                Free::Plain(free) => free(self.0),
                Free::Checked(free) => {
                    free(self.0);
                }
            }
        }
    }
}

/// A property list.
struct List {
    api: &'static Api,
    list: Owned,
}

impl List {
    fn xml(&self) -> String {
        let xml = self.api.bytes(usize::MAX, |text, size| {
            let mut length = 0;
            // SAFETY: the list is live, and both places are writable.
            unsafe {
                (self.api.plist.plist_to_xml)(self.list.0, text, &mut length);
                *size = length.into();
            }
            0
        });
        String::from_utf8_lossy(&xml.unwrap_or_default()).into_owned()
    }

    /// The text of a member of a dictionary, or of the list itself when that is a text.
    fn text(&self, key: Option<&CStr>) -> Option<String> {
        let mut text = ptr::null_mut();
        // SAFETY: the list is live, and owns its members. Others than texts write nothing.
        unsafe {
            let value = match key {
                Some(key) => (self.api.plist.plist_dict_get_item)(self.list.0, key.as_ptr()),
                None => self.list.0,
            };
            if !value.is_null() {
                (self.api.plist.plist_get_string_val)(value, &mut text);
            }
        }
        let text = Owned::new(text.cast(), Free::Plain(self.api.plist.plist_mem_free))?;
        // SAFETY: the library gave a terminated string.
        let text = unsafe { CStr::from_ptr(text.0.cast()) };
        Some(text.to_string_lossy().trim().to_owned()).filter(|text| !text.is_empty())
    }

    fn data(&self, key: &CStr) -> Option<Vec<u8>> {
        self.api.bytes(usize::MAX, |data, size| {
            // SAFETY: as above.
            unsafe {
                let value = (self.api.plist.plist_dict_get_item)(self.list.0, key.as_ptr());
                if !value.is_null() {
                    (self.api.plist.plist_get_data_val)(value, data, size);
                }
            }
            0
        })
    }
}

/// A device that is connected. Each connection is used by one thread.
pub(super) struct Device {
    api: &'static Api,
    device: Owned,
}

impl Device {
    /// Starts a session with a device that trusts this computer.
    pub(super) fn session(&self) -> Option<Session<'_>> {
        let mobile = &self.api.mobile;
        let client = self.api.owned(mobile.lockdownd_client_free, |client| {
            // SAFETY: the device is live.
            unsafe {
                (mobile.lockdownd_client_new_with_handshake)(self.device.0, client, LABEL.as_ptr())
            }
        })?;
        Some(Session {
            device: self,
            client,
        })
    }

    /// Has the device ask its owner whether to trust this computer.
    pub(super) fn pair(&self) -> bool {
        let mobile = &self.api.mobile;
        let client = self.api.owned(mobile.lockdownd_client_free, |client| {
            // SAFETY: the device is live.
            unsafe { (mobile.lockdownd_client_new)(self.device.0, client, LABEL.as_ptr()) }
        });
        // SAFETY: the client is live. Without a record, the library makes one.
        client.is_some_and(|client| unsafe {
            (mobile.lockdownd_pair)(client.0, ptr::null_mut());
            true
        })
    }

    /// The apps from the store, as a property list.
    pub(super) fn apps(&self) -> Option<String> {
        const WANTED: [&CStr; 8] = [
            c"CFBundleIdentifier",
            c"CFBundleDisplayName",
            c"CFBundleName",
            c"CFBundleShortVersionString",
            c"CFBundleVersion",
            c"StaticDiskUsage",
            c"DynamicDiskUsage",
            c"UIFileSharingEnabled",
        ];
        let (mobile, plist) = (&self.api.mobile, &self.api.plist);
        let client = self.api.owned(mobile.instproxy_client_free, |client| {
            // SAFETY: the device is live.
            unsafe {
                (mobile.instproxy_client_start_service)(self.device.0, client, LABEL.as_ptr())
            }
        })?;
        let options = self.api.dictionary(&[(c"ApplicationType", c"User")])?;
        // SAFETY: the names are terminated, and the options take over the array with all in it.
        unsafe {
            let wanted = (plist.plist_new_array)();
            for name in WANTED {
                let name = (plist.plist_new_string)(name.as_ptr());
                (plist.plist_array_append_item)(wanted, name);
            }
            let key = c"ReturnAttributes".as_ptr();
            (plist.plist_dict_set_item)(options.list.0, key, wanted);
        }
        let apps = self.api.list(|apps| {
            // SAFETY: the client and the options are live.
            unsafe { (mobile.instproxy_browse)(client.0, options.list.0, apps) }
        });
        apps.map(|apps| apps.xml())
    }

    /// The home screen, for its pictures.
    pub(super) fn home_screen(&self) -> Option<HomeScreen<'_>> {
        let mobile = &self.api.mobile;
        let client = self.api.owned(mobile.sbservices_client_free, |client| {
            // SAFETY: the device is live.
            unsafe {
                (mobile.sbservices_client_start_service)(self.device.0, client, LABEL.as_ptr())
            }
        })?;
        Some(HomeScreen {
            device: self,
            client,
        })
    }

    /// The device's media folder.
    pub(super) fn media(&self) -> Option<Folder> {
        let afc = self.api.afc;
        let client = self.api.owned(afc.afc_client_free, |client| {
            // SAFETY: the device is live.
            unsafe { (afc.afc_client_start_service)(self.device.0, client, LABEL.as_ptr()) }
        })?;
        Some(Folder {
            afc,
            client,
            _device: None,
        })
    }

    /// The documents an app shares, which are in `/Documents`. `None` for an app that does not, or
    /// when the device is locked.
    pub(super) fn documents(self, app: &str) -> Option<Folder> {
        let mobile = &self.api.mobile;
        let app = CString::new(app).ok()?;
        let house = self.api.owned(mobile.house_arrest_client_free, |client| {
            // SAFETY: the device is live.
            unsafe {
                (mobile.house_arrest_client_start_service)(self.device.0, client, LABEL.as_ptr())
            }
        })?;
        // SAFETY: the client is live, and both strings are terminated.
        let sent = unsafe {
            (mobile.house_arrest_send_command)(house.0, c"VendDocuments".as_ptr(), app.as_ptr())
        };
        if sent != 0 {
            return None;
        }
        // SAFETY: as above.
        let list = |list| unsafe { (mobile.house_arrest_get_result)(house.0, list) };
        let answer = self.api.list(list)?.text(Some(c"Status"))?;
        if answer != "Complete" {
            return None;
        }
        let client = self.api.owned(self.api.afc.afc_client_free, |client| {
            // SAFETY: as above.
            unsafe { (mobile.afc_client_new_from_house_arrest_client)(house.0, client) }
        })?;
        Some(Folder {
            afc: self.api.afc,
            client,
            _device: Some((house, self.device)),
        })
    }
}

/// A session with a device's `lockdownd`, which knows its settings and starts its services.
pub(super) struct Session<'a> {
    device: &'a Device,
    client: Owned,
}

/// What `lockdownd` says about a service it started.
#[repr(C)]
struct ServiceDescriptor {
    port: u16,
    ssl_enabled: u8,
    identifier: *mut c_char,
}

impl Session<'_> {
    fn value(&self, domain: Option<&CStr>, key: Option<&CStr>) -> Option<List> {
        let text = |text: Option<&CStr>| text.map_or(ptr::null(), CStr::as_ptr);
        self.device.api.list(|value| {
            let get = self.device.api.mobile.lockdownd_get_value;
            // SAFETY: the client is live, and each string null or terminated.
            unsafe { get(self.client.0, text(domain), text(key), value) }
        })
    }

    /// A setting that is a text, such as `ProductVersion`.
    pub(super) fn text(&self, key: &CStr) -> Option<String> {
        self.value(None, Some(key))?.text(None)
    }

    /// Everything of a kind, as a property list.
    pub(super) fn domain(&self, domain: &CStr) -> Option<String> {
        self.value(Some(domain), None).map(|value| value.xml())
    }

    pub(super) fn set_text(&self, key: &CStr, text: &str) -> bool {
        let api = self.device.api;
        let Ok(text) = CString::new(text) else {
            return false;
        };
        // SAFETY: the client is live, the strings terminated, and the value is taken over.
        unsafe {
            let value = (api.plist.plist_new_string)(text.as_ptr());
            let set = api.mobile.lockdownd_set_value;
            !value.is_null() && set(self.client.0, ptr::null(), key.as_ptr(), value) == 0
        }
    }

    fn service(&self, name: &CStr) -> Option<Owned> {
        let mobile = &self.device.api.mobile;
        let free = mobile.lockdownd_service_descriptor_free;
        self.device.api.owned(free, |service| {
            // SAFETY: the client is live, and the name terminated.
            unsafe { (mobile.lockdownd_start_service)(self.client.0, name.as_ptr(), service) }
        })
    }

    /// Connects to a service that is not one of the library's own.
    pub(super) fn connect(&self, name: &CStr) -> Option<Connection> {
        let mobile = &self.device.api.mobile;
        let service = self.service(name)?;
        // SAFETY: a descriptor starts so.
        let service = unsafe { &*service.0.cast::<ServiceDescriptor>() };
        let connection = self
            .device
            .api
            .owned(mobile.idevice_disconnect, |connection| {
                // SAFETY: the device is live.
                unsafe { (mobile.idevice_connect)(self.device.device.0, service.port, connection) }
            })?;
        // SAFETY: the connection is live.
        let is_open = service.ssl_enabled == 0
            || unsafe { (mobile.idevice_connection_enable_ssl)(connection.0) } == 0;
        is_open.then_some(Connection {
            api: self.device.api,
            connection,
        })
    }

    /// The wallpaper of the lock screen as it is shown, with the clock on it, as a PNG.
    pub(super) fn lock_screen(&self) -> Option<Vec<u8>> {
        const TIMEOUT_MS: c_uint = 10_000;
        let api = self.device.api;
        let mobile = &api.mobile;
        let service = self.service(c"com.apple.springboardservices")?;
        let client = api.owned(mobile.property_list_service_client_free, |client| {
            // SAFETY: the device and the descriptor are live.
            unsafe {
                (mobile.property_list_service_client_new)(self.device.device.0, service.0, client)
            }
        })?;
        let request = api.dictionary(&[
            (c"command", c"getWallpaperPreviewImage"),
            (c"wallpaperName", c"lockscreen"),
        ])?;
        let send = mobile.property_list_service_send_binary_plist;
        // SAFETY: the client and the request are live.
        if unsafe { send(client.0, request.list.0) } != 0 {
            return None;
        }
        let answer = api.list(|answer| {
            let receive = mobile.property_list_service_receive_plist_with_timeout;
            // SAFETY: the client is live.
            unsafe { receive(client.0, answer, TIMEOUT_MS) }
        })?;
        answer.data(c"pngData")
    }
}

/// A connection to a service, which is only listened to.
pub(super) struct Connection {
    api: &'static Api,
    connection: Owned,
}

impl Connection {
    /// The next message: its `Command`, and all of it as a property list.
    pub(super) fn message(&self) -> Option<(Option<String>, String)> {
        const MOST_BYTES: usize = 16 * 1024 * 1024;
        let mut length = [0; 4];
        self.receive(&mut length)?;
        let length = u32::from_le_bytes(length) as usize;
        if length == 0 || length > MOST_BYTES {
            return None;
        }
        let mut message = vec![0; length];
        self.receive(&mut message)?;
        let message = self.api.read_list(&message)?;
        Some((message.text(Some(c"Command")), message.xml()))
    }

    fn receive(&self, buffer: &mut [u8]) -> Option<()> {
        const TIMEOUT_MS: c_uint = 2_000;
        let mut received = 0;
        while received < buffer.len() {
            let rest = &mut buffer[received..];
            let mut count = 0;
            // SAFETY: the connection is live, and the rest of the buffer as long as is said.
            let failed = unsafe {
                (self.api.mobile.idevice_connection_receive_timeout)(
                    self.connection.0,
                    rest.as_mut_ptr().cast(),
                    u32::try_from(rest.len()).ok()?,
                    &mut count,
                    TIMEOUT_MS,
                )
            };
            if failed != 0 || count == 0 {
                return None;
            }
            received += count as usize;
        }
        Some(())
    }
}

/// The part of iOS that draws the home screen.
pub(super) struct HomeScreen<'a> {
    device: &'a Device,
    client: Owned,
}

impl HomeScreen<'_> {
    /// The icon of an app, as a PNG.
    pub(super) fn icon(&self, app: &str) -> Option<Vec<u8>> {
        const MOST_BYTES: usize = 4 * 1024 * 1024;
        let app = CString::new(app).ok()?;
        self.device.api.bytes(MOST_BYTES, |png, size| {
            let get = self.device.api.mobile.sbservices_get_icon_pngdata;
            // SAFETY: the client is live, and the name terminated.
            unsafe { get(self.client.0, app.as_ptr(), png, size) }
        })
    }

    /// Its wallpaper, as a PNG. iOS 16 and later do not give it.
    pub(super) fn wallpaper(&self) -> Option<Vec<u8>> {
        let mobile = &self.device.api.mobile;
        self.device.api.bytes(usize::MAX, |png, size| {
            // SAFETY: the client is live.
            unsafe {
                (mobile.sbservices_get_home_screen_wallpaper_pngdata)(self.client.0, png, size)
            }
        })
    }
}

/// A folder of a device, with all that is in it.
pub(super) struct Folder {
    afc: Afc,
    client: Owned,
    /// What it was made from, freed after it.
    _device: Option<(Owned, Owned)>,
}

/// How a file is opened, as AFC numbers the ways.
#[derive(Clone, Copy)]
pub(super) enum Mode {
    Read = 1,
    /// Makes the file, or empties it.
    Write = 3,
}

impl Folder {
    /// A list of texts from `make`, which gives 0.
    fn texts(&self, make: impl FnOnce(*mut *mut *mut c_char) -> c_int) -> Option<Vec<String>> {
        let mut list = ptr::null_mut();
        let made = make(&mut list) == 0;
        if list.is_null() {
            return None;
        }
        let mut texts = Vec::new();
        // SAFETY: the library made an array of terminated strings that ends with a null.
        unsafe {
            for index in 0.. {
                let text = *list.add(index);
                if text.is_null() {
                    break;
                }
                texts.push(CStr::from_ptr(text).to_string_lossy().into_owned());
            }
            (self.afc.afc_dictionary_free)(list);
        }
        made.then_some(texts)
    }

    /// The names in a folder.
    pub(super) fn names(&self, path: &str) -> Option<Vec<String>> {
        let path = CString::new(path).ok()?;
        // SAFETY: the client is live, and the path terminated.
        let read =
            |names| unsafe { (self.afc.afc_read_directory)(self.client.0, path.as_ptr(), names) };
        let mut names = self.texts(read)?;
        names.retain(|name| !matches!(name.as_str(), "" | "." | ".."));
        Some(names)
    }

    /// What is known of a file or folder, as names and values.
    pub(super) fn about(&self, path: &str) -> Option<Vec<(String, String)>> {
        let path = CString::new(path).ok()?;
        // SAFETY: as above.
        let read =
            |about| unsafe { (self.afc.afc_get_file_info)(self.client.0, path.as_ptr(), about) };
        let mut texts = self.texts(read)?.into_iter();
        Some(std::iter::from_fn(|| texts.next().zip(texts.next())).collect())
    }

    pub(super) fn open(&self, path: &str, mode: Mode) -> Option<OpenFile<'_>> {
        let path = CString::new(path).ok()?;
        let mut file = 0;
        // SAFETY: as above.
        let opened = unsafe {
            (self.afc.afc_file_open)(self.client.0, path.as_ptr(), mode as c_int, &mut file)
        };
        (opened == 0).then_some(OpenFile { folder: self, file })
    }

    /// Deletes a file, or a folder with all that is in it.
    pub(super) fn delete(&self, path: &str) -> bool {
        // SAFETY: as above.
        CString::new(path).is_ok_and(|path| unsafe {
            (self.afc.afc_remove_path_and_contents)(self.client.0, path.as_ptr()) == 0
        })
    }
}

/// A file that is open on a device.
pub(super) struct OpenFile<'a> {
    folder: &'a Folder,
    file: u64,
}

impl OpenFile<'_> {
    /// Fills some of the buffer, or none of it at the end of the file.
    pub(super) fn read(&self, buffer: &mut [u8]) -> Option<usize> {
        let mut count = 0;
        // SAFETY: the client is live, the file open, and the buffer as long as is said.
        let failed = unsafe {
            (self.folder.afc.afc_file_read)(
                self.folder.client.0,
                self.file,
                buffer.as_mut_ptr().cast(),
                u32::try_from(buffer.len()).ok()?,
                &mut count,
            )
        };
        (failed == 0).then_some(count as usize)
    }

    /// Writes all of the bytes.
    pub(super) fn write(&self, mut bytes: &[u8]) -> Option<()> {
        while !bytes.is_empty() {
            let mut count = 0;
            // SAFETY: as above.
            let failed = unsafe {
                (self.folder.afc.afc_file_write)(
                    self.folder.client.0,
                    self.file,
                    bytes.as_ptr().cast(),
                    u32::try_from(bytes.len()).ok()?,
                    &mut count,
                )
            };
            if failed != 0 || count == 0 {
                return None;
            }
            bytes = bytes.get(count as usize..)?;
        }
        Some(())
    }
}

impl Drop for OpenFile<'_> {
    fn drop(&mut self) {
        // SAFETY: the client is live, and the file is closed once.
        unsafe { (self.folder.afc.afc_file_close)(self.folder.client.0, self.file) };
    }
}

/// A device's files that are in a folder of this computer, for tests: the same calls, answered here.
#[cfg(test)]
pub(super) mod pretend {
    use std::fs::{self, File};
    use std::io::{Read, Write};

    use super::*;

    /// What a client is, here.
    struct Files {
        root: PathBuf,
        open: Vec<File>,
    }

    /// `path` on the device is `root` with `path` added.
    pub fn folder(root: &Path) -> Folder {
        let files = Box::new(Files {
            root: root.to_path_buf(),
            open: Vec::new(),
        });
        let afc = Afc {
            afc_client_start_service: start,
            afc_client_free: free,
            afc_read_directory: read_directory,
            afc_get_file_info: get_file_info,
            afc_dictionary_free: dictionary_free,
            afc_file_open: file_open,
            afc_file_read: file_read,
            afc_file_write: file_write,
            afc_file_close: file_close,
            afc_remove_path_and_contents: remove,
        };
        let client = Owned::new(Box::into_raw(files).cast(), Free::Checked(free));
        Folder {
            afc,
            client: client.expect("a client"),
            _device: None,
        }
    }

    // SAFETY: the client of every call is the box made above, no two calls overlap, and all other
    // pointers are what `Folder` gives, which these are here to test.

    unsafe fn at(client: Object, path: Text) -> PathBuf {
        // SAFETY: as above.
        unsafe {
            let path = CStr::from_ptr(path).to_str().expect("text");
            (*client.cast::<Files>()).root.join(&path[1..])
        }
    }

    /// Gives texts the way the library does.
    unsafe fn give(texts: Vec<String>, out: *mut *mut *mut c_char) -> c_int {
        let texts = texts.into_iter().map(|t| CString::new(t).expect("text"));
        let mut list: Vec<_> = texts.map(CString::into_raw).collect();
        list.push(ptr::null_mut());
        // SAFETY: as above.
        unsafe { *out = Box::into_raw(list.into_boxed_slice()).cast() };
        0
    }

    unsafe extern "C" fn start(_: Object, _: *mut Object, _: Text) -> c_int {
        1
    }

    unsafe extern "C" fn free(client: Object) -> c_int {
        // SAFETY: as above.
        let files = unsafe { Box::from_raw(client.cast::<Files>()) };
        drop(files);
        0
    }

    unsafe extern "C" fn read_directory(
        client: Object,
        path: Text,
        out: *mut *mut *mut c_char,
    ) -> c_int {
        // SAFETY: as above.
        let Ok(entries) = fs::read_dir(unsafe { at(client, path) }) else {
            return 1;
        };
        let names = entries.map(|e| e.expect("entry").file_name().into_string().expect("name"));
        let names = [".".to_owned(), "..".to_owned()].into_iter().chain(names);
        // SAFETY: as above.
        unsafe { give(names.collect(), out) }
    }

    unsafe extern "C" fn get_file_info(
        client: Object,
        path: Text,
        out: *mut *mut *mut c_char,
    ) -> c_int {
        // SAFETY: as above.
        let Ok(about) = fs::metadata(unsafe { at(client, path) }) else {
            return 1;
        };
        let kind = if about.is_dir() { "S_IFDIR" } else { "S_IFREG" };
        let about = [
            ("st_size", about.len().to_string()),
            ("st_ifmt", kind.to_owned()),
            ("st_mtime", "1700000000123456789".to_owned()),
        ];
        let about = about.into_iter().flat_map(|(n, v)| [n.to_owned(), v]);
        // SAFETY: as above.
        unsafe { give(about.collect(), out) }
    }

    unsafe extern "C" fn dictionary_free(list: *mut *mut c_char) -> c_int {
        // SAFETY: `give` made it, and it ends with a null.
        unsafe {
            let count = (0..).find(|i| (*list.add(*i)).is_null()).expect("an end") + 1;
            let list = Box::from_raw(ptr::slice_from_raw_parts_mut(list, count));
            for text in &list[..count - 1] {
                drop(CString::from_raw(*text));
            }
        }
        0
    }

    unsafe extern "C" fn file_open(
        client: Object,
        path: Text,
        mode: c_int,
        out: *mut u64,
    ) -> c_int {
        // SAFETY: as above.
        let (path, files) = unsafe { (at(client, path), &mut *client.cast::<Files>()) };
        let file = match mode {
            1 => File::open(path),
            3 => File::create(path),
            _ => return 2,
        };
        let Ok(file) = file else { return 1 };
        files.open.push(file);
        // SAFETY: as above.
        unsafe { *out = files.open.len() as u64 - 1 };
        0
    }

    unsafe extern "C" fn file_read(
        client: Object,
        file: u64,
        buffer: *mut c_char,
        size: u32,
        out: *mut u32,
    ) -> c_int {
        // SAFETY: as above.
        unsafe {
            let buffer = std::slice::from_raw_parts_mut(buffer.cast::<u8>(), size as usize);
            let files = &mut *client.cast::<Files>();
            let count = files.open[file as usize].read(buffer);
            *out = count.expect("read") as u32;
        }
        0
    }

    /// Takes a few bytes at a time, as a device may.
    unsafe extern "C" fn file_write(
        client: Object,
        file: u64,
        bytes: *const c_char,
        size: u32,
        out: *mut u32,
    ) -> c_int {
        let size = size.min(700_000);
        // SAFETY: as above.
        unsafe {
            let bytes = std::slice::from_raw_parts(bytes.cast::<u8>(), size as usize);
            let files = &mut *client.cast::<Files>();
            files.open[file as usize].write_all(bytes).expect("write");
            *out = size;
        }
        0
    }

    unsafe extern "C" fn file_close(_: Object, _: u64) -> c_int {
        0
    }

    unsafe extern "C" fn remove(client: Object, path: Text) -> c_int {
        // SAFETY: as above.
        let path = unsafe { at(client, path) };
        let removed = if path.is_dir() {
            fs::remove_dir_all(path)
        } else {
            fs::remove_file(path)
        };
        c_int::from(removed.is_err())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_short_identifier_gets_its_dash() {
        assert_eq!(
            with_dash(" 000080270011223344556677 "),
            "00008027-0011223344556677"
        );
        assert_eq!(
            with_dash("00008027-0011223344556677"),
            "00008027-0011223344556677"
        );
        let long = "0123456789abcdef0123456789abcdef01234567";
        assert_eq!(with_dash(long), long);
    }

    /// The libraries the player ships with have every function that is used.
    #[cfg(windows)]
    #[test]
    fn the_libraries_load() {
        let system = if cfg!(target_arch = "aarch64") {
            "win-arm64"
        } else {
            "win-x64"
        };
        let folder = Path::new(env!("CARGO_MANIFEST_DIR"))
            .join("../../extensions/device-support/Native")
            .join(system);
        let api = Api::load(&folder.canonicalize().expect("folder")).expect("libraries");
        let list = api.dictionary(&[(c"Status", c" Complete ")]).expect("list");
        assert_eq!(list.text(Some(c"Status")).as_deref(), Some("Complete"));
        assert_eq!((list.text(None), list.text(Some(c"No"))), (None, None));
        assert_eq!(list.data(c"Status"), None);
        assert!(list.xml().contains("<key>Status</key>"));
        assert!(Api::load(Path::new("nowhere")).is_none());
    }
}
