//! The system's accent color.

use winreg::{RegKey, enums::HKEY_CURRENT_USER};

const ACCENT_KEY: &str = r"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent";

/// The accent shades Windows 11 uses for accent fills, as `0xRRGGBB`.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct AccentShades {
    /// The first darker shade, for light surfaces.
    pub light: u32,
    /// The second lighter shade, for dark surfaces.
    pub dark: u32,
}

/// The system accent, or `None` when the palette is unreadable.
#[must_use]
pub fn accent() -> Option<AccentShades> {
    let palette = RegKey::predef(HKEY_CURRENT_USER)
        .open_subkey(ACCENT_KEY)
        .and_then(|key| key.get_raw_value("AccentPalette"));
    // Eight RGBA entries, from the lightest shade to the darkest.
    let shade = |bytes: &[u8], index: usize| {
        let entry = bytes.get(index * 4..index * 4 + 3)?;
        Some(u32::from(entry[0]) << 16 | u32::from(entry[1]) << 8 | u32::from(entry[2]))
    };
    let value = palette.ok()?;
    Some(AccentShades {
        light: shade(&value.bytes, 4)?,
        dark: shade(&value.bytes, 1)?,
    })
}
