//! The tray app and Settings of SteamStation. The switching itself happens in
//! the engine, a child process described by [`protocol`].

pub mod activation;
pub mod engine;
pub mod geometry;
pub mod popup_policy;
pub mod protocol;
pub mod station;
pub mod ui;
pub mod windows;
