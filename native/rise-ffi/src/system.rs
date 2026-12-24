//! What the core needs of the operating system itself, where the platform's shell does not have to
//! do it.

#[cfg(not(windows))]
use rise_http::ProxyScript;

/// Encrypts a secret so that only this user on this computer can read it back. Only on Windows,
/// with its data protection; `None` elsewhere, and when it fails.
#[cfg(not(windows))]
pub fn protect(_plain: &[u8]) -> Option<Vec<u8>> {
    None
}

#[cfg(not(windows))]
pub fn unprotect(_secret: &[u8]) -> Option<Vec<u8>> {
    None
}

/// Set when the system's settings leave the choice of a proxy to a script. The other settings are
/// known to the HTTP client.
#[cfg(not(windows))]
pub fn proxy_script() -> Option<ProxyScript> {
    None
}

#[cfg(windows)]
pub use on_windows::{protect, proxy_script, unprotect};

#[cfg(windows)]
mod on_windows {
    use std::collections::HashMap;
    use std::ffi::c_void;
    use std::sync::{Arc, Mutex};
    use std::time::{Duration, Instant};

    use windows::core::{w, HSTRING, PCWSTR, PWSTR};
    use windows::Win32::Foundation::{GlobalFree, LocalFree, BOOL, HGLOBAL, HLOCAL};
    use windows::Win32::Networking::WinHttp::{
        WinHttpCloseHandle, WinHttpGetIEProxyConfigForCurrentUser, WinHttpGetProxyForUrl,
        WinHttpOpen, WinHttpSetTimeouts, WINHTTP_ACCESS_TYPE_NO_PROXY,
        WINHTTP_AUTOPROXY_CONFIG_URL, WINHTTP_AUTOPROXY_OPTIONS,
        WINHTTP_CURRENT_USER_IE_PROXY_CONFIG, WINHTTP_PROXY_INFO,
    };
    use windows::Win32::Security::Cryptography::{
        CryptProtectData, CryptUnprotectData, CRYPTPROTECT_UI_FORBIDDEN, CRYPT_INTEGER_BLOB,
    };

    use rise_http::ProxyScript;

    use crate::abi::lock;

    /// Ties what is encrypted to this app, so that another program of the same user cannot simply
    /// have Windows decrypt it. Saved sign-ins can only be read with this value.
    const ENTROPY: &[u8] = b"RiseMediaPlayer.Secrets.v1";
    /// A proxy script is seldom changed while the app runs, and asking it is slow.
    const PROXY_KEPT: Duration = Duration::from_secs(600);

    fn blob(bytes: &[u8]) -> Option<CRYPT_INTEGER_BLOB> {
        Some(CRYPT_INTEGER_BLOB {
            cbData: bytes.len().try_into().ok()?,
            // Windows only reads it.
            pbData: bytes.as_ptr().cast_mut(),
        })
    }

    fn take(out: CRYPT_INTEGER_BLOB) -> Vec<u8> {
        // SAFETY: Windows allocated `cbData` bytes there for the caller, who frees them.
        unsafe {
            let bytes = std::slice::from_raw_parts(out.pbData, out.cbData as usize).to_vec();
            LocalFree(HLOCAL(out.pbData.cast::<c_void>()));
            bytes
        }
    }

    /// Encrypts a secret so that only this user on this computer can read it back.
    pub fn protect(plain: &[u8]) -> Option<Vec<u8>> {
        let (plain, entropy) = (blob(plain)?, blob(ENTROPY)?);
        let mut out = CRYPT_INTEGER_BLOB::default();
        // SAFETY: the blobs outlive the call.
        unsafe {
            CryptProtectData(
                &plain,
                PCWSTR::null(),
                Some(&entropy),
                None,
                None,
                CRYPTPROTECT_UI_FORBIDDEN,
                &mut out,
            )
        }
        .ok()?;
        Some(take(out))
    }

    /// `None` when it was not encrypted by this user on this computer, or was altered.
    pub fn unprotect(secret: &[u8]) -> Option<Vec<u8>> {
        let (secret, entropy) = (blob(secret)?, blob(ENTROPY)?);
        let mut out = CRYPT_INTEGER_BLOB::default();
        // SAFETY: as above.
        unsafe {
            CryptUnprotectData(
                &secret,
                None,
                Some(&entropy),
                None,
                None,
                CRYPTPROTECT_UI_FORBIDDEN,
                &mut out,
            )
        }
        .ok()?;
        Some(take(out))
    }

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

    /// Set when the user's settings name a proxy script. The other settings are known to the HTTP
    /// client.
    pub fn proxy_script() -> Option<ProxyScript> {
        let mut settings = WINHTTP_CURRENT_USER_IE_PROXY_CONFIG::default();
        // SAFETY: `settings` is writable.
        unsafe { WinHttpGetIEProxyConfigForCurrentUser(&mut settings) }.ok()?;
        text(settings.lpszProxy);
        text(settings.lpszProxyBypass);
        Some(ask_script(text(settings.lpszAutoConfigUrl)?))
    }

    fn ask_script(script: String) -> ProxyScript {
        type Known = HashMap<String, (Instant, Option<url::Url>)>;
        let known = Mutex::<Known>::default();
        Arc::new(move |url| {
            let origin = url.origin().ascii_serialization();
            let mut known = lock(&known);
            if let Some((since, proxy)) = known.get(&origin) {
                if since.elapsed() < PROXY_KEPT {
                    return proxy.clone();
                }
            }
            let proxy = proxy_for(&script, &origin).and_then(|list| first_proxy(&list));
            known.insert(origin, (Instant::now(), proxy.clone()));
            proxy
        })
    }

    /// The proxies the script gives for an address; `None` when it is asked directly.
    pub(super) fn proxy_for(script: &str, address: &str) -> Option<String> {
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

    /// The first of a list such as `proxy.example:8080;other:3128`, or `http=a:1;https=b:2`.
    pub(super) fn first_proxy(list: &str) -> Option<url::Url> {
        let first = list.split([';', ' ']).find(|part| !part.is_empty())?;
        let place = first.rsplit('=').next().unwrap_or(first);
        let whole = if place.contains("://") {
            place.to_owned()
        } else {
            format!("http://{place}")
        };
        url::Url::parse(&whole).ok()
    }
}

#[cfg(all(test, windows))]
mod tests {
    use std::io::{Read, Write};
    use std::net::TcpListener;

    use super::on_windows::{first_proxy, proxy_for};
    use super::{protect, unprotect};

    #[test]
    fn a_secret_can_be_read_back_but_not_an_altered_one() {
        let secret = protect("tökens".as_bytes()).expect("encrypted");
        assert!(!secret.windows(4).any(|part| part == b"kens"));
        assert_eq!(unprotect(&secret).as_deref(), Some("tökens".as_bytes()));
        let mut altered = secret;
        let last = altered.len() - 1;
        altered[last] ^= 1;
        assert_eq!(unprotect(&altered), None);
        assert_eq!(unprotect(b"plain"), None);
    }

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
        let outside = proxy_for(&script, "https://outside.example").expect("a proxy");
        let proxy = first_proxy(&outside).expect("an address");
        assert_eq!(proxy.as_str(), "http://proxy.example:8080/");
        assert_eq!(proxy_for(&script, "https://inside.example"), None);
    }
}
