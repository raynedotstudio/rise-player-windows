use std::ffi::{OsStr, OsString};
use std::io;
use std::path::Path;
use windows::core::{w, HSTRING, PCWSTR, PWSTR};
use windows::Devices::Portable::StorageDevice;
use windows::System::Launcher;
use windows::Win32::Foundation::HWND;
use windows::Win32::UI::Shell::{
    AssocQueryStringW, ShellExecuteExW, ASSOCF, ASSOCF_INIT_IGNOREUNKNOWN, ASSOCF_IS_PROTOCOL,
    ASSOCF_NONE, ASSOCSTR_FRIENDLYAPPNAME, SEE_MASK_FLAG_NO_UI, SEE_MASK_INVOKEIDLIST,
    SHELLEXECUTEINFOW,
};
use windows::Win32::UI::WindowsAndMessaging::{SW_SHOW, SW_SHOWNORMAL};

fn quoted(before: &str, path: &Path) -> OsString {
    let mut all = OsString::from(before);
    all.push("\"");
    all.push(path);
    all.push("\"");
    all
}

fn run(program: &OsStr, arguments: &OsStr) -> io::Result<()> {
    let (program, arguments) = (HSTRING::from(program), HSTRING::from(arguments));
    let mut what = SHELLEXECUTEINFOW {
        cbSize: std::mem::size_of::<SHELLEXECUTEINFOW>() as u32,
        fMask: SEE_MASK_FLAG_NO_UI,
        lpFile: PCWSTR(program.as_ptr()),
        lpParameters: PCWSTR(arguments.as_ptr()),
        nShow: SW_SHOWNORMAL.0,
        ..Default::default()
    };
    // SAFETY: The size is filled in, and both texts outlive the call.
    Ok(unsafe { ShellExecuteExW(&mut what) }?)
}

pub fn start(program: &Path, arguments: &[&OsStr]) -> io::Result<()> {
    let mut all = OsString::new();
    for argument in arguments {
        all.push(quoted("", Path::new(argument)));
        all.push(" ");
    }
    run(program.as_os_str(), &all)
}

pub fn reveal(path: &Path) -> io::Result<()> {
    run(OsStr::new("explorer.exe"), &quoted("/select,", path))
}

pub fn open_folder(path: &Path) -> io::Result<()> {
    run(OsStr::new("explorer.exe"), &quoted("", path))
}

pub fn open_link(address: &str) -> io::Result<()> {
    run(OsStr::new(address), OsStr::new(""))
}

pub fn open_device(id: &str) -> io::Result<()> {
    let folder = StorageDevice::FromId(&HSTRING::from(id))?;
    if Launcher::LaunchFolderAsync(&folder)?.get()? {
        Ok(())
    } else {
        Err(io::ErrorKind::Other.into())
    }
}

pub fn open(path: &Path) -> io::Result<()> {
    run(path.as_os_str(), OsStr::new(""))
}

pub fn open_with(path: &Path) -> io::Result<()> {
    run(
        OsStr::new("rundll32.exe"),
        &quoted("shell32.dll,OpenAs_RunDLL ", path),
    )
}

pub fn properties(path: &Path, window: isize) -> io::Result<()> {
    let path = HSTRING::from(path.as_os_str());
    let mut what = SHELLEXECUTEINFOW {
        cbSize: std::mem::size_of::<SHELLEXECUTEINFOW>() as u32,
        fMask: SEE_MASK_INVOKEIDLIST,
        hwnd: HWND(window as *mut _),
        lpVerb: w!("properties"),
        lpFile: PCWSTR(path.as_ptr()),
        nShow: SW_SHOW.0,
        ..Default::default()
    };
    // SAFETY: The size is filled in, and the texts outlive the call.
    Ok(unsafe { ShellExecuteExW(&mut what) }?)
}

/// Without this Windows would offer to look for an app in its store.
pub fn can_open_link(_address: &str, scheme: &str) -> bool {
    app_for(scheme, ASSOCF_IS_PROTOCOL | ASSOCF_INIT_IGNOREUNKNOWN).is_some()
}

pub fn default_app(_path: &Path, ending: &str) -> Option<String> {
    app_for(&format!(".{ending}"), ASSOCF_NONE)
}

fn app_for(what: &str, how: ASSOCF) -> Option<String> {
    let what = HSTRING::from(what);
    let ask = |into: PWSTR, length: &mut u32| {
        // SAFETY: There is room for `length` letters, or nowhere to write and only the length is asked.
        unsafe {
            AssocQueryStringW(
                how,
                ASSOCSTR_FRIENDLYAPPNAME,
                PCWSTR(what.as_ptr()),
                PCWSTR::null(),
                into,
                length,
            )
        }
    };
    let mut length = 0;
    // It says how long it is in place of an answer, which counts as neither done nor failed.
    let _ = ask(PWSTR::null(), &mut length);
    let mut name = vec![0; length as usize];
    if name.is_empty() || ask(PWSTR(name.as_mut_ptr()), &mut length).is_err() {
        return None;
    }
    let end = name.iter().position(|&letter| letter == 0)?;
    String::from_utf16(&name[..end]).ok()
}
