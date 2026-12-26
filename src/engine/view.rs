//! What the engine knows, and what the app shows of it.

use super::{
    displays, health,
    journal::Journal,
    settings::{DisplayQuality, Settings},
    settings_store::IMPORT_SUMMARY,
    sound_devices::{self, AudioDevice, same_id},
    status::{self, Outcome},
};
use crate::protocol::{
    Check, CheckState, Choice, Mode, Notice, Picture, Resolution, Screen, SetupStep, Sound, Source,
    State, Step, Tv,
};
use jiff::Timestamp;
use std::cmp::Reverse;

pub struct View {
    pub settings: Settings,
    pub token_stored: bool,
    /// The connected screens when they could last be read.
    pub screens: Vec<displays::Screen>,
    /// Whether they could be read the last time.
    pub screens_known: bool,
    /// The connected sound devices, or `None` when they could not be read.
    pub sounds: Option<Vec<AudioDevice>>,
    pub sound_error: Option<String>,
    pub journal: Journal,
    pub health: health::Monitor,
    /// The mode last switched to, or found.
    pub mode: Mode,
    pub switching_to: Option<Mode>,
    pub message: String,
    /// Why the last switch failed, until one succeeds.
    pub problem: Option<String>,
    play: Option<Outcome>,
    desktop: Option<Outcome>,
    /// The remotes Home Assistant offered at the last check.
    pub remotes: Vec<Choice>,
    pub connection: Check,
    pub power: Check,
    pub input: Check,
    /// Settings to import, once the user confirms it.
    pub import: Option<Settings>,
    notice: Option<Notice>,
}

impl Default for View {
    fn default() -> Self {
        Self {
            settings: Settings::default(),
            token_stored: false,
            screens: Vec::new(),
            screens_known: false,
            sounds: None,
            sound_error: None,
            journal: Journal::default(),
            health: health::Monitor::default(),
            mode: Mode::Desktop,
            switching_to: None,
            message: "Ready".to_owned(),
            problem: None,
            play: None,
            desktop: None,
            remotes: Vec::new(),
            connection: Check::idle(),
            power: Check::idle(),
            input: Check::idle(),
            import: None,
            notice: None,
        }
    }
}

impl Check {
    pub(super) fn idle() -> Self {
        Self {
            state: CheckState::Idle,
            text: String::new(),
        }
    }

    pub(super) fn running(text: impl Into<String>) -> Self {
        Self {
            state: CheckState::Running,
            text: text.into(),
        }
    }

    pub(super) fn finished(ok: bool, text: impl Into<String>) -> Self {
        Self {
            state: if ok {
                CheckState::Ok
            } else {
                CheckState::Failed
            },
            text: text.into(),
        }
    }
}

impl View {
    /// Tells the user how a command ended.
    pub fn notify(&mut self, ok: bool, text: impl Into<String>) {
        self.notice = Some(Notice {
            id: self.notice.as_ref().map_or(1, |notice| notice.id + 1),
            ok,
            text: text.into(),
        });
    }

    /// Notes that no switch runs any more, and how the last one ended.
    pub fn switched(&mut self, to: Mode, message: String, failure: Option<String>) {
        self.switching_to = None;
        self.message = message;
        self.problem.clone_from(&failure);
        let outcome = Some(Outcome {
            failure,
            at: Timestamp::now(),
        });
        match to {
            Mode::Play => self.play = outcome,
            Mode::Desktop => self.desktop = outcome,
        }
    }

    pub fn outcome(&self, mode: Mode) -> Option<&Outcome> {
        match mode {
            Mode::Play => self.play.as_ref(),
            Mode::Desktop => self.desktop.as_ref(),
        }
    }

    /// The play screen, while it is connected.
    pub fn play_screen(&self) -> Option<&displays::Screen> {
        let chosen = self.settings.displays.play_screen()?;
        self.screens
            .iter()
            .find(|screen| same_id(&screen.id, chosen))
    }

    /// The mode the screens are in: Play mode when only the play screen is on.
    pub fn shown_mode(&self) -> Mode {
        let alone = |play: &displays::Screen| {
            play.active
                && self
                    .screens
                    .iter()
                    .all(|screen| !screen.active || screen.id == play.id)
        };
        if self.play_screen().is_some_and(alone) {
            Mode::Play
        } else {
            Mode::Desktop
        }
    }

    /// Whether a screen other than the play screen is known to be on.
    pub fn shows_the_desktop(&self) -> bool {
        let play_screen = self.settings.displays.play_screen();
        self.screens_known
            && play_screen.is_some_and(|play_screen| {
                let mut screens = self.screens.iter();
                screens.any(|screen| screen.active && !same_id(&screen.id, play_screen))
            })
    }

    /// What has to be chosen and proven to work before SteamStation may switch
    /// on its own.
    pub fn setup(&self) -> Vec<SetupStep> {
        let (control, input) = (&self.settings.control, &self.settings.input);
        let power = control.power_entity_id.as_deref().unwrap_or_default();
        let remote = input.remote().is_some() && !power.trim().is_empty();
        let connected =
            control.address().is_some() && self.token_stored && control.connection_verified;
        [
            (Step::Screen, self.settings.displays.play_screen().is_some()),
            (Step::Connection, connected),
            (Step::Remote, remote),
            (Step::Power, remote && control.power_verified),
            (Step::Input, remote && input.selection_verified),
        ]
        .map(|(step, done)| SetupStep { step, done })
        .into()
    }

    pub fn is_ready(&self) -> bool {
        self.setup().iter().all(|step| step.done)
    }

    /// The pictures to choose from: the play screen's own while it can be read,
    /// else those last seen.
    pub fn pictures(&self) -> (Source, &[DisplayQuality], bool) {
        let saved = &self.settings.displays;
        match self.play_screen() {
            Some(screen)
                if screen.active && screen.current.is_some() && !screen.modes.is_empty() =>
            {
                (Source::Live, &screen.modes, screen.hdr_supported)
            }
            _ if saved.known_modes.is_empty() => (Source::None, &[], false),
            _ => (Source::Saved, &saved.known_modes, saved.known_hdr_supported),
        }
    }

    pub fn state(&self) -> State {
        let general = &self.settings.general;
        State {
            mode: self.mode,
            switching_to: self.switching_to,
            message: self.message.clone(),
            problem: self.problem.clone(),
            health: self.health.problem.clone(),
            automatic: general.monitor_steam_automatically,
            notifications: general.show_notifications,
            start_minimized: general.start_minimized_to_tray,
            setup: self.setup(),
            status: status::lines(self, Timestamp::now()),
            screen: self.screen(),
            sound: self.sound(),
            tv: self.tv(),
            import: self.import.as_ref().map(|_| IMPORT_SUMMARY.to_owned()),
            notice: self.notice.clone(),
        }
    }

    fn screen(&self) -> Screen {
        let saved = &self.settings.displays;
        let selected = saved.play_screen();
        let screen = self.play_screen();
        let mut choices: Vec<Choice> = self
            .screens
            .iter()
            .map(|screen| Choice {
                id: screen.id.clone(),
                name: screen.name.clone(),
            })
            .collect();
        if let Some(id) = selected.filter(|_| screen.is_none()) {
            choices.push(Choice {
                id: id.to_owned(),
                name: "Saved play screen (not connected)".to_owned(),
            });
        }
        let (source, modes, hdr_supported) = match selected {
            Some(_) => self.pictures(),
            None => (Source::None, &[][..], false),
        };
        let current = screen.and_then(|screen| screen.current);
        Screen {
            choices,
            selected: screen
                .map(|screen| screen.id.clone())
                .or_else(|| selected.map(str::to_owned)),
            connected: screen.is_some(),
            active: screen.is_some_and(|screen| screen.active),
            source,
            resolutions: resolutions(modes),
            hdr_supported,
            current: current
                .filter(|_| source == Source::Live)
                .map(|now| Picture {
                    width: now.width,
                    height: now.height,
                    rate: now.refresh_rate,
                    hdr: now.hdr,
                }),
            pins: saved.pins(),
        }
    }

    fn sound(&self) -> Sound {
        let saved = &self.settings.audio;
        let connected = self.sounds.as_deref();
        Sound {
            priority: sound_devices::in_use(&saved.priority, connected),
            choices: sound_devices::choices(connected, &saved.known, &saved.priority),
            error: self.sound_error.clone(),
        }
    }

    fn tv(&self) -> Tv {
        let (control, input) = (&self.settings.control, &self.settings.input);
        let remote = input.remote();
        let mut remotes = self.remotes.clone();
        if let Some(id) = remote
            && !remotes.iter().any(|known| known.id == id)
        {
            remotes.push(Choice {
                id: id.to_owned(),
                name: input.remote_entity_name.as_deref().unwrap_or(id).to_owned(),
            });
        }
        // Two integrations of one TV can give it the same name twice.
        let names: Vec<String> = remotes.iter().map(|remote| remote.name.clone()).collect();
        for remote in &mut remotes {
            if names.iter().filter(|name| **name == remote.name).count() > 1 {
                remote.name = format!("{} ({})", remote.name, remote.id);
            }
        }
        Tv {
            url: control.base_url.clone(),
            allow_untrusted: control.allow_untrusted_certificate,
            token_stored: self.token_stored,
            remotes,
            remote: remote.map(str::to_owned),
            hdmi: input.tcl_hdmi_number,
            connection: self.connection.clone(),
            power: self.power.clone(),
            input: self.input.clone(),
        }
    }
}

/// The sizes, largest first, each with its rates, highest first.
fn resolutions(modes: &[DisplayQuality]) -> Vec<Resolution> {
    let mut resolutions: Vec<Resolution> = Vec::new();
    for mode in modes {
        let (width, height, rate) = (mode.width, mode.height, mode.refresh_rate);
        let known = resolutions
            .iter_mut()
            .find(|size| (size.width, size.height) == (width, height));
        match known {
            Some(size) if size.rates.contains(&rate) => {}
            Some(size) => size.rates.push(rate),
            None => resolutions.push(Resolution {
                width,
                height,
                rates: vec![rate],
            }),
        }
    }
    resolutions.sort_by_key(|size| Reverse(u64::from(size.width) * u64::from(size.height)));
    for size in &mut resolutions {
        size.rates.sort_unstable_by_key(|rate| Reverse(*rate));
    }
    resolutions
}
