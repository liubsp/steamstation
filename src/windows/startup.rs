//! Starting with Windows, through the user's Run key.

use std::io;
use winreg::{
    RegKey,
    enums::{HKEY_CURRENT_USER, KEY_SET_VALUE},
};

const RUN_KEY: &str = r"Software\Microsoft\Windows\CurrentVersion\Run";
/// Where Windows keeps that the user turned a startup app off.
const APPROVED_KEY: &str =
    r"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
const VALUE: &str = "SteamStation";

/// Whether Windows starts this program at sign-in.
#[must_use]
pub fn is_on() -> bool {
    let user = RegKey::predef(HKEY_CURRENT_USER);
    let registered = user
        .open_subkey(RUN_KEY)
        .and_then(|key| key.get_value::<String, _>(VALUE))
        .is_ok_and(|value| command().is_ok_and(|own| value.eq_ignore_ascii_case(&own)));
    // An odd first byte marks an app turned off in the Windows settings.
    let turned_off = user
        .open_subkey(APPROVED_KEY)
        .and_then(|key| key.get_raw_value(VALUE))
        .is_ok_and(|value| value.bytes.first().is_some_and(|first| first % 2 == 1));
    registered && !turned_off
}

pub fn set(on: bool) -> io::Result<()> {
    let user = RegKey::predef(HKEY_CURRENT_USER);
    let (run, _) = user.create_subkey(RUN_KEY)?;
    if on {
        run.set_value(VALUE, &command()?)?;
    } else {
        ignore_missing(run.delete_value(VALUE))?;
    }
    match user.open_subkey_with_flags(APPROVED_KEY, KEY_SET_VALUE) {
        Ok(approved) => ignore_missing(approved.delete_value(VALUE)),
        Err(error) => ignore_missing(Err(error)),
    }
}

fn command() -> io::Result<String> {
    Ok(format!(
        "\"{}\" --startup",
        std::env::current_exe()?.display()
    ))
}

fn ignore_missing(result: io::Result<()>) -> io::Result<()> {
    match result {
        Err(error) if error.kind() == io::ErrorKind::NotFound => Ok(()),
        result => result,
    }
}
