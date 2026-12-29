//! What the streaming client needs of the operating system itself, where the platform's shell does
//! not have to do it.

use rise_http::ProxyScript;
use rise_system::proxy;

pub use rise_system::direct::{
    utc_offset, Direct, Tell as DirectTell, IS_SUPPORTED as PLAYS_DIRECT,
};
pub use rise_system::secrets::{protect, unprotect, IS_SUPPORTED as KEEPS_SECRETS};
pub use rise_system::soloist::{Happened as SoloistHappened, Soloist};
pub use rise_system::web::{Browser, Happened, IS_SUPPORTED as HAS_BROWSER};

/// Set when the system's settings leave the choice of a proxy to a script. The other settings are
/// known to the HTTP client.
pub fn proxy_script() -> Option<ProxyScript> {
    let script = proxy::script()?;
    #[cfg(windows)]
    let ask = move |origin: &str| proxy::proxies_for(&script, origin);
    #[cfg(not(windows))]
    let ask = rise_http::script_runner(&script)?;
    Some(rise_http::ask_script(ask))
}
