//! Encrypts what only this user on this computer may read: the saved sign-ins.

/// Whether there is somewhere to keep a key on this system.
pub const IS_SUPPORTED: bool = cfg!(any(windows, target_os = "linux", target_os = "macos"));

/// Ties what is encrypted to this app. Saved sign-ins can only be read with this value.
#[cfg_attr(
    not(any(windows, target_os = "linux", target_os = "macos")),
    allow(dead_code)
)]
const PURPOSE: &[u8] = b"RiseMediaPlayer.Secrets.v1";

pub use sys::{protect, unprotect};

#[cfg(windows)]
#[path = "secrets/windows.rs"]
mod sys;

#[cfg(any(target_os = "linux", target_os = "macos"))]
#[path = "secrets/keychain.rs"]
mod sys;

#[cfg(not(any(windows, target_os = "linux", target_os = "macos")))]
mod sys {
    pub fn protect(_plain: &[u8]) -> Option<Vec<u8>> {
        None
    }

    pub fn unprotect(_secret: &[u8]) -> Option<Vec<u8>> {
        None
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Asks the system's own store of keys, which a computer without a desktop does not have.
    #[test]
    fn a_secret_can_be_read_back_but_not_an_altered_one() {
        let Some(secret) = protect("tökens".as_bytes()) else {
            assert!(!cfg!(windows) && std::env::var_os("RISE_TEST_SECRETS").is_none());
            return;
        };
        assert!(!secret.windows(4).any(|part| part == b"kens"));
        assert_eq!(unprotect(&secret).as_deref(), Some("tökens".as_bytes()));
        let mut altered = secret;
        let last = altered.len() - 1;
        altered[last] ^= 1;
        assert_eq!(unprotect(&altered), None);
        assert_eq!(unprotect(b"plain"), None);
    }
}
