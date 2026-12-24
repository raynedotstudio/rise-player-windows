//! Windows names a script, and runs it too.

use std::ffi::c_void;

use windows::core::{w, HSTRING, PCWSTR, PWSTR};
use windows::Win32::Foundation::{GlobalFree, BOOL, HGLOBAL};
use windows::Win32::Networking::WinHttp::{
    WinHttpCloseHandle, WinHttpGetIEProxyConfigForCurrentUser, WinHttpGetProxyForUrl, WinHttpOpen,
    WinHttpSetTimeouts, WINHTTP_ACCESS_TYPE_NO_PROXY, WINHTTP_AUTOPROXY_CONFIG_URL,
    WINHTTP_AUTOPROXY_OPTIONS, WINHTTP_CURRENT_USER_IE_PROXY_CONFIG, WINHTTP_PROXY_INFO,
};

/// The text WinHTTP allocated, which is freed.
fn text(value: PWSTR) -> Option<String> {
    if value.is_null() {
        return None;
    }
    // SAFETY: WinHTTP gave a terminated string, for the caller to free.
    unsafe {
        let text = value.to_string().ok();
        let _ = GlobalFree(HGLOBAL(value.0.cast::<c_void>()));
        text.filter(|text| !text.is_empty())
    }
}

pub fn script() -> Option<String> {
    let mut settings = WINHTTP_CURRENT_USER_IE_PROXY_CONFIG::default();
    // SAFETY: `settings` is writable.
    unsafe { WinHttpGetIEProxyConfigForCurrentUser(&mut settings) }.ok()?;
    text(settings.lpszProxy);
    text(settings.lpszProxyBypass);
    text(settings.lpszAutoConfigUrl)
}

/// The proxies the script gives for an address; `None` when it is asked directly.
pub fn proxies_for(script: &str, address: &str) -> Option<String> {
    let (script, address) = (HSTRING::from(script), HSTRING::from(address));
    let mut options = WINHTTP_AUTOPROXY_OPTIONS {
        dwFlags: WINHTTP_AUTOPROXY_CONFIG_URL,
        lpszAutoConfigUrl: PCWSTR(script.as_ptr()),
        fAutoLogonIfChallenged: BOOL::from(false),
        ..Default::default()
    };
    let mut found = WINHTTP_PROXY_INFO::default();
    // SAFETY: every string outlives the calls, and the session is closed once.
    unsafe {
        let session = WinHttpOpen(
            w!("Rise"),
            WINHTTP_ACCESS_TYPE_NO_PROXY,
            PCWSTR::null(),
            PCWSTR::null(),
            0,
        );
        if session.is_null() {
            return None;
        }
        let _ = WinHttpSetTimeouts(session, 3000, 3000, 3000, 3000);
        let answer = WinHttpGetProxyForUrl(session, &address, &mut options, &mut found);
        let _ = WinHttpCloseHandle(session);
        answer.ok()?;
    }
    text(found.lpszProxyBypass);
    text(found.lpszProxy)
}

#[cfg(test)]
mod tests {
    use std::io::{Read, Write};
    use std::net::TcpListener;

    use super::*;

    #[test]
    fn a_proxy_script_is_asked() {
        let server = TcpListener::bind("127.0.0.1:0").expect("a port");
        let script = format!("http://{}/proxy.pac", server.local_addr().expect("address"));
        std::thread::spawn(move || {
            for stream in server.incoming() {
                let mut stream = stream.expect("a connection");
                let _ = stream.read(&mut [0; 2048]);
                let body = "function FindProxyForURL(url, host) { return host == 'inside.example' ? 'DIRECT' : 'PROXY proxy.example:8080; DIRECT'; }";
                let head = format!("HTTP/1.1 200 OK\r\nContent-Type: application/x-ns-proxy-autoconfig\r\nConnection: close\r\nContent-Length: {}\r\n\r\n", body.len());
                let _ = stream.write_all((head + body).as_bytes());
            }
        });
        let outside = proxies_for(&script, "https://outside.example").expect("a proxy");
        assert!(outside.starts_with("proxy.example:8080"), "{outside}");
        assert_eq!(proxies_for(&script, "https://inside.example"), None);
    }
}
