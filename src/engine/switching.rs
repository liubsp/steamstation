//! Switches between the desktop and Play mode, one switch at a time.
//!
//! One task owns the requests and carries them out. A newer request, or the
//! end of the engine, drops the switch that runs. What that leaves half way is
//! brought back by the same task, before it does anything else.

use super::{
    displays::Displays,
    journal::Entry,
    settings::Settings,
    sound_devices::same_id,
    station::{Pc, Session, Station, WENT_WRONG, caught},
    steam::Steam,
    tv::{PowerError, Tv},
};
use crate::protocol::Mode;
use std::{cell::Cell, fmt, future::pending, rc::Rc, time::Duration};
use tokio::{
    sync::mpsc::UnboundedReceiver,
    task::JoinHandle,
    time::{Instant, sleep, timeout},
};

/// How long a switch waits for Windows to pass the address on to Steam.
const OPENING: Duration = Duration::from_millis(750);
/// How long bringing the desktop back may take. The app waits a little longer
/// for the engine to end.
const BRING_BACK: Duration = Duration::from_secs(20);
const POWER_OFF_TRIES: u32 = 3;

pub(super) struct Request {
    mode: Mode,
    /// Asks Steam to open or close Big Picture, if the user wants the switch.
    opening: Option<JoinHandle<()>>,
}

impl Request {
    pub fn by_hand(mode: Mode, opening: JoinHandle<()>) -> Self {
        Self {
            mode,
            opening: Some(opening),
        }
    }

    pub fn following_steam(mode: Mode) -> Self {
        Self {
            mode,
            opening: None,
        }
    }
}

/// What to bring back when nobody finishes it: the screens, unless only the TV
/// was touched, and the TV, unless it isn't set up.
pub(super) struct Unfinished {
    pub play_screen: Option<String>,
    pub tv: Option<Rc<Tv>>,
}

/// Why a switch failed.
#[derive(Debug)]
pub(super) enum Failure {
    /// The TV was not turned on, or not off after the desktop was back.
    Tv(PowerError),
    Other(String),
}

impl fmt::Display for Failure {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::Tv(error) => error.fmt(formatter),
            Self::Other(reason) => formatter.write_str(reason),
        }
    }
}

impl From<PowerError> for Failure {
    fn from(error: PowerError) -> Self {
        Self::Tv(error)
    }
}

impl From<super::blocking::Error> for Failure {
    fn from(error: super::blocking::Error) -> Self {
        Self::Other(error.to_string())
    }
}

impl Failure {
    /// The sentence to show.
    pub fn describe(&self, mode: Mode) -> String {
        let text = self.to_string();
        let text = text.trim();
        let stop = if text.is_empty() || text.ends_with('.') {
            ""
        } else {
            "."
        };
        // Home Assistant's word for the state, when it has one.
        let reported = match self {
            Self::Tv(PowerError::NotReached { state, .. }) => {
                Some(state.as_str()).filter(|state| !matches!(*state, "" | "unknown"))
            }
            _ => None,
        };
        match (mode, self, reported) {
            (Mode::Desktop, Self::Tv(_), Some(state)) => format!(
                "Desktop restored, but the TV could not be confirmed off: Home Assistant reports the TV as {state}."
            ),
            (Mode::Desktop, Self::Tv(_), None) => {
                format!("Desktop restored, but the TV could not be confirmed off: {text}{stop}")
            }
            (Mode::Play, _, Some(state)) => format!(
                "Play mode failed: the TV did not become ready (Home Assistant reports the TV as {state})."
            ),
            (Mode::Play, Self::Tv(PowerError::NotReached { .. }), None) => {
                "Play mode failed: the TV did not become ready.".to_owned()
            }
            (Mode::Play, ..) => format!("Play mode failed: {text}{stop}"),
            (Mode::Desktop, ..) => format!("Return to desktop failed: {text}{stop}"),
        }
    }
}

/// Runs `work` until a newer request comes, and returns that then. The end of
/// the engine counts as `None`, but lets a return to the desktop finish.
async fn unless_replaced<T>(
    requests: &mut UnboundedReceiver<Request>,
    mode: Mode,
    work: impl Future<Output = T>,
) -> Result<T, Option<Request>> {
    let replaced = async {
        match requests.recv().await {
            None if mode == Mode::Desktop => pending().await,
            newer => newer,
        }
    };
    tokio::select! {
        biased;
        newer = replaced => Err(newer),
        done = work => Ok(done),
    }
}

impl<P: Pc> Station<P> {
    /// Asks for a switch. It replaces the one that runs, unless that has the
    /// same goal.
    pub fn request(&self, request: Request) {
        let mode = request.mode;
        let requests = self.requests.borrow();
        let Some(requests) = requests.as_ref() else {
            return;
        };
        if self.look(|view| view.switching_to) == Some(mode) {
            return;
        }
        let by_hand = request.opening.is_some();
        self.by_hand.set(by_hand.then_some((mode, None)));
        self.session.set(match mode {
            Mode::Play if by_hand => Some(Session::ByHand),
            Mode::Play => Some(Session::Automatic),
            Mode::Desktop => None,
        });
        if mode == Mode::Play && by_hand {
            self.follow_again();
        } else {
            self.update_following();
        }
        // Two things driving the TV at once would undo each other.
        self.give_up_test();
        self.show(|view| {
            view.switching_to = Some(mode);
            view.message = match mode {
                Mode::Play => "Entering Play mode",
                Mode::Desktop => "Returning to the desktop",
            }
            .to_owned();
        });
        // The receiver lives as long as the sender.
        let _ = requests.send(request);
    }

    /// Carries out the requests until there is nobody left to ask.
    pub async fn switch_on_request(self: Rc<Self>, mut requests: UnboundedReceiver<Request>) {
        let mut next = None;
        while let Some(mut request) = match next.take() {
            Some(request) => Some(request),
            None => requests.recv().await,
        } {
            while let Ok(newer) = requests.try_recv() {
                request = newer;
            }
            next = self.carry_out_request(request, &mut requests).await;
        }
        self.bring_back().await;
    }

    /// Returns the request that replaced this one, if one did.
    async fn carry_out_request(
        &self,
        Request { mode, opening }: Request,
        requests: &mut UnboundedReceiver<Request>,
    ) -> Option<Request> {
        let by_hand = opening.is_some();
        if self.unread.get() {
            self.read_settings();
        }
        let entry = self.journal.begin(mode);
        let entry = entry
            .inspect_err(|error| self.log.error("JournalWriteFailed", error))
            .ok();
        let settings = self.settings();
        let reach = async {
            if let Some(opening) = opening {
                let _ = timeout(OPENING, opening).await;
            }
            match mode {
                Mode::Play => self.enter(&settings).await,
                Mode::Desktop => self.leave(&settings).await,
            }
        };
        let reached = unless_replaced(requests, mode, caught(reach)).await;
        let failure = match reached {
            Ok(Ok(Ok(reached))) => {
                self.unfinished.take();
                self.finish(entry, &reached.message, None);
                let settle = caught(self.settle(mode, by_hand, &settings, reached));
                return match unless_replaced(requests, mode, settle).await {
                    Ok(Ok(())) => None,
                    Ok(Err(panic)) => {
                        self.fault("SwitchPanicked", &panic, WENT_WRONG);
                        self.show(|view| view.switching_to = None);
                        self.ended(by_hand, mode);
                        None
                    }
                    Err(newer) => newer,
                };
            }
            Ok(Ok(Err(failure))) => failure,
            Ok(Err(panic)) => {
                self.log.error("SwitchPanicked", &panic);
                Failure::Other(WENT_WRONG.to_owned())
            }
            // What it left half way is for the newer request to finish, but
            // leaving Play mode starts from where entering began.
            Err(newer) => {
                if mode == Mode::Play {
                    self.bring_back().await;
                }
                if newer.is_none() {
                    let cancelled = Failure::Other("The transition was cancelled.".to_owned());
                    let sentence = cancelled.describe(mode);
                    self.finish(entry, &cancelled.to_string(), Some(&sentence));
                }
                return newer;
            }
        };
        // Unless a newer request has set its own.
        if requests.is_empty() {
            self.session.set(None);
            self.update_following();
        }
        // How far a return to the desktop got is shown, and up to the user. One
        // that did not begin still has a test's TV to turn off.
        let began = |left: &mut Unfinished| left.play_screen.is_some();
        if mode == Mode::Desktop {
            self.unfinished.borrow_mut().take_if(began);
        }
        self.bring_back().await;
        let sentence = failure.describe(mode);
        self.finish(entry, &failure.to_string(), Some(&sentence));
        self.log.info("TransitionFailed", &failure.to_string());
        if let Err(newer) = unless_replaced(requests, mode, caught(self.refresh())).await {
            return newer;
        }
        self.show(|view| {
            view.mode = view.shown_mode();
            view.switched(mode, sentence.clone(), Some(sentence));
        });
        self.ended(by_hand, mode);
        None
    }

    fn ended(&self, by_hand: bool, mode: Mode) {
        if by_hand {
            self.by_hand.set(Some((mode, Some(Instant::now()))));
        }
    }

    fn finish(&self, entry: Option<Entry>, detail: &str, failure: Option<&str>) {
        let finished = entry.map(|entry| self.journal.finish(entry, detail, failure));
        if let Some(Err(error)) = finished {
            self.log.error("JournalWriteFailed", &error);
        }
    }

    /// Shows what the switch is doing.
    pub fn report(&self, message: &str) {
        self.show(|view| {
            if view.switching_to.is_some() {
                message.clone_into(&mut view.message);
            }
        });
    }

    /// Tells of something that went wrong without failing the switch.
    pub fn warn(&self, message: &str) {
        self.log.info("SwitchWarning", message);
        self.report(message);
    }

    async fn enter(&self, settings: &Settings) -> Result<Reached, Failure> {
        let tv = Tv::new(settings, self.tokens.clone())
            .map_err(|missing| Failure::Other(missing.to_string()))?;
        let tv = Rc::new(tv);
        let play_screen = settings.displays.play_screen().ok_or_else(|| {
            Failure::Other("Select a play screen before enabling automatic switching.".to_owned())
        })?;
        let displays = self.pc.displays();
        let sound_before = self.default_sound().await;
        self.wait_until_off().await;
        self.report("Turning on the TV.");
        self.unfinished.replace(Some(Unfinished {
            play_screen: Some(play_screen.to_owned()),
            tv: Some(Rc::clone(&tv)),
        }));
        tv.turn_on().await?;
        sleep(Duration::from_secs(settings.timings.input_settle_seconds)).await;
        self.report("Selecting the configured input.");
        tv.select_input()
            .await
            .map_err(|error| Failure::Other(error.to_string()))?;
        self.report("Switching to the play display.");
        displays.switch(Mode::Play, play_screen).await?;
        self.report("Checking display quality.");
        let picture = displays
            .apply_pins(play_screen, settings.displays.pins())
            .await?;
        self.remember_play_screen(play_screen).await;
        let priority = &settings.audio.priority;
        let sound = self.use_play_sound(priority, sound_before.as_deref()).await;
        self.report("Parking the pointer.");
        displays.park_pointer().await?;
        Ok(Reached {
            message: format!(
                "Play mode is ready at {}x{}, {} Hz, HDR {}.",
                picture.width,
                picture.height,
                picture.refresh_rate,
                if picture.hdr { "on" } else { "off" }
            ),
            used_tv: true,
            sound_before,
            sound,
        })
    }

    /// Its modes can only be read while it is on.
    async fn remember_play_screen(&self, id: &str) {
        let remembered = match self.pc.displays().list().await {
            Ok(screens) => {
                let screen = screens.iter().find(|screen| same_id(&screen.id, id));
                let screen = screen.filter(|screen| screen.active && screen.current.is_some());
                screen.map_or(Ok(()), |screen| {
                    let (modes, hdr) = (&screen.modes, screen.hdr_supported);
                    self.edit(|settings| settings.displays.observe(modes, hdr))
                        .map_err(|error| error.to_string())
                })
            }
            Err(error) => Err(error.to_string()),
        };
        if let Err(error) = remembered {
            self.warn(&format!(
                "The play screen capabilities could not be saved: {error}"
            ));
        }
    }

    async fn leave(&self, settings: &Settings) -> Result<Reached, Failure> {
        let play_screen = settings.displays.play_screen().ok_or_else(|| {
            Failure::Other("Select a play screen before using Return to desktop.".to_owned())
        })?;
        let tv = Tv::new(settings, self.tokens.clone()).ok().map(Rc::new);
        self.report("Restoring the desktop display.");
        self.unfinished.replace(Some(Unfinished {
            play_screen: Some(play_screen.to_owned()),
            tv: tv.clone(),
        }));
        self.pc
            .displays()
            .switch(Mode::Desktop, play_screen)
            .await?;
        self.restore_sound().await;
        let message = match &tv {
            Some(tv) => {
                self.report("Turning off the TV.");
                let pause = Duration::from_secs(settings.timings.power_off_retry_seconds.max(1));
                let mut tries = 1;
                while let Err(error) = self.turn_off(tv).await {
                    if tries == POWER_OFF_TRIES {
                        return Err(error.into());
                    }
                    tries += 1;
                    sleep(pause).await;
                }
                "Desktop restored and TV is off."
            }
            None => {
                "Desktop restored. TV shutdown was skipped because device control is not configured."
            }
        };
        Ok(Reached {
            message: message.to_owned(),
            used_tv: tv.is_some(),
            sound_before: None,
            sound: None,
        })
    }

    /// Shows that the mode is reached. In Play mode, brings Big Picture to the
    /// front before, and waits for better sound devices to appear.
    async fn settle(&self, mode: Mode, by_hand: bool, settings: &Settings, reached: Reached) {
        if reached.used_tv {
            self.proven(settings, mode == Mode::Play);
        }
        self.report(&reached.message);
        let settled = async {
            let in_front = mode == Mode::Desktop || self.pc.steam().bring_to_front().await;
            let message = if in_front {
                reached.message
            } else {
                "Play mode is ready, but Steam Big Picture could not be brought to the front."
                    .to_owned()
            };
            self.show(|view| {
                view.mode = mode;
                view.switched(mode, message, None);
            });
            self.ended(by_hand, mode);
            self.refresh().await;
        };
        let late_sound = async {
            if mode == Mode::Play {
                let (before, sound) = (reached.sound_before, reached.sound);
                self.await_better_sound(&settings.audio.priority, before.as_deref(), sound)
                    .await;
            }
        };
        tokio::join!(settled, late_sound);
    }

    /// A switch proves that everything it used works, unless that was changed
    /// meanwhile.
    fn proven(&self, used: &Settings, input: bool) {
        let saved = self.edit(|settings| {
            if used.same_tv(settings) {
                settings.control.connection_verified = true;
                settings.control.power_verified = true;
                settings.input.selection_verified |= input;
            }
        });
        if let Err(error) = saved {
            self.log.error("SettingsWriteFailed", &error);
        }
    }

    /// Undoes what was left half way: the desktop first, the sound, then the
    /// TV. Nothing can interrupt it.
    pub async fn bring_back(&self) {
        let Some(Unfinished { play_screen, tv }) = self.unfinished.take() else {
            return;
        };
        // The change that was given up has to end first, and the time for that
        // is not this one's.
        self.pc.displays().idle().await;
        let busy_with = Cell::new("the screens");
        let steps = caught(async {
            if let Some(play_screen) = play_screen {
                let desktop = self.pc.displays().switch(Mode::Desktop, &play_screen).await;
                let failed = desktop.is_err_and(|error| {
                    self.log.error("DesktopRecoveryFailed", &error.in_full());
                    true
                });
                busy_with.set("the sound");
                self.restore_sound().await;
                // Without another screen the TV is all there is to see.
                if failed && !self.has_another_screen(&play_screen).await {
                    return;
                }
            }
            busy_with.set("the TV, which still turns off by itself");
            if let Some(tv) = tv
                && let Err(error) = self.turn_off(&tv).await
            {
                self.log.error("TvRecoveryFailed", &error);
            }
        });
        let problem = match timeout(BRING_BACK, steps).await {
            Ok(Ok(())) => return,
            Ok(Err(panic)) => panic,
            Err(_) => format!("It took too long with {}.", busy_with.get()),
        };
        self.log.error("RecoveryFailed", &problem);
    }

    async fn has_another_screen(&self, play_screen: &str) -> bool {
        self.pc.displays().list().await.is_ok_and(|screens| {
            screens
                .iter()
                .any(|screen| screen.active && !same_id(&screen.id, play_screen))
        })
    }
}

/// What a switch that worked found out.
struct Reached {
    message: String,
    used_tv: bool,
    /// The default sound output before Play mode.
    sound_before: Option<String>,
    /// The one Play mode chose, if any.
    sound: Option<String>,
}
