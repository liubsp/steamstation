//! The native side of the tray app.

pub mod appearance;
pub mod icon;
pub mod instance;
pub mod popup;
pub mod shell;
pub mod startup;
mod wide;
pub mod window;

use crate::geometry::Rect;
use windows::Win32::Foundation::RECT;

fn from_rect(rect: RECT) -> Rect {
    Rect {
        left: rect.left,
        top: rect.top,
        right: rect.right,
        bottom: rect.bottom,
    }
}

/// Added to the names other instances find this one by. A run with its own
/// data folder, as for tests, is a separate app beside the installed one.
fn instance_suffix() -> String {
    std::env::var("STEAMSTATION_DATA").map_or_else(
        |_| String::new(),
        |folder| format!("-{}", folder.replace(['\\', '/', ':'], "_")),
    )
}
