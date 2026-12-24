//! What a proxy script says about each address.

use std::collections::HashMap;
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

use url::Url;

use crate::{lock, ProxyScript};

/// A proxy script is seldom changed while the app runs, and asking it is slow.
pub(crate) const KEPT: Duration = Duration::from_secs(600);

/// Asks a script for the proxy of each address, and remembers the answer. `ask` is given where an
/// address leads (`https://a.example`), and gives a list such as `PROXY proxy.example:8080; DIRECT`
/// or `proxy.example:8080;other:3128`, or nothing when no proxy is to be used.
pub fn ask_script(ask: impl Fn(&str) -> Option<String> + Send + Sync + 'static) -> ProxyScript {
    type Known = HashMap<String, (Instant, Option<Url>)>;
    let known = Mutex::<Known>::default();
    Arc::new(move |url| {
        let origin = url.origin().ascii_serialization();
        let mut known = lock(&known);
        if let Some((since, proxy)) = known.get(&origin) {
            if since.elapsed() < KEPT {
                return proxy.clone();
            }
        }
        let proxy = ask(&origin).and_then(|list| first_proxy(&list));
        known.insert(origin, (Instant::now(), proxy.clone()));
        proxy
    })
}

/// The first of a list that can be used, as an address. `None` when that is no proxy at all.
fn first_proxy(list: &str) -> Option<Url> {
    let parts = list.split(';').map(str::trim);
    for part in parts.filter(|part| !part.is_empty()) {
        let (kind, place) = part.split_once(char::is_whitespace).unwrap_or(("", part));
        let scheme = match kind.to_ascii_uppercase().as_str() {
            "" if place.eq_ignore_ascii_case("DIRECT") => return None,
            "" | "PROXY" | "HTTP" => "http",
            "HTTPS" => "https",
            // The proxy looks up the names, as browsers have it do.
            "SOCKS" | "SOCKS5" => "socks5h",
            "SOCKS4" => "socks4a",
            _ => continue,
        };
        // Windows may write `http=a:1`.
        let place = place.trim().rsplit('=').next().unwrap_or(place);
        let whole = if place.contains("://") {
            place.to_owned()
        } else {
            format!("{scheme}://{place}")
        };
        if let Ok(proxy) = Url::parse(&whole) {
            return Some(proxy);
        }
    }
    None
}

#[cfg(test)]
mod tests {
    use std::sync::atomic::{AtomicU32, Ordering};

    use super::*;

    #[test]
    fn the_first_proxy_that_can_be_used_is_taken() {
        for (list, wanted) in [
            ("PROXY a.example:8080; DIRECT", "http://a.example:8080/"),
            ("a.example:8080;b.example:3128", "http://a.example:8080/"),
            ("http=a.example:1;https=b.example:2", "http://a.example:1/"),
            ("HTTPS a.example:443", "https://a.example/"),
            ("socks a.example:1080", "socks5h://a.example:1080"),
            ("QUIC a.example:1; PROXY b.example:2", "http://b.example:2/"),
        ] {
            let proxy = first_proxy(list).map(|proxy| proxy.to_string());
            assert_eq!(proxy.as_deref(), Some(wanted), "{list}");
        }
        for list in ["", "DIRECT", " direct ; PROXY a.example:1", "NONE x"] {
            assert_eq!(first_proxy(list), None, "{list}");
        }
    }

    #[test]
    fn each_place_is_asked_about_once() {
        static ASKED: AtomicU32 = AtomicU32::new(0);
        let script = ask_script(|origin| {
            ASKED.fetch_add(1, Ordering::Relaxed);
            (origin == "https://a.example").then(|| "PROXY p.example:1".to_owned())
        });
        let proxy = |address| script(&Url::parse(address).expect("an address"));
        assert!(proxy("https://a.example/one?secret").is_some());
        assert!(proxy("https://a.example/two").is_some());
        assert!(proxy("https://b.example/").is_none());
        assert_eq!(ASKED.load(Ordering::Relaxed), 2);
    }
}
