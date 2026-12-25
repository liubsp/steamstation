//! The Windows calls that read and change the screens. Everything that can be
//! decided without them is in [`super::layout`].

use super::{
    Screen,
    layout::{Found, Goal, one_per_screen},
};
use crate::engine::settings::DisplayQuality;
use windows::{
    Win32::{
        Devices::Display::{
            DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO,
            DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME, DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME,
            DISPLAYCONFIG_DEVICE_INFO_HEADER, DISPLAYCONFIG_DEVICE_INFO_SET_ADVANCED_COLOR_STATE,
            DISPLAYCONFIG_DEVICE_INFO_TYPE, DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO,
            DISPLAYCONFIG_MODE_INFO, DISPLAYCONFIG_PATH_INFO,
            DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE, DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE_0,
            DISPLAYCONFIG_SOURCE_DEVICE_NAME, DISPLAYCONFIG_TARGET_DEVICE_NAME,
            DisplayConfigGetDeviceInfo, DisplayConfigSetDeviceInfo, GetDisplayConfigBufferSizes,
            QDC_ALL_PATHS, QueryDisplayConfig, SDC_ALLOW_CHANGES, SDC_APPLY, SDC_SAVE_TO_DATABASE,
            SDC_USE_SUPPLIED_DISPLAY_CONFIG, SetDisplayConfig,
        },
        Foundation::{E_FAIL, ERROR_INSUFFICIENT_BUFFER, LUID, WIN32_ERROR},
        Graphics::Gdi::{
            CDS_UPDATEREGISTRY, ChangeDisplaySettingsExW, DEVMODEW, DISP_CHANGE_SUCCESSFUL,
            DISPLAYCONFIG_PATH_ACTIVE, DM_DISPLAYFREQUENCY, DM_PELSHEIGHT, DM_PELSWIDTH,
            ENUM_CURRENT_SETTINGS, ENUM_DISPLAY_SETTINGS_MODE, EnumDisplaySettingsW,
        },
        UI::WindowsAndMessaging::SetCursorPos,
    },
    core::{Error, PCWSTR, Result},
};

/// The bits of `DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO`.
const ADVANCED_COLOR_SUPPORTED: u32 = 1;
const ADVANCED_COLOR_ENABLED: u32 = 2;

/// How the screens can be and are connected, and the screens found there.
pub struct Layout {
    pub paths: Vec<DISPLAYCONFIG_PATH_INFO>,
    pub modes: Vec<DISPLAYCONFIG_MODE_INFO>,
    pub screens: Vec<Found>,
}

impl Layout {
    pub fn read() -> Result<Self> {
        let (paths, modes) = query()?;
        let screens = one_per_screen(paths.iter().filter_map(find).collect());
        Ok(Self {
            paths,
            modes,
            screens,
        })
    }
}

fn query() -> Result<(Vec<DISPLAYCONFIG_PATH_INFO>, Vec<DISPLAYCONFIG_MODE_INFO>)> {
    let mut retries = 0..10;
    loop {
        let (mut path_count, mut mode_count) = (0, 0);
        // SAFETY: both point to live numbers.
        unsafe { GetDisplayConfigBufferSizes(QDC_ALL_PATHS, &mut path_count, &mut mode_count) }
            .ok()?;
        let mut paths = vec![DISPLAYCONFIG_PATH_INFO::default(); path_count as usize];
        let mut modes = vec![DISPLAYCONFIG_MODE_INFO::default(); mode_count as usize];
        // SAFETY: the counts are the lengths of the arrays.
        let result = unsafe {
            QueryDisplayConfig(
                QDC_ALL_PATHS,
                &mut path_count,
                paths.as_mut_ptr(),
                &mut mode_count,
                modes.as_mut_ptr(),
                None,
            )
        };
        // The screens changed since the sizes were read.
        if result == ERROR_INSUFFICIENT_BUFFER && retries.next().is_some() {
            continue;
        }
        result.ok()?;
        paths.truncate(path_count as usize);
        modes.truncate(mode_count as usize);
        return Ok((paths, modes));
    }
}

/// The screen at the end of `path`, if there is one.
fn find(path: &DISPLAYCONFIG_PATH_INFO) -> Option<Found> {
    let (source, target) = (&path.sourceInfo, &path.targetInfo);
    let names: DISPLAYCONFIG_TARGET_DEVICE_NAME = device_info(target.adapterId, target.id)?;
    let id = text(&names.monitorDevicePath);
    if id.trim().is_empty() {
        return None;
    }
    let source: DISPLAYCONFIG_SOURCE_DEVICE_NAME = device_info(source.adapterId, source.id)?;
    let source = source.viewGdiDeviceName;
    let name = Some(text(&names.monitorFriendlyDeviceName))
        .filter(|name| !name.trim().is_empty())
        .unwrap_or_else(|| text(&source));
    let color = device_info(target.adapterId, target.id)
        // SAFETY: both members of the union are the same 32 bits.
        .map_or(0, |color: DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO| unsafe {
            color.Anonymous.value
        });
    let hdr_supported = color & ADVANCED_COLOR_SUPPORTED != 0;

    // The source of an inactive path may be one that drives another screen,
    // whose modes must not pass for this one's.
    let active = path.flags & DISPLAYCONFIG_PATH_ACTIVE != 0;
    let now = active
        .then(|| device_mode(&source, ENUM_CURRENT_SETTINGS))
        .flatten();
    let mut modes: Vec<DisplayQuality> =
        now.iter().map(|now| quality(now, hdr_supported)).collect();
    for index in 0.. {
        let mode = active
            .then(|| device_mode(&source, ENUM_DISPLAY_SETTINGS_MODE(index)))
            .flatten();
        let Some(mode) = mode else { break };
        let mode = quality(&mode, hdr_supported);
        if !modes.contains(&mode) {
            modes.push(mode);
        }
    }
    Some(Found {
        screen: Screen {
            id,
            name,
            active,
            modes,
            current: now.map(|now| quality(&now, color & ADVANCED_COLOR_ENABLED != 0)),
            hdr_supported,
        },
        connected: target.targetAvailable.as_bool(),
        source,
        adapter: target.adapterId,
        target: target.id,
        position: now.map(|now| {
            // SAFETY: Windows fills in the display's half of the union.
            let position = unsafe { now.Anonymous1.Anonymous2.dmPosition };
            (position.x, position.y)
        }),
    })
}

fn quality(mode: &DEVMODEW, hdr: bool) -> DisplayQuality {
    DisplayQuality {
        width: mode.dmPelsWidth,
        height: mode.dmPelsHeight,
        refresh_rate: mode.dmDisplayFrequency,
        hdr,
    }
}

fn device_mode(source: &[u16; 32], index: ENUM_DISPLAY_SETTINGS_MODE) -> Option<DEVMODEW> {
    let mut mode = empty_mode();
    // SAFETY: Windows ends the name with a zero, and the mode has its size.
    unsafe { EnumDisplaySettingsW(PCWSTR(source.as_ptr()), index, &mut mode) }
        .as_bool()
        .then_some(mode)
}

fn empty_mode() -> DEVMODEW {
    DEVMODEW {
        dmSize: size_of::<DEVMODEW>() as u16,
        ..Default::default()
    }
}

/// Turns on the paths flagged active and turns off all others, now and for the
/// next time the same screens are connected.
pub fn apply(paths: &[DISPLAYCONFIG_PATH_INFO], modes: &[DISPLAYCONFIG_MODE_INFO]) -> Result<()> {
    let flags =
        SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_APPLY | SDC_SAVE_TO_DATABASE | SDC_ALLOW_CHANGES;
    // SAFETY: the paths refer to the modes, both as Windows returned them.
    win32(unsafe { SetDisplayConfig(Some(paths), Some(modes), flags) })
}

/// Sets the resolution and refresh rate, now and in the user's settings.
pub fn set_mode(screen: &Found, goal: Goal) -> Result<()> {
    let mode = DEVMODEW {
        dmFields: DM_PELSWIDTH | DM_PELSHEIGHT | DM_DISPLAYFREQUENCY,
        dmPelsWidth: goal.width,
        dmPelsHeight: goal.height,
        dmDisplayFrequency: goal.refresh_rate,
        ..empty_mode()
    };
    // SAFETY: Windows ends the name with a zero, and the mode has its size and
    // no driver data behind it.
    let result = unsafe {
        ChangeDisplaySettingsExW(
            PCWSTR(screen.source.as_ptr()),
            Some(&mode),
            None,
            CDS_UPDATEREGISTRY,
            None,
        )
    };
    if result == DISP_CHANGE_SUCCESSFUL {
        Ok(())
    } else {
        Err(Error::new(
            E_FAIL,
            format!("ChangeDisplaySettingsEx returned {}.", result.0),
        ))
    }
}

pub fn set_hdr(screen: &Found, on: bool) -> Result<()> {
    let state = DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE {
        header: header::<DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE>(
            DISPLAYCONFIG_DEVICE_INFO_SET_ADVANCED_COLOR_STATE,
            screen.adapter,
            screen.target,
        ),
        Anonymous: DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE_0 { value: on.into() },
    };
    // SAFETY: the header begins the packet and has its kind and size.
    win32(unsafe { DisplayConfigSetDeviceInfo((&raw const state).cast()) })
}

pub fn move_pointer(x: i32, y: i32) -> crate::engine::blocking::Result<()> {
    // SAFETY: takes plain numbers.
    Ok(unsafe { SetCursorPos(x, y) }?)
}

fn win32(result: i32) -> Result<()> {
    WIN32_ERROR(result.cast_unsigned()).ok()
}

/// A packet `DisplayConfigGetDeviceInfo` fills in.
///
/// # Safety
/// The type begins with a `DISPLAYCONFIG_DEVICE_INFO_HEADER`, is the one
/// Windows expects for `KIND`, and holds only plain numbers.
unsafe trait Packet: Default {
    const KIND: DISPLAYCONFIG_DEVICE_INFO_TYPE;
}

// SAFETY: as the documentation of each kind says.
unsafe impl Packet for DISPLAYCONFIG_SOURCE_DEVICE_NAME {
    const KIND: DISPLAYCONFIG_DEVICE_INFO_TYPE = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
}
unsafe impl Packet for DISPLAYCONFIG_TARGET_DEVICE_NAME {
    const KIND: DISPLAYCONFIG_DEVICE_INFO_TYPE = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME;
}
unsafe impl Packet for DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO {
    const KIND: DISPLAYCONFIG_DEVICE_INFO_TYPE = DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO;
}

fn device_info<T: Packet>(adapter: LUID, id: u32) -> Option<T> {
    let mut packet = T::default();
    let start = (&raw mut packet).cast::<DISPLAYCONFIG_DEVICE_INFO_HEADER>();
    // SAFETY: a `Packet` begins with its header, which gives its kind and size.
    let result = unsafe {
        start.write(header::<T>(T::KIND, adapter, id));
        DisplayConfigGetDeviceInfo(start)
    };
    win32(result).ok().map(|()| packet)
}

fn header<T>(
    kind: DISPLAYCONFIG_DEVICE_INFO_TYPE,
    adapter: LUID,
    id: u32,
) -> DISPLAYCONFIG_DEVICE_INFO_HEADER {
    DISPLAYCONFIG_DEVICE_INFO_HEADER {
        r#type: kind,
        size: size_of::<T>() as u32,
        adapterId: adapter,
        id,
    }
}

/// The text up to its closing zero.
fn text(buffer: &[u16]) -> String {
    let end = buffer.iter().position(|unit| *unit == 0);
    String::from_utf16_lossy(&buffer[..end.unwrap_or(buffer.len())])
}
