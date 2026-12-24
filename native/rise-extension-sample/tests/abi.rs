//! Drives the sample through the C ABI exactly as a player does, with a recording host.

use std::ffi::{c_char, c_void, CStr, CString};
use std::ptr;
use std::sync::Mutex;

use rise_extension::{RiseExtensionApi, RiseExtensionHost, RISE_EXTENSION_ABI_VERSION};
use rise_extension_sample::{rise_extension_entry, CURRENT_MEDIA, SHOW, SUMMARY};

#[derive(Debug, Default)]
struct Recorder {
    calls: Mutex<Vec<String>>,
}

impl Recorder {
    fn push(&self, call: String) {
        self.calls.lock().expect("recorder").push(call);
    }

    fn take(&self) -> Vec<String> {
        std::mem::take(&mut *self.calls.lock().expect("recorder"))
    }
}

/// # Safety
/// `context` is the test's `Recorder`; strings are null or NUL-terminated.
unsafe fn record(context: *mut c_void, parts: &[*const c_char]) {
    // SAFETY: the test passes its own `Recorder`, alive for the whole test.
    let recorder = unsafe { &*context.cast::<Recorder>() };
    let text: Vec<String> = parts
        .iter()
        .map(|&p| {
            if p.is_null() {
                "null".to_owned()
            } else {
                // SAFETY: caller contract.
                unsafe { CStr::from_ptr(p) }.to_string_lossy().into_owned()
            }
        })
        .collect();
    recorder.push(text.join(" "));
}

unsafe extern "C" fn raise(context: *mut c_void, name: *const c_char, payload: *const c_char) {
    // SAFETY: forwarded ABI contract.
    unsafe { record(context, &[c"raise".as_ptr(), name, payload]) };
}

unsafe extern "C" fn subscribe(context: *mut c_void, name: *const c_char) {
    // SAFETY: forwarded ABI contract.
    unsafe { record(context, &[c"subscribe".as_ptr(), name]) };
}

unsafe extern "C" fn handle(context: *mut c_void, name: *const c_char) {
    // SAFETY: forwarded ABI contract.
    unsafe { record(context, &[c"handle".as_ptr(), name]) };
}

unsafe extern "C" fn request(
    context: *mut c_void,
    name: *const c_char,
    payload: *const c_char,
    _token: u64,
) {
    // SAFETY: forwarded ABI contract.
    unsafe { record(context, &[c"request".as_ptr(), name, payload]) };
}

unsafe extern "C" fn add_menu_item(context: *mut c_void, item: *const c_char) {
    // SAFETY: forwarded ABI contract.
    unsafe { record(context, &[c"menu".as_ptr(), item]) };
}

unsafe extern "C" fn complete(context: *mut c_void, token: u64, result: *const c_char) {
    let token = CString::new(token.to_string()).expect("token");
    // SAFETY: forwarded ABI contract.
    unsafe { record(context, &[c"complete".as_ptr(), token.as_ptr(), result]) };
}

#[test]
fn the_sample_speaks_the_abi() {
    let recorder = Recorder::default();
    let folder = CString::new("C:\\data").expect("folder");
    let host = RiseExtensionHost {
        abi_version: RISE_EXTENSION_ABI_VERSION,
        context: ptr::from_ref(&recorder).cast_mut().cast(),
        data_folder: folder.as_ptr(),
        raise: Some(raise),
        subscribe: Some(subscribe),
        handle: Some(handle),
        request: Some(request),
        add_menu_item: Some(add_menu_item),
        complete: Some(complete),
    };

    // SAFETY: the entry returns a table that lives as long as the library.
    let api: &RiseExtensionApi = unsafe { &*rise_extension_entry() };
    assert_eq!(api.abi_version, RISE_EXTENSION_ABI_VERSION);
    let (create, invoke, on_event, destroy) = (
        api.create.expect("create"),
        api.invoke.expect("invoke"),
        api.on_event.expect("on_event"),
        api.destroy.expect("destroy"),
    );

    // SAFETY: the host table and recorder outlive the extension, destroyed at the end.
    unsafe {
        let wrong = RiseExtensionHost {
            abi_version: 99,
            ..host
        };
        assert!(
            create(&wrong).is_null(),
            "a different ABI version is refused"
        );

        let extension = create(&host);
        assert!(!extension.is_null());
        assert_eq!(
            recorder.take(),
            [
                format!("handle {SUMMARY}"),
                format!("handle {SHOW}"),
                format!("subscribe {CURRENT_MEDIA}"),
                r#"menu {"title":"Listening stats","command":"stats.show","glyph":"E9D9"}"#
                    .to_owned(),
                "raise stats.ready null".to_owned(),
            ]
        );

        let event = CString::new(CURRENT_MEDIA).expect("name");
        for media in [
            r#"{"path":"a.flac","artist":"Bo"}"#,
            r#"{"path":"a.flac","artist":"Bo"}"#,
            r#"{"path":"b.flac","artist":"Al"}"#,
            r#"{"path":"c.flac","artist":"Bo"}"#,
            "not json",
        ] {
            let payload = CString::new(media).expect("payload");
            on_event(extension, event.as_ptr(), payload.as_ptr());
        }

        let summary = CString::new(SUMMARY).expect("name");
        invoke(extension, summary.as_ptr(), ptr::null(), 7);
        let calls = recorder.take();
        let [call] = calls.as_slice() else {
            panic!("one completion, not {calls:?}");
        };
        let result = call.strip_prefix("complete 7 ").expect("completion");
        // Compared as values: the order of an object's members is not part of the ABI.
        assert_eq!(
            serde_json::from_str::<serde_json::Value>(result).expect("JSON"),
            serde_json::json!({
                "topArtists": [{"name": "Bo", "plays": 2}, {"name": "Al", "plays": 1}],
                "tracks": 3
            })
        );

        let show = CString::new(SHOW).expect("name");
        invoke(extension, show.as_ptr(), ptr::null(), 8);
        assert_eq!(
            recorder.take(),
            [
                r#"request host.showNotice {"message":"3 tracks played this session."}"#,
                "complete 8 null",
            ]
        );

        let unknown = CString::new("nobody.handles").expect("name");
        invoke(extension, unknown.as_ptr(), ptr::null(), 9);
        assert_eq!(recorder.take(), ["complete 9 null"]);

        destroy(extension);
    }
}
