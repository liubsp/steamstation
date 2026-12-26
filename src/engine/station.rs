//! The engine: its tasks, and what they share. All run on one thread.

use super::{
    blocking::panic_text,
    displays::{Displays, WindowsDisplays},
    health::{self, Health},
    journal::JournalStore,
    log::Log,
    play_sound::Looking,
    settings::Settings,
    settings_store::SettingsStore,
    sound::{Sound, WindowsSound},
    steam::{Steam, WindowsSteam},
    steam_watch::Following,
    storage::DataFolder,
    switching::{Request, Unfinished},
    token::TokenStore,
    tv::PowerError,
    tv_tests::RunningTest,
    view::View,
};
use crate::protocol::{Command, Mode, State};
use std::{
    cell::{Cell, RefCell},
    error::Error,
    fmt::Display,
    io,
    panic::{AssertUnwindSafe, catch_unwind},
    pin::pin,
    rc::Rc,
    sync::Arc,
    task::Poll,
    time::Duration,
};
use tokio::{
    runtime::Builder,
    sync::{
        Mutex, Notify,
        mpsc::{UnboundedReceiver, UnboundedSender, unbounded_channel},
        watch,
    },
    task::{AbortHandle, JoinError, JoinHandle, LocalSet, spawn_local},
    time::{Instant, MissedTickBehavior, interval, timeout},
};

const HEALTH_INTERVAL: Duration = Duration::from_secs(60);
const HEALTH_LIMIT: Duration = Duration::from_secs(50);
/// The same while someone waits for it.
const REFRESH_LIMIT: Duration = Duration::from_secs(10);
/// How long the end waits for calls into Windows that were given up.
const LAST_CALLS: Duration = Duration::from_secs(2);
pub(super) const WENT_WRONG: &str =
    "Something went wrong. Export the diagnostics in Settings to see what.";

/// What the engine switches besides the TV.
pub trait Pc: 'static {
    type Displays: Displays;
    type Sound: Sound;
    type Steam: Steam;

    fn displays(&self) -> &Self::Displays;
    fn sound(&self) -> &Self::Sound;
    fn steam(&self) -> &Self::Steam;
}

pub struct ThisPc {
    displays: WindowsDisplays,
    sound: WindowsSound,
    steam: WindowsSteam,
}

impl ThisPc {
    #[must_use]
    pub fn new(log: &Arc<Log>) -> Self {
        Self {
            displays: WindowsDisplays::new(Arc::clone(log)),
            sound: WindowsSound::new(Arc::clone(log)),
            steam: WindowsSteam,
        }
    }
}

impl Pc for ThisPc {
    type Displays = WindowsDisplays;
    type Sound = WindowsSound;
    type Steam = WindowsSteam;

    fn displays(&self) -> &WindowsDisplays {
        &self.displays
    }

    fn sound(&self) -> &WindowsSound {
        &self.sound
    }

    fn steam(&self) -> &WindowsSteam {
        &self.steam
    }
}

/// How a command ended. The error is the sentence to show.
pub(super) type Done = Result<(), Box<dyn Error>>;

pub(super) struct Station<P> {
    pub pc: P,
    pub data: DataFolder,
    pub log: Arc<Log>,
    pub store: SettingsStore,
    pub tokens: TokenStore,
    pub journal: JournalStore,
    view: RefCell<View>,
    changed: Notify,
    /// Where switches are asked for; gone once the engine stops.
    pub requests: RefCell<Option<UnboundedSender<Request>>>,
    /// What an interrupted switch or test may have left half way.
    pub unfinished: RefCell<Option<Unfinished>>,
    /// What looks for the sound output of the last switch.
    pub looking: RefCell<Option<Looking>>,
    /// Whether the output to go back to was saved by the switch that runs, and
    /// the screens have not changed since.
    pub new_way_back: Cell<bool>,
    /// Set from the request for Play mode, or from finding it, until it fails or
    /// is left.
    pub session: Cell<Option<Session>>,
    /// The last switch, if the user asked for it, and when it ended.
    pub by_hand: Cell<Option<(Mode, Option<Instant>)>>,
    pub following: watch::Sender<Following>,
    pub test: RefCell<Option<RunningTest>>,
    pub connection_check: RefCell<Option<AbortHandle>>,
    pub import_reading: RefCell<Option<AbortHandle>>,
    /// Turning the TV off, which nobody can give up.
    pub going_off: Mutex<Option<JoinHandle<Result<(), PowerError>>>>,
    /// Whether the settings could not be read the last time.
    pub unread: Cell<bool>,
    /// Lets a later refresh end later, so that the newest reading stays.
    refreshing: Mutex<()>,
    checking_health: Mutex<()>,
}

#[derive(Clone, Copy, PartialEq, Eq)]
pub(super) enum Session {
    /// Ends with Big Picture even while automatic switching is off.
    ByHand,
    Automatic,
}

/// Runs the engine on this thread until `commands` has no sender any more.
/// Entering Play mode is then given up, which brings the desktop back; a return
/// to the desktop is finished. An error says why it ended before that, with the
/// desktop brought back in the same way.
pub fn run_here<P: Pc>(
    pc: P,
    data: DataFolder,
    log: Arc<Log>,
    commands: UnboundedReceiver<Command>,
    report: impl Fn(State) + 'static,
) -> io::Result<()> {
    let runtime = Builder::new_current_thread().enable_all().build()?;
    let ended = runtime.block_on(run(pc, data, log, commands, report));
    // Dropping it would wait without a limit for a call that hangs.
    runtime.shutdown_timeout(LAST_CALLS);
    ended.map_err(io::Error::other)
}

pub(super) async fn run<P: Pc>(
    pc: P,
    data: DataFolder,
    log: Arc<Log>,
    mut commands: UnboundedReceiver<Command>,
    report: impl Fn(State) + 'static,
) -> Result<(), JoinError> {
    let (sender, requests) = unbounded_channel();
    let station = Rc::new(Station {
        pc,
        store: SettingsStore::new(&data),
        tokens: TokenStore::new(&data),
        journal: JournalStore::new(&data),
        data,
        log,
        view: RefCell::default(),
        changed: Notify::new(),
        requests: RefCell::new(Some(sender)),
        unfinished: RefCell::default(),
        looking: RefCell::default(),
        new_way_back: Cell::default(),
        session: Cell::default(),
        by_hand: Cell::default(),
        following: watch::Sender::new(Following::Nothing),
        test: RefCell::default(),
        connection_check: RefCell::default(),
        import_reading: RefCell::default(),
        going_off: Mutex::default(),
        unread: Cell::default(),
        refreshing: Mutex::default(),
        checking_health: Mutex::default(),
    });
    let work = async {
        station.log.info("EngineStarted", "");
        station.prepare().await;
        let mut publishing = spawn_local(Rc::clone(&station).publish(report));
        let mut switching = spawn_local(Rc::clone(&station).switch_on_request(requests));
        spawn_local(Rc::clone(&station).follow_steam());
        spawn_local(Rc::clone(&station).watch_health());
        let ended = loop {
            tokio::select! {
                // Without either of them the engine would only seem to work.
                failed = &mut publishing => break failed,
                failed = &mut switching => break failed,
                command = commands.recv() => match command {
                    Some(command) => station.carry_out(command),
                    None => break Ok(()),
                },
            }
        };
        station.give_up_test();
        station.requests.take();
        if !switching.is_finished()
            && let Err(error) = switching.await
        {
            station.log.error("SwitchingFailed", &error);
        }
        // Nothing, unless switching failed.
        station.bring_back().await;
        let _ = timeout(LAST_CALLS, station.pc.displays().idle()).await;
        station.log.info("EngineStopped", "");
        ended
    };
    // What still runs beside it then ends with the set of tasks.
    LocalSet::new().run_until(work).await
}

/// Runs `work`, and returns what it said if it panicked.
pub(super) async fn caught<T>(work: impl Future<Output = T>) -> Result<T, String> {
    let mut work = pin!(work);
    std::future::poll_fn(|context| {
        // What the work held is dropped with it, and what the tasks share is
        // only changed as a whole.
        match catch_unwind(AssertUnwindSafe(|| work.as_mut().poll(context))) {
            Ok(poll) => poll.map(Ok),
            Err(panic) => Poll::Ready(Err(panic_text(&*panic).to_owned())),
        }
    })
    .await
}

impl<P: Pc> Station<P> {
    pub fn look<T>(&self, read: impl FnOnce(&View) -> T) -> T {
        read(&self.view.borrow())
    }

    /// Changes what is known and lets the app see it, once the work at hand is
    /// done.
    pub fn show<T>(&self, change: impl FnOnce(&mut View) -> T) -> T {
        self.changed.notify_one();
        change(&mut self.view.borrow_mut())
    }

    pub fn settings(&self) -> Settings {
        self.look(|view| view.settings.clone())
    }

    pub fn is_switching(&self) -> bool {
        self.look(|view| view.switching_to.is_some())
    }

    pub fn edit(&self, change: impl FnOnce(&mut Settings)) -> io::Result<()> {
        let settings = self.store.update(change)?;
        self.use_settings(settings);
        Ok(())
    }

    fn use_settings(&self, settings: Settings) {
        self.show(|view| view.settings = settings);
        self.update_following();
    }

    /// Runs `work` beside everything else, as what a command asked for.
    pub fn start(
        self: &Rc<Self>,
        command: &str,
        work: impl Future<Output = Done> + 'static,
    ) -> AbortHandle {
        let station = Rc::clone(self);
        let command = command.to_owned();
        let task = spawn_local(async move {
            let done = caught(work).await;
            station.finished(&command, done);
        });
        task.abort_handle()
    }

    fn carry_out(self: &Rc<Self>, command: Command) {
        // Only the name: the token must not reach the log.
        let name = format!("{command:?}");
        let name = name.split([' ', '(']).next().unwrap_or_default();
        let done = catch_unwind(AssertUnwindSafe(|| self.dispatch(name, command)));
        self.finished(name, done.map_err(|panic| panic_text(&*panic).to_owned()));
    }

    fn finished(&self, command: &str, done: Result<Done, String>) {
        match done {
            Ok(Ok(())) => {}
            Ok(Err(error)) => {
                let source = error.source().map(ToString::to_string);
                let text = format!("{error} {}", source.unwrap_or_default());
                self.log
                    .error(&format!("{command}Failed"), &text.trim_end());
                self.show(|view| view.notify(false, error.to_string()));
            }
            Err(panic) => self.fault(&format!("{command}Panicked"), &panic, WENT_WRONG),
        }
    }

    /// Shows that something other than a switch failed, until a switch
    /// succeeds.
    pub fn fault(&self, event: &str, error: &dyn Display, reason: &str) {
        self.log.error(event, error);
        self.show(|view| view.problem = Some(reason.to_owned()));
    }

    /// Takes up what the settings and the screens say, at the start or once the
    /// settings can be read again.
    async fn prepare(self: &Rc<Self>) {
        self.read_settings();
        let (automatic, ready) = self.look(|view| {
            let automatic = view.settings.general.monitor_steam_automatically;
            (automatic, view.is_ready())
        });
        if automatic && !ready {
            self.set_automatic(false).unwrap_or_else(|error| {
                self.log.error("SettingsWriteFailed", &error);
                self.show(|view| view.settings.general.monitor_steam_automatically = false);
            });
            self.show(|view| {
                view.notify(
                    false,
                    "Automatic switching was turned off, because the setup is not finished.",
                );
            });
        }
        self.refresh().await;
        if self.is_switching() {
            return;
        }
        let mode = self.show(|view| {
            view.mode = view.shown_mode();
            view.mode
        });
        // Started again in the middle of a Play session.
        if mode == Mode::Play && self.pc.steam().is_big_picture_open() {
            self.session.set(Some(Session::ByHand));
        }
        self.update_following();
        // The engine ended before the sound was back.
        if self.look(View::shows_the_desktop) {
            self.restore_sound().await;
        }
    }

    /// Sends the state whenever it differs from the one sent last.
    async fn publish(self: Rc<Self>, report: impl Fn(State)) {
        let mut sent = None;
        loop {
            self.changed.notified().await;
            let state = Some(self.look(View::state));
            if state != sent {
                sent.clone_from(&state);
                state.into_iter().for_each(&report);
            }
        }
    }

    /// Keeps what was read before if they can't be read now.
    pub fn read_settings(&self) {
        match self.store.load() {
            Ok(settings) => {
                self.unread.set(false);
                self.use_settings(settings);
            }
            Err(error) => {
                self.log.error("SettingsReadFailed", &error);
                if !self.unread.replace(true) {
                    self.show(|view| {
                        view.notify(
                            false,
                            "The settings could not be read. SteamStation keeps trying.",
                        );
                    });
                }
            }
        }
        self.show(|view| view.token_stored = self.tokens.is_stored());
        if let Some(message) = self.store.take_recovery_message() {
            self.show(|view| view.notify(false, message));
        }
    }

    /// Reads again everything that can change without a command: the screens,
    /// the sound devices, the last results.
    pub async fn refresh(&self) {
        let _turn = self.refreshing.lock().await;
        self.read_settings();
        match self.pc.displays().list().await {
            Ok(screens) => {
                self.show(|view| (view.screens, view.screens_known) = (screens, true));
                if let Err(error) = self.observe_play_screen() {
                    self.log.error("SettingsWriteFailed", &error);
                }
            }
            Err(error) => {
                self.show(|view| view.screens_known = false);
                self.log.error("DisplayReadFailed", &error.in_full());
            }
        }
        let sounds = self.pc.sound().list().await;
        let journal = self.journal.load();
        self.show(|view| {
            (view.sounds, view.sound_error) = match sounds {
                Ok(sounds) => (Some(sounds), None),
                Err(error) => (None, Some(error.to_string())),
            };
            match journal {
                Ok(journal) => view.journal = journal,
                Err(error) => self.log.error("JournalReadFailed", &error),
            }
        });
    }

    /// Remembers what the play screen offers, for when it is off.
    pub fn observe_play_screen(&self) -> io::Result<()> {
        let seen = self.look(|view| {
            let screen = view.play_screen()?;
            screen.current.filter(|_| screen.active)?;
            Some((screen.modes.clone(), screen.hdr_supported))
        });
        match seen {
            Some((modes, hdr)) => self.edit(|settings| settings.displays.observe(&modes, hdr)),
            None => Ok(()),
        }
    }

    /// Reads everything again, and asks Home Assistant unless it just was.
    pub async fn refresh_all(self: &Rc<Self>) {
        let health = async {
            if !self.look(|view| view.health.is_fresh()) {
                self.check_health(REFRESH_LIMIT).await;
            }
        };
        tokio::join!(self.refresh_or_prepare(), health);
    }

    async fn refresh_or_prepare(self: &Rc<Self>) {
        if self.unread.get() && !self.is_switching() {
            self.prepare().await;
        } else {
            self.refresh().await;
        }
    }

    async fn watch_health(self: Rc<Self>) {
        let mut times = interval(HEALTH_INTERVAL);
        times.set_missed_tick_behavior(MissedTickBehavior::Delay);
        loop {
            times.tick().await;
            let checks = async {
                if self.unread.get() {
                    self.refresh_or_prepare().await;
                }
                self.check_health(HEALTH_LIMIT).await;
            };
            if let Err(panic) = caught(checks).await {
                self.log.error("HealthCheckFailed", &panic);
            }
        }
    }

    /// Checks Home Assistant, unless another check runs. A switch asks the TV
    /// itself, and what a check finds meanwhile means nothing.
    async fn check_health(&self, limit: Duration) {
        let Ok(_alone) = self.checking_health.try_lock() else {
            return;
        };
        if self.is_switching() {
            return;
        }
        let before = self.look(|view| view.health.problem.clone());
        if self.look(View::is_ready) {
            let settings = self.settings();
            let check = health::check(&settings, self.tokens.clone());
            let found = timeout(limit, check).await;
            if self.is_switching() {
                return;
            }
            let found = found.unwrap_or_else(|_| Health::unreachable());
            self.show(|view| view.health.observe(found));
        } else {
            self.show(|view| view.health.not_set_up());
        }
        let now = self.look(|view| view.health.problem.clone());
        match now {
            now if now == before => {}
            Some(problem) => self.log.info("HomeAssistantHealthDegraded", &problem),
            None => self.log.info("HomeAssistantHealthRecovered", ""),
        }
    }
}
