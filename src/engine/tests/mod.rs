//! The engine as the app meets it: commands in, states out, and what is done to
//! the PC and the TV, all of it made up.

mod interrupting;
mod room;
mod settings;
mod sound;
mod steam;
mod switching;

use super::{
    fake_home_assistant::FakeHomeAssistant,
    journal::{Journal, JournalStore},
    log::Log,
    settings::Settings,
    settings_store::SettingsStore,
    station,
};
use crate::protocol::{Command, Mode, State, StatusLine};
use room::{FakePc, Room, TV_SCREEN};
use std::{
    cell::{Cell, RefCell},
    fs,
    rc::Rc,
    sync::Arc,
    time::Duration,
};
use tokio::{
    runtime::Builder,
    sync::mpsc::{UnboundedReceiver, unbounded_channel},
    task::{JoinError, JoinHandle, LocalSet, spawn_local},
    time::{Instant, sleep, timeout},
};

/// Longer than anything here takes.
const LONG: Duration = Duration::from_secs(600);
/// Longer than it takes to notice a change of Steam's windows.
const NOTICED: Duration = Duration::from_secs(8);

/// The keys that select HDMI 1.
const KEYS: [&str; 7] = [
    "HOME",
    "HOME",
    "F3",
    "DPAD_RIGHT",
    "DPAD_RIGHT",
    "DPAD_RIGHT",
    "DPAD_CENTER",
];

/// Runs a test on one thread, with time that passes only while all wait.
fn test(test: impl Future<Output = ()>) {
    let runtime = Builder::new_current_thread()
        .enable_all()
        .start_paused(true)
        .build()
        .expect("a runtime");
    LocalSet::new().block_on(&runtime, test);
}

/// The engine in a room whose setup is finished.
struct Rig {
    room: Room,
    pc: Rc<FakePc>,
    home_assistant: FakeHomeAssistant,
    waiting: Option<UnboundedReceiver<Command>>,
    engine: Option<JoinHandle<Result<(), JoinError>>>,
    states: UnboundedReceiver<State>,
    /// Makes the engine fail with its next state.
    broken: Rc<Cell<bool>>,
    last: RefCell<Option<State>>,
}

impl Rig {
    /// Everything, with the engine not started yet.
    async fn new() -> Self {
        let (commands, waiting) = unbounded_channel();
        let room = Room::new(commands);
        let home_assistant = {
            let room = room.clone();
            FakeHomeAssistant::start(move |request| room.answer(request)).await
        };
        let data = home_assistant.data();
        let log = Arc::new(Log::new(&data));
        let rig = Self {
            pc: Rc::new(FakePc::new(&room, data, &log)),
            room,
            waiting: Some(waiting),
            engine: None,
            states: unbounded_channel().1,
            broken: Rc::default(),
            last: RefCell::default(),
            home_assistant,
        };
        let mut settings = rig.home_assistant.settings();
        settings.displays.target_display_id = Some(TV_SCREEN.to_owned());
        settings.displays.calibration_required = false;
        settings.control.connection_verified = true;
        settings.control.power_verified = true;
        settings.input.selection_verified = true;
        rig.edit(|it| *it = settings);
        rig
    }

    async fn started() -> Self {
        let mut rig = Self::new().await;
        rig.start().await;
        rig
    }

    /// Starts the engine and returns the first state.
    async fn start(&mut self) -> State {
        let (report, states) = unbounded_channel();
        self.states = states;
        let commands = self.waiting.take().expect("not started");
        let data = self.home_assistant.data();
        let log = Arc::new(Log::new(&data));
        let broken = Rc::clone(&self.broken);
        let engine = station::run(Rc::clone(&self.pc), data, log, commands, move |state| {
            assert!(!broken.get(), "a slip");
            let _ = report.send(state);
        });
        self.engine = Some(spawn_local(engine));
        self.until(|_| true).await
    }

    fn edit(&self, change: impl FnOnce(&mut Settings)) {
        let store = SettingsStore::new(&self.home_assistant.data());
        store.update(change).expect("saved");
    }

    fn saved(&self) -> Settings {
        let store = SettingsStore::new(&self.home_assistant.data());
        store.load().expect("readable")
    }

    fn way_back(&self) -> Option<String> {
        self.saved().audio.pending_restore_device_id
    }

    fn journal(&self) -> Journal {
        let journal = JournalStore::new(&self.home_assistant.data());
        journal.load().expect("readable")
    }

    fn log(&self) -> String {
        let log = self.home_assistant.data().logs().join("app.jsonl");
        fs::read_to_string(log).unwrap_or_default()
    }

    fn send(&self, command: Command) {
        self.room.send(command);
    }

    /// Waits for a state that is as wanted.
    async fn until(&mut self, wanted: impl Fn(&State) -> bool) -> State {
        let found = async {
            loop {
                let state = self.states.recv().await.expect("the engine runs");
                self.last.replace(Some(state.clone()));
                if wanted(&state) {
                    return state;
                }
            }
        };
        let found = timeout(LONG, found).await;
        found.unwrap_or_else(|_| panic!("last {:?}, did {:?}", self.last, self.room.done()))
    }

    /// Waits for the end of a switch, after it began.
    async fn switched(&mut self) -> State {
        self.until(|state| state.switching_to.is_some()).await;
        self.until(|state| state.switching_to.is_none()).await
    }

    /// The state after everything that happens within `time`.
    async fn after(&mut self, time: Duration) -> State {
        sleep(time).await;
        while let Ok(state) = self.states.try_recv() {
            self.last.replace(Some(state));
        }
        self.last.borrow().clone().expect("a state")
    }

    /// Waits until `step` was done.
    async fn done(&self, step: &str) {
        let done = timeout(LONG, self.room.until_done(step)).await;
        done.unwrap_or_else(|_| panic!("never {step}, but {:?}", self.room.done()));
    }

    async fn play(&mut self) -> State {
        self.send(Command::EnterPlay);
        let state = self.switched().await;
        assert_eq!((state.mode, &state.problem), (Mode::Play, &None));
        self.room.done();
        state
    }

    /// Waits for the engine to end, and returns how it did.
    async fn end(&mut self) -> Result<(), JoinError> {
        let engine = self.engine.take().expect("it was started");
        let ended = timeout(LONG, engine).await;
        ended
            .unwrap_or_else(|_| panic!("never ended, but {:?}", self.room.done()))
            .expect("no panic")
    }

    /// Waits for the engine to end as wanted, and returns how long that took.
    async fn ended(&mut self) -> Duration {
        let start = Instant::now();
        self.end().await.expect("no failure");
        start.elapsed()
    }

    async fn stop(&mut self) -> Duration {
        self.room.stop();
        self.ended().await
    }

    /// Starts the engine again, as after a crash or an exit.
    async fn restart(&mut self) -> State {
        if let Some(engine) = self.engine.take() {
            engine.abort();
        }
        self.waiting = Some(self.room.reconnect());
        self.start().await
    }
}

fn status(state: &State, name: &str) -> StatusLine {
    let line = state.status.iter().find(|line| line.name == name);
    line.expect("a line").clone()
}

/// `steps` with the keys in the place of `"KEYS"`.
fn steps(steps: &[&'static str]) -> Vec<&'static str> {
    steps
        .iter()
        .flat_map(|step| match *step {
            "KEYS" => KEYS.to_vec(),
            step => vec![step],
        })
        .collect()
}
