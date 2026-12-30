//! Windows 11 only has items of packaged apps in the short menu, and asks a COM object for them.

use std::cell::Cell;
use std::ffi::c_void;
use std::path::Path;
use std::sync::Arc;
use std::time::{Duration, Instant};

use windows::core::{implement, IUnknown, Interface, Result, GUID, HRESULT, HSTRING, PWSTR};
use windows::Win32::Foundation::{
    BOOL, CLASS_E_NOAGGREGATION, E_FAIL, E_NOTIMPL, E_POINTER, S_FALSE, S_OK,
};
use windows::Win32::System::Com::{
    CoInitializeEx, CoRegisterClassObject, CoRevokeClassObject, CoTaskMemFree, CoUninitialize,
    IBindCtx, IClassFactory, IClassFactory_Impl, CLSCTX_LOCAL_SERVER, COINIT_APARTMENTTHREADED,
    REGCLS_MULTIPLEUSE,
};
use windows::Win32::UI::Shell::{
    IEnumExplorerCommand, IEnumExplorerCommand_Impl, IExplorerCommand, IExplorerCommand_Impl,
    IShellItemArray, SHStrDupW, ECF_DEFAULT, ECF_HASSUBCOMMANDS, ECS_ENABLED, ECS_HIDDEN,
    SIGDN_FILESYSPATH,
};
use windows::Win32::UI::WindowsAndMessaging::{
    DispatchMessageW, MsgWaitForMultipleObjects, PeekMessageW, TranslateMessage, MSG, PM_REMOVE,
    QS_ALLINPUT, WM_QUIT,
};

use super::{Item, Menu, TITLE};

/// As in the package's manifest.
const SERVER: GUID = GUID::from_u128(0x7E6A4C2B_9D31_4F8B_A1E2_8C4D5F6A7B80);
const WHOLE_MENU: GUID = GUID::from_u128(0x8B2E1F40_3C7A_4D5E_9F12_6A3B4C5D6E7F);
const PATIENCE: Duration = Duration::from_secs(15);
const LOOK_AGAIN_AFTER: u32 = 1000;

thread_local! {
    /// When something was last asked. All of it is asked on the thread that serves.
    static ASKED: Cell<Option<Instant>> = const { Cell::new(None) };
}

fn note_that_it_was_asked() {
    ASKED.set(Some(Instant::now()));
}

struct Known {
    menu: Menu,
    is_media: fn(&str) -> bool,
}

pub(super) fn serve(menu: Menu, is_media: fn(&str) -> bool) -> Result<()> {
    let known = Arc::new(Known { menu, is_media });
    // SAFETY: plain calls. What is registered is taken back on this thread before COM is let go of.
    unsafe {
        CoInitializeEx(None, COINIT_APARTMENTTHREADED).ok()?;
        let factory: IClassFactory = Factory(known).into();
        let registered =
            CoRegisterClassObject(&SERVER, &factory, CLSCTX_LOCAL_SERVER, REGCLS_MULTIPLEUSE);
        if let Ok(number) = registered {
            note_that_it_was_asked();
            answer_while_asked();
            let _ = CoRevokeClassObject(number);
        }
        drop(factory);
        CoUninitialize();
        registered.map(drop)
    }
}

fn answer_while_asked() {
    let is_waited_for = || ASKED.get().is_some_and(|asked| asked.elapsed() < PATIENCE);
    while is_waited_for() {
        let mut message = MSG::default();
        // SAFETY: there is room for the message, which is handled as it came.
        unsafe {
            while PeekMessageW(&mut message, None, 0, 0, PM_REMOVE).as_bool() {
                if message.message == WM_QUIT {
                    return;
                }
                let _ = TranslateMessage(&message);
                DispatchMessageW(&message);
            }
            MsgWaitForMultipleObjects(None, false, LOOK_AGAIN_AFTER, QS_ALLINPUT);
        }
    }
}

/// A text that Windows lets go of.
fn given(text: &str) -> Result<PWSTR> {
    // SAFETY: the text lives through the call.
    unsafe { SHStrDupW(&HSTRING::from(text)) }
}

fn first_file(items: Option<&IShellItemArray>) -> Option<String> {
    // SAFETY: plain calls, and the text they give is let go of once.
    unsafe {
        let items = items?;
        if items.GetCount().ok()? == 0 {
            return None;
        }
        let path = items
            .GetItemAt(0)
            .ok()?
            .GetDisplayName(SIGDN_FILESYSPATH)
            .ok()?;
        let text = path.to_string().ok();
        CoTaskMemFree(Some(path.0.cast_const().cast()));
        text.filter(|text| !text.is_empty())
    }
}

#[implement(IClassFactory)]
struct Factory(Arc<Known>);

impl IClassFactory_Impl for Factory_Impl {
    fn CreateInstance(
        &self,
        outer: Option<&IUnknown>,
        kind: *const GUID,
        out: *mut *mut c_void,
    ) -> Result<()> {
        note_that_it_was_asked();
        if out.is_null() || kind.is_null() {
            return Err(E_POINTER.into());
        }
        // SAFETY: neither is null, and COM answers for them.
        unsafe {
            *out = std::ptr::null_mut();
            if outer.is_some() {
                return Err(CLASS_E_NOAGGREGATION.into());
            }
            let command: IExplorerCommand = Whole(Arc::clone(&self.0)).into();
            command.query(kind, out).ok()
        }
    }

    fn LockServer(&self, _: BOOL) -> Result<()> {
        Ok(())
    }
}

/// The item that the others are gathered under.
#[implement(IExplorerCommand)]
struct Whole(Arc<Known>);

impl IExplorerCommand_Impl for Whole_Impl {
    fn GetTitle(&self, _: Option<&IShellItemArray>) -> Result<PWSTR> {
        note_that_it_was_asked();
        given(TITLE)
    }

    fn GetIcon(&self, _: Option<&IShellItemArray>) -> Result<PWSTR> {
        given(&format!("{},0", self.0.menu.icon))
    }

    fn GetToolTip(&self, _: Option<&IShellItemArray>) -> Result<PWSTR> {
        Err(E_NOTIMPL.into())
    }

    fn GetCanonicalName(&self) -> Result<GUID> {
        Ok(WHOLE_MENU)
    }

    fn GetState(&self, items: Option<&IShellItemArray>, _: BOOL) -> Result<u32> {
        note_that_it_was_asked();
        let is_shown = self.0.menu.has_items()
            && first_file(items)
                .is_some_and(|path| (self.0.is_media)(&path) && Path::new(&path).is_file());
        Ok(if is_shown {
            ECS_ENABLED.0
        } else {
            ECS_HIDDEN.0
        } as u32)
    }

    fn Invoke(&self, _: Option<&IShellItemArray>, _: Option<&IBindCtx>) -> Result<()> {
        Ok(())
    }

    fn GetFlags(&self) -> Result<u32> {
        Ok(ECF_HASSUBCOMMANDS.0 as u32)
    }

    fn EnumSubCommands(&self) -> Result<IEnumExplorerCommand> {
        note_that_it_was_asked();
        Ok(List {
            known: Arc::clone(&self.0),
            at: Cell::new(0),
        }
        .into())
    }
}

#[implement(IExplorerCommand)]
struct One {
    known: Arc<Known>,
    item: &'static Item,
}

impl IExplorerCommand_Impl for One_Impl {
    fn GetTitle(&self, _: Option<&IShellItemArray>) -> Result<PWSTR> {
        given(self.item.title)
    }

    fn GetIcon(&self, _: Option<&IShellItemArray>) -> Result<PWSTR> {
        Err(E_NOTIMPL.into())
    }

    fn GetToolTip(&self, _: Option<&IShellItemArray>) -> Result<PWSTR> {
        Err(E_NOTIMPL.into())
    }

    fn GetCanonicalName(&self) -> Result<GUID> {
        Ok(GUID::from_u128(self.item.id))
    }

    fn GetState(&self, _: Option<&IShellItemArray>, _: BOOL) -> Result<u32> {
        Ok(ECS_ENABLED.0 as u32)
    }

    fn Invoke(&self, items: Option<&IShellItemArray>, _: Option<&IBindCtx>) -> Result<()> {
        note_that_it_was_asked();
        let Some(path) = first_file(items) else {
            return Ok(());
        };
        let program = Path::new(&self.known.menu.program);
        let arguments = [self.item.mode.as_ref(), path.as_ref()];
        crate::shell::start_program(program, &arguments).map_err(|_| E_FAIL.into())
    }

    fn GetFlags(&self) -> Result<u32> {
        Ok(ECF_DEFAULT.0 as u32)
    }

    fn EnumSubCommands(&self) -> Result<IEnumExplorerCommand> {
        Err(E_NOTIMPL.into())
    }
}

#[implement(IEnumExplorerCommand)]
struct List {
    known: Arc<Known>,
    at: Cell<usize>,
}

impl List {
    fn after(&self, from: usize) -> impl Iterator<Item = &'static Item> {
        let there = self.known.menu.items().into_iter();
        there
            .filter_map(|(item, is_there)| is_there.then_some(item))
            .skip(from)
    }
}

impl IEnumExplorerCommand_Impl for List_Impl {
    fn Next(&self, most: u32, out: *mut Option<IExplorerCommand>, count: *mut u32) -> HRESULT {
        if out.is_null() {
            return E_POINTER;
        }
        let mut given = 0;
        for item in self.after(self.at.get()).take(most as usize) {
            let known = Arc::clone(&self.known);
            // SAFETY: the caller has room for as many as it asks for, which holds nothing yet.
            unsafe { out.add(given).write(Some(One { known, item }.into())) };
            given += 1;
        }
        self.at.set(self.at.get() + given);
        if !count.is_null() {
            // SAFETY: it is not null, and the caller answers for it.
            unsafe { *count = given as u32 };
        }
        if given == most as usize {
            S_OK
        } else {
            S_FALSE
        }
    }

    fn Skip(&self, count: u32) -> Result<()> {
        self.at.set(self.at.get().saturating_add(count as usize));
        if self.after(self.at.get()).next().is_some() {
            Ok(())
        } else {
            Err(S_FALSE.into())
        }
    }

    fn Reset(&self) -> Result<()> {
        self.at.set(0);
        Ok(())
    }

    fn Clone(&self) -> Result<IEnumExplorerCommand> {
        Ok(List {
            known: Arc::clone(&self.known),
            at: self.at.clone(),
        }
        .into())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use windows::Win32::UI::Shell::{
        IShellItem, SHCreateItemFromParsingName, SHCreateShellItemArrayFromShellItem,
    };

    fn text(given: Result<PWSTR>) -> String {
        let given = given.expect("a text");
        // SAFETY: it ends, and is let go of once.
        unsafe {
            let text = given.to_string().expect("text");
            CoTaskMemFree(Some(given.0.cast_const().cast()));
            text
        }
    }

    fn chosen(path: &Path) -> IShellItemArray {
        // SAFETY: plain calls.
        unsafe {
            let item: IShellItem =
                SHCreateItemFromParsingName(&HSTRING::from(path.as_os_str()), None).expect("item");
            SHCreateShellItemArrayFromShellItem(&item).expect("items")
        }
    }

    #[test]
    fn the_file_manager_is_told_what_there_is() {
        let menu = Menu {
            program: "rise.exe".into(),
            icon: "a.ico".into(),
            is_installed: true,
            is_shown: true,
            shows_properties: true,
            shows_convert: true,
        };
        let is_media = |path: &str| path.ends_with(".mp3");
        let song = std::env::temp_dir().join(format!("rise-menu-{}.mp3", std::process::id()));
        std::fs::write(&song, b"1").expect("a file");
        // SAFETY: plain calls on objects made here.
        unsafe {
            CoInitializeEx(None, COINIT_APARTMENTTHREADED)
                .ok()
                .expect("COM");
            let factory: IClassFactory = Factory(Arc::new(Known { menu, is_media })).into();
            let whole: IExplorerCommand = factory.CreateInstance(None).expect("the menu");
            assert_eq!(text(whole.GetTitle(None)), TITLE);
            assert_eq!(text(whole.GetIcon(None)), "a.ico,0");
            assert_eq!(
                whole.GetState(None, false).expect("a state"),
                ECS_HIDDEN.0 as u32
            );
            let state = |path: &Path| whole.GetState(&chosen(path), false).expect("a state");
            assert_eq!(state(&song), ECS_ENABLED.0 as u32);
            assert_eq!(state(&std::env::temp_dir()), ECS_HIDDEN.0 as u32);

            let list = whole.EnumSubCommands().expect("items");
            let mut items = [None, None];
            let mut count = 0;
            assert_eq!(list.Next(&mut items, Some(&mut count)), S_OK);
            assert_eq!(count, 2);
            let titles = items.map(|item| text(item.expect("an item").GetTitle(None)));
            assert_eq!(titles, ["Edit metadata (Properties)", "Scrape"]);
            let mut items = [None, None];
            let copy = list.Clone().expect("a copy");
            assert_eq!(copy.Next(&mut items, Some(&mut count)), S_FALSE);
            assert_eq!(count, 1);
            list.Reset().expect("the start");
            assert_eq!(list.Next(&mut items, Some(&mut count)), S_OK);
        }
        std::fs::remove_file(&song).expect("tidied up");
    }
}
