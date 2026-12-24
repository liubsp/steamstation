//! What the tray app and the engine say to each other, one JSON object per
//! line: commands to the engine's standard input, its whole state from its
//! standard output after each change. The other side is
//! `src/SteamStation.Engine/Protocol.cs`; the files in `tests/fixtures/engine`
//! hold both to the same shape.

use serde::{Deserialize, Serialize};

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(tag = "do", rename_all = "camelCase", rename_all_fields = "camelCase")]
pub enum Command {
    Refresh,
    SettingsOpened,
    EnterPlay,
    EnterDesktop,
    ToggleAutomatic,
    SetAutomatic { on: bool },
    SetNotifications { on: bool },
    SetStartMinimized { on: bool },
    SetScreen { id: String },
    SetPins { pins: Pins },
    PinCurrent,
    EnableScreen,
    AddSound { id: String },
    RemoveSound { id: String },
    MoveSound { id: String, by: i32 },
    ForgetSound { id: String },
    SetConnection { url: String, allow_untrusted: bool },
    SetToken { token: String },
    RemoveToken,
    CheckConnection,
    SetRemote { id: String },
    SetHdmi { number: u8 },
    TestPower,
    TestInput,
    ExportSettings { path: String },
    ExportDiagnostics { path: String },
    PreviewImport { path: String },
    ApplyImport,
    CancelImport,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Mode {
    Desktop,
    Play,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct State {
    /// The mode last switched to, whatever is happening now.
    pub mode: Mode,
    pub switching_to: Option<Mode>,
    /// What is happening, or how the last switch ended.
    pub message: String,
    /// Why the last switch failed, until one succeeds.
    pub problem: Option<String>,
    /// What keeps the TV from being controlled now.
    pub health: Option<String>,
    pub automatic: bool,
    pub notifications: bool,
    pub start_minimized: bool,
    pub setup: Vec<SetupStep>,
    pub status: Vec<StatusLine>,
    pub screen: Screen,
    pub sound: Sound,
    pub tv: Tv,
    /// What an import would do, while one waits for confirmation.
    pub import: Option<String>,
    pub notice: Option<Notice>,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Step {
    Screen,
    Connection,
    Remote,
    Power,
    Input,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct SetupStep {
    pub step: Step,
    pub done: bool,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Severity {
    Ok,
    Attention,
    Problem,
    NotApplicable,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct StatusLine {
    pub name: String,
    pub severity: Severity,
    pub text: String,
}

/// The picture settings Play mode insists on; `None` leaves one as it is.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Pins {
    pub width: Option<u32>,
    pub height: Option<u32>,
    pub rate: Option<u32>,
    pub hdr: Option<bool>,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Picture {
    pub width: u32,
    pub height: u32,
    pub rate: u32,
    pub hdr: bool,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Resolution {
    pub width: u32,
    pub height: u32,
    pub rates: Vec<u32>,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Choice {
    pub id: String,
    pub name: String,
}

/// Where the resolutions come from: read from the screen now, saved from the
/// last time it could be read, or nowhere.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Source {
    None,
    Live,
    Saved,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct Screen {
    pub choices: Vec<Choice>,
    pub selected: Option<String>,
    pub connected: bool,
    pub active: bool,
    pub source: Source,
    pub resolutions: Vec<Resolution>,
    pub hdr_supported: bool,
    pub current: Option<Picture>,
    pub pins: Pins,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct SoundDevice {
    pub id: String,
    pub name: String,
    /// `None` when the connected devices could not be read.
    pub connected: Option<bool>,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Sound {
    pub priority: Vec<SoundDevice>,
    pub choices: Vec<SoundDevice>,
    pub error: Option<String>,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum CheckState {
    Idle,
    Running,
    Ok,
    Failed,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Check {
    pub state: CheckState,
    pub text: String,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct Tv {
    pub url: String,
    pub allow_untrusted: bool,
    pub token_stored: bool,
    pub remotes: Vec<Choice>,
    pub remote: Option<String>,
    pub hdmi: u8,
    pub connection: Check,
    pub power: Check,
    pub input: Check,
}

/// The outcome of the last command that has one; a new `id` means it is new.
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Notice {
    pub id: u32,
    pub ok: bool,
    pub text: String,
}

impl State {
    #[must_use]
    pub fn is_set_up(&self) -> bool {
        self.setup.iter().all(|step| step.done)
    }

    #[must_use]
    pub fn is_done(&self, step: Step) -> bool {
        self.setup
            .iter()
            .any(|known| known.step == step && known.done)
    }
}
