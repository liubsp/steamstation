//! The Home Assistant token, encrypted by Windows for the user's account.

use super::storage::{self, DataFolder};
use std::{fs, io, path::PathBuf, slice};
use windows::Win32::{
    Foundation::{HLOCAL, LocalFree},
    Security::Cryptography::{
        CRYPT_INTEGER_BLOB, CRYPTPROTECT_UI_FORBIDDEN, CryptProtectData, CryptUnprotectData,
    },
};

/// Ties the encrypted token to its use. A stored token needs the same bytes.
const ENTROPY: &[u8] = b"SteamStation.HomeAssistant.Token.v1";

#[derive(Clone, Debug)]
pub struct TokenStore {
    file: PathBuf,
}

impl TokenStore {
    #[must_use]
    pub fn new(folder: &DataFolder) -> Self {
        Self {
            file: folder.token(),
        }
    }

    #[must_use]
    pub fn is_stored(&self) -> bool {
        self.file.exists()
    }

    pub fn read(&self) -> io::Result<Option<String>> {
        let Some(encrypted) = storage::read(&self.file)? else {
            return Ok(None);
        };
        let token = unprotect(&encrypted)?;
        String::from_utf8(token)
            .map(Some)
            .map_err(|error| io::Error::new(io::ErrorKind::InvalidData, error.utf8_error()))
    }

    pub fn store(&self, token: &str) -> io::Result<()> {
        if token.trim().is_empty() {
            return Err(io::Error::new(
                io::ErrorKind::InvalidInput,
                "The access token is empty.",
            ));
        }
        storage::replace(&self.file, &protect(token.as_bytes())?)
    }

    pub fn remove(&self) -> io::Result<()> {
        match fs::remove_file(&self.file) {
            Err(error) if error.kind() == io::ErrorKind::NotFound => Ok(()),
            removed => removed,
        }
    }
}

fn protect(clear: &[u8]) -> windows::core::Result<Vec<u8>> {
    let mut output = CRYPT_INTEGER_BLOB::default();
    // SAFETY: the inputs outlive the call, which only reads them, and it
    // allocates the output.
    unsafe {
        CryptProtectData(
            &blob(clear),
            None,
            Some(&blob(ENTROPY)),
            None,
            None,
            CRYPTPROTECT_UI_FORBIDDEN,
            &mut output,
        )?;
        Ok(take(output))
    }
}

fn unprotect(encrypted: &[u8]) -> windows::core::Result<Vec<u8>> {
    let mut output = CRYPT_INTEGER_BLOB::default();
    // SAFETY: as in `protect`.
    unsafe {
        CryptUnprotectData(
            &blob(encrypted),
            None,
            Some(&blob(ENTROPY)),
            None,
            None,
            CRYPTPROTECT_UI_FORBIDDEN,
            &mut output,
        )?;
        Ok(take(output))
    }
}

fn blob(bytes: &[u8]) -> CRYPT_INTEGER_BLOB {
    CRYPT_INTEGER_BLOB {
        cbData: bytes.len().try_into().expect("a token is short"),
        pbData: bytes.as_ptr().cast_mut(),
    }
}

/// # Safety
/// `blob` must come from a successful call that allocated it.
unsafe fn take(blob: CRYPT_INTEGER_BLOB) -> Vec<u8> {
    // SAFETY: Windows filled the bytes, and they are freed once, after copying.
    unsafe {
        let bytes = slice::from_raw_parts(blob.pbData, blob.cbData as usize).to_vec();
        LocalFree(Some(HLOCAL(blob.pbData.cast())));
        bytes
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_token_can_be_replaced_and_removed_and_is_never_stored_in_the_clear() {
        let folder = tempfile::tempdir().expect("a folder");
        let data = DataFolder::new(folder.path());
        let tokens = TokenStore::new(&data);
        assert!(!tokens.is_stored());
        assert_eq!(tokens.read().expect("nothing yet"), None);

        tokens.store("first-invented").expect("stored");
        tokens.store("second-invented").expect("replaced");
        assert!(tokens.is_stored());
        assert_eq!(
            tokens.read().expect("readable").as_deref(),
            Some("second-invented")
        );
        let file = fs::read(data.token()).expect("the file");
        assert!(!file.windows(8).any(|bytes| bytes == b"invented"));

        tokens.store(" ").expect_err("no token");
        assert!(tokens.is_stored());

        tokens.remove().expect("removed");
        tokens.remove().expect("nothing left to remove");
        assert_eq!(tokens.read().expect("nothing again"), None);
    }

    #[test]
    fn a_token_windows_cannot_decrypt_is_an_error() {
        let folder = tempfile::tempdir().expect("a folder");
        let data = DataFolder::new(folder.path());
        storage::replace(&data.token(), b"not encrypted here").expect("written");
        TokenStore::new(&data).read().expect_err("unreadable");
    }
}
