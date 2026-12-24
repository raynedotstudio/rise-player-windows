//! The data protection of Windows, which has a key for each user.

use std::ffi::c_void;

use windows::core::PCWSTR;
use windows::Win32::Foundation::{LocalFree, HLOCAL};
use windows::Win32::Security::Cryptography::{
    CryptProtectData, CryptUnprotectData, CRYPTPROTECT_UI_FORBIDDEN, CRYPT_INTEGER_BLOB,
};

use super::PURPOSE;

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
    let (plain, entropy) = (blob(plain)?, blob(PURPOSE)?);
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
    let (secret, entropy) = (blob(secret)?, blob(PURPOSE)?);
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
