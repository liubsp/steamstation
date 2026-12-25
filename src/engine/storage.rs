//! Where the engine keeps its files, and how it replaces one.

use std::{
    env, fs,
    fs::File,
    io::{self, Write},
    path::{Path, PathBuf},
};
use windows::Win32::{
    System::Com::CoTaskMemFree,
    UI::Shell::{FOLDERID_LocalAppData, KF_FLAG_DEFAULT, SHGetKnownFolderPath},
};

#[derive(Clone, Debug)]
pub struct DataFolder(PathBuf);

impl DataFolder {
    #[must_use]
    pub fn new(path: impl Into<PathBuf>) -> Self {
        Self(path.into())
    }

    /// The user's own folder, or the one `STEAMSTATION_DATA` names, which
    /// keeps a test run away from the installed app's settings.
    pub fn from_environment() -> io::Result<Self> {
        if let Some(folder) = env::var_os("STEAMSTATION_DATA").filter(|folder| !folder.is_empty()) {
            return Ok(Self::new(folder));
        }
        // SAFETY: the returned text is copied before it is freed.
        let folder = unsafe {
            let text = SHGetKnownFolderPath(&FOLDERID_LocalAppData, KF_FLAG_DEFAULT, None)?;
            let folder = text.to_hstring().to_os_string();
            CoTaskMemFree(Some(text.as_ptr().cast()));
            folder
        };
        Ok(Self(Path::new(&folder).join("SteamStation")))
    }

    #[must_use]
    pub fn settings(&self) -> PathBuf {
        self.0.join("settings.json")
    }

    #[must_use]
    pub fn token(&self) -> PathBuf {
        self.0.join("secrets").join("home-assistant-token.dpapi")
    }

    #[must_use]
    pub fn journal(&self) -> PathBuf {
        self.0.join("state").join("transitions.json")
    }

    #[must_use]
    pub fn logs(&self) -> PathBuf {
        self.0.join("logs")
    }
}

/// Reads a file that may not exist yet.
pub(super) fn read(path: &Path) -> io::Result<Option<Vec<u8>>> {
    match fs::read(path) {
        Err(error) if error.kind() == io::ErrorKind::NotFound => Ok(None),
        read => read.map(Some),
    }
}

/// Replaces a file so that a crash or a full disk leaves the old one or the
/// new one, never a part.
pub(super) fn replace(path: &Path, contents: &[u8]) -> io::Result<()> {
    if let Some(folder) = path.parent() {
        fs::create_dir_all(folder)?;
    }
    let mut temporary = path.as_os_str().to_owned();
    temporary.push(".tmp");
    let replaced = File::create(&temporary)
        .and_then(|mut file| {
            file.write_all(contents)?;
            file.sync_all()
        })
        .and_then(|()| fs::rename(&temporary, path));
    if replaced.is_err() {
        let _ = fs::remove_file(&temporary);
    }
    replaced
}
