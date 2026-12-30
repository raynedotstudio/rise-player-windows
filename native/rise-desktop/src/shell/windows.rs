use std::ffi::{OsStr, OsString};
use std::io;
use std::path::Path;
use windows::core::{w, HSTRING, PCWSTR, PWSTR};
use windows::Win32::Foundation::HWND;
use windows::Win32::UI::Shell::{
    AssocQueryStringW, ShellExecuteExW, ASSOCF_NONE, ASSOCSTR_FRIENDLYAPPNAME, SEE_MASK_FLAG_NO_UI,
    SEE_MASK_INVOKEIDLIST, SHELLEXECUTEINFOW,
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

pub fn reveal(path: &Path) -> io::Result<()> {
    run(OsStr::new("explorer.exe"), &quoted("/select,", path))
}

pub fn open_folder(path: &Path) -> io::Result<()> {
    run(OsStr::new("explorer.exe"), &quoted("", path))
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

pub fn default_app(_path: &Path, ending: &str) -> Option<String> {
    let ending = HSTRING::from(format!(".{ending}"));
    let ask = |into: PWSTR, length: &mut u32| {
        // SAFETY: There is room for `length` letters, or nowhere to write and only the length is asked.
        unsafe {
            AssocQueryStringW(
                ASSOCF_NONE,
                ASSOCSTR_FRIENDLYAPPNAME,
                PCWSTR(ending.as_ptr()),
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
