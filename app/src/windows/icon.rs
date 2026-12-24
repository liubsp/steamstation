use super::{from_rect, wide::nul_terminated};
use crate::{
    geometry::{Point, Rect},
    station::TrayImage,
};
use std::mem;
use windows::Win32::UI::Shell::{NIN_SELECT, NINF_KEY};
use windows::{
    Win32::{
        Foundation::{HWND, LPARAM, WPARAM},
        System::LibraryLoader::GetModuleHandleW,
        UI::{
            Controls::{LIM_SMALL, LoadIconMetric},
            Shell::{
                NIF_ICON, NIF_INFO, NIF_MESSAGE, NIF_SHOWTIP, NIF_TIP, NIIF_RESPECT_QUIET_TIME,
                NIIF_WARNING, NIM_ADD, NIM_DELETE, NIM_MODIFY, NIM_SETVERSION,
                NOTIFYICON_VERSION_4, NOTIFYICONDATAW, NOTIFYICONIDENTIFIER,
                Shell_NotifyIconGetRect, Shell_NotifyIconW,
            },
            WindowsAndMessaging::{
                DestroyIcon, GetSystemMetrics, HICON, ICON_BIG, ICON_SMALL, IMAGE_ICON, LR_SHARED,
                LoadImageW, SM_CXICON, SM_CXSMICON, SM_CYICON, SM_CYSMICON, SendMessageW,
                WM_SETICON,
            },
        },
    },
    core::{Error, PCWSTR, Result},
};

/// Gives a window the app icon in its title bar and taskbar button, at the
/// system's large and small icon sizes.
pub fn show_app_icon(window: isize) {
    let Ok(module) = (unsafe { GetModuleHandleW(None) }) else {
        return;
    };
    let name = PCWSTR(usize::from(image_resource(TrayImage::Desktop)) as *const u16);
    let hwnd = HWND(window as *mut _);
    for (kind, width, height) in [
        (ICON_BIG, SM_CXICON, SM_CYICON),
        (ICON_SMALL, SM_CXSMICON, SM_CYSMICON),
    ] {
        // Shared icons belong to the system and are never destroyed.
        let icon = unsafe {
            LoadImageW(
                Some(module.into()),
                name,
                IMAGE_ICON,
                GetSystemMetrics(width),
                GetSystemMetrics(height),
                LR_SHARED,
            )
        };
        if let Ok(icon) = icon {
            unsafe {
                SendMessageW(
                    hwnd,
                    WM_SETICON,
                    Some(WPARAM(kind as usize)),
                    Some(LPARAM(icon.0 as isize)),
                );
            }
        }
    }
}

/// The icons in `assets/steamstation.rc`.
fn image_resource(image: TrayImage) -> u16 {
    match image {
        TrayImage::Desktop => 101,
        TrayImage::Play => 102,
        TrayImage::Switching => 103,
        TrayImage::Problem => 104,
    }
}

pub const NIN_KEYSELECT: u32 = NIN_SELECT | NINF_KEY;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct NotifyCallback {
    pub event: u32,
    pub icon_id: u32,
}

#[must_use]
pub fn decode_notify_callback(lparam: isize) -> NotifyCallback {
    let value = lparam as u32;
    NotifyCallback {
        event: value & 0xffff,
        icon_id: value >> 16,
    }
}

pub struct NotifyIcon {
    data: NOTIFYICONDATAW,
    image: TrayImage,
    present: bool,
}

impl NotifyIcon {
    /// Prepares the icon without showing it.
    #[must_use]
    pub fn new(hwnd: HWND, id: u32, callback_message: u32) -> Self {
        Self {
            data: make_data(hwnd, id, callback_message, HICON::default()),
            image: TrayImage::Desktop,
            present: false,
        }
    }

    /// Loads the image at the small-icon size for the current DPI, keeping the
    /// previous one if loading fails.
    fn load_image(&mut self) {
        let resource = image_resource(self.image);
        let Ok(module) = (unsafe { GetModuleHandleW(None) }) else {
            return;
        };
        // MAKEINTRESOURCE: the ID in place of a name.
        let name = PCWSTR(usize::from(resource) as *const u16);
        if let Ok(icon) = unsafe { LoadIconMetric(Some(module.into()), name, LIM_SMALL) } {
            self.destroy_image();
            self.data.hIcon = icon;
        }
    }

    fn destroy_image(&mut self) {
        let icon = std::mem::take(&mut self.data.hIcon);
        if !icon.is_invalid() {
            let _ = unsafe { DestroyIcon(icon) };
        }
    }

    /// Shows the icon, replacing any copy the shell still holds.
    /// A shell that is starting may refuse it.
    pub fn restore(&mut self) {
        unsafe {
            let _ = Shell_NotifyIconW(NIM_DELETE, &self.data);
        }
        self.present = false;
        self.load_image();
        self.present = add_version_four(&mut self.data).is_ok();
    }

    pub fn ensure_present(&mut self) {
        if !self.present {
            self.restore();
        }
    }

    /// Loads the image again, as after a change of DPI.
    pub fn refresh(&mut self) {
        self.load_image();
        self.modify(&self.data);
    }

    pub fn show(&mut self, image: TrayImage, tooltip: &str) {
        let changed = std::mem::replace(&mut self.image, image) != image;
        let shown = self.data.szTip;
        copy_text(&mut self.data.szTip, tooltip);
        if changed {
            self.load_image();
        }
        if changed || shown != self.data.szTip {
            self.modify(&self.data);
        }
    }

    /// Shows a Windows notification, which quiet hours hold back.
    pub fn notify(&self, title: &str, text: &str) {
        let mut data = self.data;
        data.uFlags |= NIF_INFO;
        data.dwInfoFlags = NIIF_WARNING | NIIF_RESPECT_QUIET_TIME;
        copy_text(&mut data.szInfoTitle, title);
        copy_text(&mut data.szInfo, text);
        self.modify(&data);
    }

    fn modify(&self, data: &NOTIFYICONDATAW) {
        if self.present {
            let _ = unsafe { Shell_NotifyIconW(NIM_MODIFY, data) };
        }
    }

    /// Where the shell shows the icon, if it says.
    #[must_use]
    pub fn rect(&self) -> Option<Rect> {
        let identifier = NOTIFYICONIDENTIFIER {
            cbSize: mem::size_of::<NOTIFYICONIDENTIFIER>() as u32,
            hWnd: self.data.hWnd,
            uID: self.data.uID,
            ..Default::default()
        };
        let rect = unsafe { Shell_NotifyIconGetRect(&identifier) }.ok()?;
        Some(from_rect(rect))
    }

    pub fn remove(&mut self) {
        if std::mem::take(&mut self.present) {
            unsafe {
                let _ = Shell_NotifyIconW(NIM_DELETE, &self.data);
            }
        }
    }
}

impl Drop for NotifyIcon {
    fn drop(&mut self) {
        self.remove();
        self.destroy_image();
    }
}

fn make_data(hwnd: HWND, id: u32, callback_message: u32, icon: HICON) -> NOTIFYICONDATAW {
    let mut data = NOTIFYICONDATAW {
        cbSize: mem::size_of::<NOTIFYICONDATAW>() as u32,
        hWnd: hwnd,
        uID: id,
        uFlags: NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP,
        uCallbackMessage: callback_message,
        hIcon: icon,
        ..Default::default()
    };
    copy_text(&mut data.szTip, "SteamStation");
    data
}

/// Fills a fixed field with as much of `text` as fits before its closing zero.
fn copy_text<const N: usize>(field: &mut [u16; N], text: &str) {
    let mut units = nul_terminated(text);
    if units.len() > N {
        units.truncate(N - 2);
        units.extend(['…' as u16, 0]);
    }
    *field = [0; N];
    field[..units.len()].copy_from_slice(&units);
}

fn add_version_four(data: &mut NOTIFYICONDATAW) -> Result<()> {
    if !unsafe { Shell_NotifyIconW(NIM_ADD, data) }.as_bool() {
        return Err(Error::from_thread());
    }
    data.Anonymous.uVersion = NOTIFYICON_VERSION_4;
    if !unsafe { Shell_NotifyIconW(NIM_SETVERSION, data) }.as_bool() {
        unsafe {
            let _ = Shell_NotifyIconW(NIM_DELETE, data);
        }
        return Err(Error::from_thread());
    }
    Ok(())
}

/// The anchor point a version 4 callback carries in `wParam`, in physical
/// pixels.
#[must_use]
pub fn callback_point(value: WPARAM) -> Point {
    let value = value.0 as u32;
    Point {
        x: i32::from((value as u16) as i16),
        y: i32::from(((value >> 16) as u16) as i16),
    }
}
