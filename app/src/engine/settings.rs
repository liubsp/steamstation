//! What SteamStation remembers. The names and nesting are those of
//! `settings.json` since version 2.0.0. Either version discards a file it finds
//! invalid, so this one takes every file 2.0.0 takes, and writes no other.

use super::sound_devices::{AudioDevice, same_id};
use crate::protocol::Pins;
use regex::Regex;
use reqwest::Url;
use serde::{Deserialize, Deserializer, Serialize};
use serde_json::{Map, Number, Value};
use std::{io, ops::RangeInclusive, sync::LazyLock};

const SCHEMA_VERSION: u32 = 7;
/// The one way to select the TV's input. Settings with another one, which only
/// a hand can write, have no remote chosen.
pub const TCL_GOOGLE_TV: &str = "tcl-google-tv";

/// Properties this version doesn't know, kept for the one that does.
type Unknown = Map<String, Value>;

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct Settings {
    schema_version: u32,
    pub general: General,
    pub displays: Displays,
    pub control: Control,
    pub input: Input,
    #[serde(deserialize_with = "or_default")]
    pub audio: Audio,
    pub timings: Timings,
    #[serde(flatten)]
    unknown: Unknown,
}

/// Reads a property 2.0.0 also takes as null.
pub(super) fn or_default<'de, D, T>(deserializer: D) -> Result<T, D::Error>
where
    D: Deserializer<'de>,
    T: Default + Deserialize<'de>,
{
    Option::deserialize(deserializer).map(Option::unwrap_or_default)
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct General {
    pub monitor_steam_automatically: bool,
    pub start_minimized_to_tray: bool,
    pub show_notifications: bool,
    #[serde(flatten)]
    unknown: Unknown,
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct Displays {
    /// The play screen.
    pub target_display_id: Option<String>,
    /// Whether the play screen still has to be chosen on this PC.
    pub calibration_required: bool,
    pub pinned_width: Option<u32>,
    pub pinned_height: Option<u32>,
    pub pinned_refresh_rate: Option<u32>,
    pub pinned_hdr: Option<bool>,
    /// What the play screen offered when it could last be read.
    #[serde(deserialize_with = "or_default")]
    pub known_modes: Vec<DisplayQuality>,
    pub known_hdr_supported: bool,
    #[serde(flatten)]
    unknown: Unknown,
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct DisplayQuality {
    pub width: u32,
    pub height: u32,
    pub refresh_rate: u32,
    pub hdr: bool,
}

/// How Home Assistant is reached, and what switches the TV there.
#[derive(Clone, Debug, Default, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct Control {
    #[serde(deserialize_with = "or_default")]
    pub base_url: String,
    pub allow_untrusted_certificate: bool,
    pub connection_verified: bool,
    pub power_verified: bool,
    pub power_entity_id: Option<String>,
    pub state_entity_id: Option<String>,
    #[serde(flatten)]
    unknown: Unknown,
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct Input {
    #[serde(deserialize_with = "or_default")]
    pub provider_id: String,
    pub remote_entity_id: Option<String>,
    pub remote_entity_name: Option<String>,
    pub selection_verified: bool,
    pub tcl_hdmi_number: u8,
    pub tcl_menu_start_delay_milliseconds: u64,
    pub tcl_menu_open_delay_milliseconds: u64,
    pub tcl_menu_key_delay_seconds: f64,
    #[serde(flatten)]
    unknown: Unknown,
}

#[derive(Clone, Debug, Default, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct Audio {
    /// The outputs to use in Play mode, best first.
    #[serde(deserialize_with = "or_default")]
    pub priority: Vec<AudioDevice>,
    /// Every output seen so far.
    #[serde(deserialize_with = "or_default")]
    pub known: Vec<AudioDevice>,
    /// The output to go back to, while Play mode uses another.
    pub pending_restore_device_id: Option<String>,
    #[serde(flatten)]
    unknown: Unknown,
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct Timings {
    pub power_command_delay_seconds: u64,
    pub ready_timeout_seconds: u64,
    pub ready_confirmations: u64,
    pub input_settle_seconds: u64,
    pub power_off_initial_delay_seconds: u64,
    pub power_off_timeout_seconds: u64,
    pub power_off_retry_seconds: u64,
    pub power_off_stable_seconds: u64,
    #[serde(flatten)]
    unknown: Unknown,
}

impl Default for Settings {
    fn default() -> Self {
        Self {
            schema_version: SCHEMA_VERSION,
            general: General::default(),
            displays: Displays::default(),
            control: Control::default(),
            input: Input::default(),
            audio: Audio::default(),
            timings: Timings::default(),
            unknown: Unknown::default(),
        }
    }
}

impl Default for General {
    fn default() -> Self {
        Self {
            monitor_steam_automatically: false,
            start_minimized_to_tray: true,
            show_notifications: true,
            unknown: Unknown::default(),
        }
    }
}

impl Default for Displays {
    fn default() -> Self {
        Self {
            target_display_id: None,
            calibration_required: true,
            pinned_width: None,
            pinned_height: None,
            pinned_refresh_rate: None,
            pinned_hdr: None,
            known_modes: Vec::new(),
            known_hdr_supported: false,
            unknown: Unknown::default(),
        }
    }
}

impl Default for Input {
    fn default() -> Self {
        Self {
            provider_id: "none".to_owned(),
            remote_entity_id: None,
            remote_entity_name: None,
            selection_verified: false,
            tcl_hdmi_number: 1,
            tcl_menu_start_delay_milliseconds: 2000,
            tcl_menu_open_delay_milliseconds: 2000,
            tcl_menu_key_delay_seconds: 0.18,
            unknown: Unknown::default(),
        }
    }
}

impl Default for Timings {
    fn default() -> Self {
        Self {
            power_command_delay_seconds: 3,
            ready_timeout_seconds: 30,
            ready_confirmations: 2,
            input_settle_seconds: 2,
            power_off_initial_delay_seconds: 8,
            power_off_timeout_seconds: 30,
            power_off_retry_seconds: 5,
            power_off_stable_seconds: 8,
            unknown: Unknown::default(),
        }
    }
}

impl Displays {
    /// The id of the play screen, once one is chosen on this PC.
    #[must_use]
    pub fn play_screen(&self) -> Option<&str> {
        let id = self.target_display_id.as_deref();
        id.filter(|id| !self.calibration_required && !id.trim().is_empty())
    }

    #[must_use]
    pub fn pins(&self) -> Pins {
        Pins {
            width: self.pinned_width,
            height: self.pinned_height,
            rate: self.pinned_refresh_rate,
            hdr: self.pinned_hdr,
        }
    }

    /// Remembers what the play screen offers, unless it could not be read.
    pub fn observe(&mut self, modes: &[DisplayQuality], hdr_supported: bool) {
        if !modes.is_empty() {
            self.known_modes = modes.to_vec();
            self.known_hdr_supported = hdr_supported;
        }
    }
}

impl Input {
    /// The remote of the TV, once one is chosen.
    #[must_use]
    pub fn remote(&self) -> Option<&str> {
        let id = self.remote_entity_id.as_deref();
        id.filter(|id| self.provider_id == TCL_GOOGLE_TV && !id.trim().is_empty())
    }
}

impl Audio {
    /// Remembers the connected outputs under their present names, beside those
    /// that are not connected now.
    pub fn observe(&mut self, connected: &[AudioDevice]) {
        for device in connected {
            match self.known.iter_mut().find(|it| same_id(&it.id, &device.id)) {
                Some(known) => known.clone_from(device),
                None => self.known.push(device.clone()),
            }
        }
    }
}

impl Settings {
    /// Whether both reach the same TV and switch it the same way.
    #[must_use]
    pub fn same_tv(&self, other: &Self) -> bool {
        let parts = |it: &Self| {
            (
                it.control.base_url.clone(),
                it.control.power_entity_id.clone(),
                it.input.remote().map(str::to_owned),
                it.input.tcl_hdmi_number,
            )
        };
        parts(self) == parts(other)
    }

    /// Reads valid settings. Those of another version are refused as
    /// [`io::ErrorKind::Unsupported`].
    pub(super) fn from_json(json: &[u8]) -> io::Result<Self> {
        // Editors on Windows may put a byte order mark first.
        let json = json.strip_prefix(b"\xEF\xBB\xBF").unwrap_or(json);
        let mut document: Value = serde_json::from_slice(json)?;
        if !document.is_object() {
            return Err(invalid("The selected snapshot must contain a JSON object."));
        }
        match document["schemaVersion"].as_i64() {
            Some(version) if version == i64::from(SCHEMA_VERSION) => {}
            Some(version) => {
                let age = if version > i64::from(SCHEMA_VERSION) {
                    "a newer"
                } else {
                    "an older"
                };
                return Err(io::Error::new(
                    io::ErrorKind::Unsupported,
                    format!("Settings were created by {age} SteamStation version."),
                ));
            }
            None => return Err(invalid("Settings schema version is invalid.")),
        }
        unquote_numbers(&mut document);
        let settings: Self = serde_json::from_value(document)?;
        settings.validate()?;
        Ok(settings)
    }

    pub(super) fn to_json(&self) -> io::Result<Vec<u8>> {
        self.validate()?;
        Ok(serde_json::to_vec_pretty(self)?)
    }

    fn validate(&self) -> io::Result<()> {
        let (displays, input, timings) = (&self.displays, &self.input, &self.timings);
        // Of the properties only 2.0.0 reads.
        let number = |name: &str, range: RangeInclusive<i64>| {
            timings
                .unknown
                .get(name)
                .is_none_or(|value| value.as_i64().is_some_and(|number| range.contains(&number)))
        };
        let texts = |section: &Unknown, names: &[&str]| {
            names
                .iter()
                .filter_map(|name| section.get(*name))
                .all(|value| value.is_string() || value.is_null())
        };
        let rules = [
            (
                displays.pinned_width.is_some() == displays.pinned_height.is_some(),
                "Pinned display resolution must include both width and height.",
            ),
            (
                displays.pinned_width.is_none_or(|width| width >= 640)
                    && displays.pinned_height.is_none_or(|height| height >= 480),
                "Pinned display resolution is invalid.",
            ),
            (
                displays
                    .pinned_refresh_rate
                    .is_none_or(|rate| (24..=1000).contains(&rate)),
                "Pinned refresh rate is invalid.",
            ),
            (
                (1..=8).contains(&input.tcl_hdmi_number),
                "TCL HDMI number must be between 1 and 8.",
            ),
            (
                (1..=20).contains(&timings.ready_confirmations),
                "Ready confirmations must be between 1 and 20.",
            ),
            (
                input.tcl_menu_start_delay_milliseconds <= 60_000
                    && input.tcl_menu_open_delay_milliseconds <= 60_000,
                "TCL menu delays must be between 0 and 60000 milliseconds.",
            ),
            (
                (0.0..=10.0).contains(&input.tcl_menu_key_delay_seconds),
                "TCL key delay must be between 0 and 10 seconds.",
            ),
            (
                [
                    timings.power_command_delay_seconds,
                    timings.ready_timeout_seconds,
                    timings.input_settle_seconds,
                    timings.power_off_initial_delay_seconds,
                    timings.power_off_timeout_seconds,
                    timings.power_off_retry_seconds,
                    timings.power_off_stable_seconds,
                ]
                .iter()
                .all(|seconds| *seconds <= 600)
                    && number("hdmiNegotiationSeconds", 0..=600)
                    && number("targetSettleSeconds", 0..=600)
                    && number("desktopRestoreSeconds", 0..=600)
                    && number("steamStartupTimeoutSeconds", 0..=600),
                "Timing seconds must be between 0 and 600.",
            ),
            (
                timings.ready_timeout_seconds > 0
                    && timings.power_off_timeout_seconds > 0
                    && timings.power_off_retry_seconds > 0
                    && number("steamStartupTimeoutSeconds", 1..=i64::MAX),
                "Timeout and retry timings must be greater than zero.",
            ),
            (
                number("steamMonitorPollMilliseconds", 100..=60_000),
                "Steam polling must be between 100 and 60000 milliseconds.",
            ),
            (
                number("steamExitConfirmations", 1..=20),
                "Steam exit confirmations must be between 1 and 20.",
            ),
            (
                texts(
                    &displays.unknown,
                    &[
                        "desktopDisplayId",
                        "importedDesktopTopologyHint",
                        "importedTargetTopologyHint",
                    ],
                ) && texts(&self.control.unknown, &["providerId"])
                    && texts(
                        &input.unknown,
                        &[
                            "sourceEntityId",
                            "sourceName",
                            "remoteCommand",
                            "scriptService",
                        ],
                    )
                    && self
                        .unknown
                        .get("unknownImportedProperties")
                        .is_none_or(|value| value.is_object() || value.is_null()),
                "Settings hold a value of the wrong kind.",
            ),
        ];
        let broken: Vec<&str> = rules
            .into_iter()
            .filter_map(|(kept, message)| (!kept).then_some(message))
            .collect();
        if broken.is_empty() {
            Ok(())
        } else {
            Err(invalid(&broken.join(" ")))
        }
    }
}

/// 2.0.0 also took numbers in quotes.
fn unquote_numbers(document: &mut Value) {
    for (section, names) in [("displays", "pinned"), ("input", "tcl"), ("timings", "")] {
        let Some(properties) = document.get_mut(section).and_then(Value::as_object_mut) else {
            continue;
        };
        for (name, value) in properties {
            if name.starts_with(names)
                && let Some(number) = value.as_str().and_then(|it| it.parse::<Number>().ok())
            {
                *value = Value::Number(number);
            }
        }
    }
}

/// The plain forms of an address: a scheme, a host name or an IP address, a
/// port, and a path. 2.0.0 and `url` each take more, but not the same.
static PLAIN_ADDRESS: LazyLock<Regex> = LazyLock::new(|| {
    let label = "[a-z0-9](?:[a-z0-9_-]{0,61}[a-z0-9])?";
    Regex::new(&format!(
        r"(?i-u)^https?://(?:{label}(?:\.{label})*|\[[0-9a-f:.]+\])(?::[0-9]{{1,5}})?(?:[/?#][!-\[\]-~]*)?$"
    ))
    .expect("a valid pattern")
});

impl Control {
    /// Whether 2.0.0 could read the address, too. Asked before a new one is
    /// saved; one that is in the file already stays there.
    pub(super) fn check_address(&self) -> io::Result<()> {
        let empty = self.base_url.trim().is_empty();
        if empty || (PLAIN_ADDRESS.is_match(&self.base_url) && self.address().is_some()) {
            Ok(())
        } else {
            Err(invalid(
                "The Home Assistant address must start with http:// or https://.",
            ))
        }
    }

    /// Home Assistant's address, if there is a usable one. One with a password
    /// is not: it would end up in exports and logs.
    #[must_use]
    pub fn address(&self) -> Option<Url> {
        let url = Url::parse(&self.base_url).ok()?;
        let usable = matches!(url.scheme(), "http" | "https")
            && url.username().is_empty()
            && url.password().is_none();
        usable.then_some(url)
    }
}

fn invalid(message: &str) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidData, message)
}
