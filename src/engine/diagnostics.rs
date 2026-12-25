//! What a user sends along with a problem report.

use super::{
    redact::redact,
    storage::{self, DataFolder},
};
use std::{
    fs,
    io::{self, Cursor, Write},
    path::Path,
};
use windows::{
    Wdk::System::SystemServices::RtlGetVersion,
    Win32::System::SystemInformation::{GetLocalTime, OSVERSIONINFOW},
};
use zip::{DateTime, ZipWriter, write::SimpleFileOptions};

/// Writes the settings, the journal, the logs and the Windows version to a zip
/// file, without secrets.
pub fn export(data: &DataFolder, destination: &Path) -> io::Result<()> {
    let mut files = vec![
        (data.settings(), "settings.json".to_owned()),
        (data.journal(), "transitions.json".to_owned()),
    ];
    if data.logs().is_dir() {
        for entry in fs::read_dir(data.logs())? {
            let path = entry?.path();
            if path.extension().is_some_and(|it| it == "jsonl")
                && let Some(name) = path.file_name()
            {
                let name = format!("logs/{}", name.display());
                files.push((path, name));
            }
        }
    }

    // Built in memory: a failure leaves what was at the destination.
    let mut archive = ZipWriter::new(Cursor::new(Vec::new()));
    let options = SimpleFileOptions::default().last_modified_time(now());
    for (path, name) in files {
        if let Some(contents) = storage::read(&path)? {
            archive.start_file(name, options)?;
            archive.write_all(redact(&String::from_utf8_lossy(&contents)).as_bytes())?;
        }
    }
    archive.start_file("system.txt", options)?;
    write!(
        archive,
        "SteamStation diagnostics\r\nOS: {}\r\nProcess: x64\r\n",
        windows_version()
    )?;
    fs::write(destination, archive.finish()?.into_inner())
}

fn now() -> DateTime {
    // SAFETY: the call only returns the time.
    let now = unsafe { GetLocalTime() };
    let part = |value: u16| u8::try_from(value).unwrap_or_default();
    DateTime::from_date_and_time(
        now.wYear,
        part(now.wMonth),
        part(now.wDay),
        part(now.wHour),
        part(now.wMinute),
        part(now.wSecond),
    )
    .unwrap_or_default()
}

fn windows_version() -> String {
    let mut version = OSVERSIONINFOW {
        dwOSVersionInfoSize: size_of::<OSVERSIONINFOW>() as u32,
        ..Default::default()
    };
    // SAFETY: the structure has the size it states. The call can't fail.
    let _ = unsafe { RtlGetVersion(&mut version) };
    format!(
        "Microsoft Windows NT {}.{}.{}.0",
        version.dwMajorVersion, version.dwMinorVersion, version.dwBuildNumber
    )
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::engine::{log::Log, token::TokenStore};
    use std::{collections::BTreeMap, fs::File, io::Read};
    use zip::ZipArchive;

    #[test]
    fn everything_useful_is_exported_and_no_secret() {
        let folder = tempfile::tempdir().expect("a folder");
        let data = DataFolder::new(folder.path());
        TokenStore::new(&data).store("abc123").expect("stored");
        Log::new(&data).info("Started", "");
        for (file, contents) in [
            (data.settings(), r#"{"added":{"password":"abc123"}}"#),
            (data.journal(), r#"{"detail":"Bearer abc123"}"#),
            (data.logs().join("app-1.jsonl"), r#"{"token":"abc123"}"#),
        ] {
            storage::replace(&file, contents.as_bytes()).expect("written");
        }
        let destination = folder.path().join("diagnostics.zip");
        fs::write(&destination, "an earlier export").expect("written");

        export(&data, &destination).expect("exported");

        let mut archive =
            ZipArchive::new(File::open(destination).expect("the file")).expect("a zip file");
        let mut contents = BTreeMap::new();
        for index in 0..archive.len() {
            let mut entry = archive.by_index(index).expect("an entry");
            let mut text = String::new();
            entry.read_to_string(&mut text).expect("text");
            assert!(!text.contains("abc123"), "{text}");
            contents.insert(entry.name().expect("a name").into_owned(), text);
        }
        let names: Vec<&str> = contents.keys().map(String::as_str).collect();
        assert_eq!(
            names,
            [
                "logs/app-1.jsonl",
                "logs/app.jsonl",
                "settings.json",
                "system.txt",
                "transitions.json"
            ]
        );
        assert!(contents["logs/app.jsonl"].contains("Started"));
        assert!(contents["system.txt"].contains("OS: Microsoft Windows NT 10.0."));
    }
}
