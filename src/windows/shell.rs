//! Opening pages of the Windows settings.

use super::wide::nul_terminated;
use windows::{
    Win32::UI::{Shell::ShellExecuteW, WindowsAndMessaging::SW_SHOWNORMAL},
    core::{PCWSTR, w},
};

/// The page of the apps Windows starts at sign-in.
pub const STARTUP_APPS: &str = "ms-settings:startupapps";

/// Opens a page of the Windows settings, such as `ms-settings:display`.
pub fn open(address: &str) {
    let address = nul_terminated(address);
    // Windows itself tells the user when it cannot open one.
    unsafe {
        ShellExecuteW(
            None,
            w!("open"),
            PCWSTR(address.as_ptr()),
            PCWSTR::null(),
            PCWSTR::null(),
            SW_SHOWNORMAL,
        )
    };
}

/// The local time as `20261224-153000`, for names of saved files.
#[must_use]
pub fn timestamp() -> String {
    let now = unsafe { windows::Win32::System::SystemInformation::GetLocalTime() };
    format!(
        "{:04}{:02}{:02}-{:02}{:02}{:02}",
        now.wYear, now.wMonth, now.wDay, now.wHour, now.wMinute, now.wSecond
    )
}
