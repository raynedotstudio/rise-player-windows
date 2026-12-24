//! Linux and macOS keep a key for the player in the user's keyring (the Secret Service, which GNOME
//! Keyring and KWallet provide) or keychain. The secrets are encrypted with it here, as they can be
//! longer than what a keyring is meant for.

use std::sync::{Mutex, PoisonError};

use chacha20poly1305::aead::{Aead, AeadCore, KeyInit, OsRng, Payload};
use chacha20poly1305::{Key, XChaCha20Poly1305, XNonce};
use keyring::{Entry, Error};

use super::PURPOSE;

const SERVICE: &str = "Rise Player";
const NAME: &str = "Saved sign-ins";
/// What a secret starts with, so that another way to encrypt can be told apart one day.
const MARK: &[u8] = b"RISE1";
const NONCE_BYTES: usize = 24;

/// Kept, as asking for it can bring up a question for the user.
static KNOWN: Mutex<Option<Key>> = Mutex::new(None);

/// Encrypts a secret so that only this user on this computer can read it back. `None` when there
/// is no keyring, or the user does not open it.
pub fn protect(plain: &[u8]) -> Option<Vec<u8>> {
    seal(&key(true)?, plain)
}

/// `None` when it was not encrypted by this user on this computer, or was altered.
pub fn unprotect(secret: &[u8]) -> Option<Vec<u8>> {
    if !secret.starts_with(MARK) {
        return None;
    }
    open(&key(false)?, secret)
}

fn key(may_create: bool) -> Option<Key> {
    let mut known = KNOWN.lock().unwrap_or_else(PoisonError::into_inner);
    if known.is_none() {
        // The keyring is asked with a runtime of its own, which cannot start inside another.
        let asked = std::thread::spawn(move || read_key(may_create));
        *known = asked.join().ok().flatten();
    }
    *known
}

fn read_key(may_create: bool) -> Option<Key> {
    let entry = Entry::new(SERVICE, NAME).ok()?;
    let secret = match entry.get_secret() {
        // Only a key that is surely not there is made. A new one would make the sign-ins unreadable.
        Err(Error::NoEntry) if may_create => {
            let new = XChaCha20Poly1305::generate_key(&mut OsRng);
            entry.set_secret(&new).ok()?;
            entry.get_secret().ok()?
        }
        secret => secret.ok()?,
    };
    <[u8; 32]>::try_from(secret).ok().map(Key::from)
}

fn seal(key: &Key, plain: &[u8]) -> Option<Vec<u8>> {
    let nonce = XChaCha20Poly1305::generate_nonce(&mut OsRng);
    let payload = Payload {
        msg: plain,
        aad: PURPOSE,
    };
    let sealed = XChaCha20Poly1305::new(key).encrypt(&nonce, payload).ok()?;
    Some([MARK, &nonce, &sealed].concat())
}

fn open(key: &Key, secret: &[u8]) -> Option<Vec<u8>> {
    let secret = secret.strip_prefix(MARK)?;
    if secret.len() < NONCE_BYTES {
        return None;
    }
    let (nonce, sealed) = secret.split_at(NONCE_BYTES);
    let payload = Payload {
        msg: sealed,
        aad: PURPOSE,
    };
    let cipher = XChaCha20Poly1305::new(key);
    cipher.decrypt(XNonce::from_slice(nonce), payload).ok()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_the_same_key_opens_a_secret() {
        let keys = [(); 2].map(|()| XChaCha20Poly1305::generate_key(&mut OsRng));
        let secret = seal(&keys[0], b"tokens").expect("encrypted");
        assert_ne!(seal(&keys[0], b"tokens").as_ref(), Some(&secret));
        assert_eq!(open(&keys[0], &secret).as_deref(), Some(&b"tokens"[..]));
        assert_eq!(open(&keys[1], &secret), None);
        for place in [0, MARK.len(), secret.len() - 1] {
            let mut altered = secret.clone();
            altered[place] ^= 1;
            assert_eq!(open(&keys[0], &altered), None);
        }
        assert_eq!(open(&keys[0], &secret[..20]), None);
    }
}
