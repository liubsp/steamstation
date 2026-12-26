//! A made-up PC with a desk screen, a TV and Steam, which notes everything
//! that is done to it, in order.

use crate::engine::{
    blocking::{Exclusive, Result, quick},
    displays::{Displays, Screen},
    fake_home_assistant::{REMOTE, Reply, Request},
    log::Log,
    settings::DisplayQuality,
    settings_store::SettingsStore,
    sound::Sound,
    sound_devices::{AudioDevice, same_id},
    station::Pc,
    steam::{OPEN_BIG_PICTURE, Steam},
    storage::DataFolder,
};
use crate::protocol::{Command, Mode, Pins};
use serde_json::json;
use std::{
    cell::{Cell, RefCell},
    future::pending,
    rc::Rc,
    sync::{Arc, Mutex, MutexGuard, mpsc},
    time::Duration,
};
use tokio::{
    sync::{
        Notify,
        mpsc::{UnboundedReceiver, UnboundedSender, unbounded_channel},
    },
    time::{Instant, sleep},
};

pub const TV_SCREEN: &str = r"\\?\display#tv";
pub const DESK_SCREEN: &str = r"\\?\display#desk";

pub const UHD: DisplayQuality = DisplayQuality {
    width: 3840,
    height: 2160,
    refresh_rate: 120,
    hdr: true,
};
pub const HD: DisplayQuality = DisplayQuality {
    width: 1920,
    height: 1080,
    refresh_rate: 60,
    hdr: false,
};

/// What happens when a step is reached.
pub enum Twist {
    Fail,
    Panic,
    /// The step goes on until it is given up; this is why.
    Send(Command),
    Stop,
    /// The step goes on, whether it is given up or not, until the other end is
    /// dropped.
    Hang(mpsc::Receiver<()>),
}

#[derive(Clone)]
pub struct Room {
    things: Arc<Mutex<Things>>,
    noted: Arc<Notify>,
}

pub struct Things {
    done: Vec<String>,
    twists: Vec<(String, Twist)>,
    commands: Option<UnboundedSender<Command>>,
    /// The screens that are on.
    pub on: Vec<&'static str>,
    pub connected: Vec<&'static str>,
    pub sounds: Vec<&'static str>,
    pub sound: Option<String>,
    tv: &'static str,
    /// When a TV that was told to go off is.
    goes_off: Option<Instant>,
    /// Whether the TV does as it is told.
    pub tv_obeys: bool,
    pub home_assistant_works: bool,
}

/// How long the TV still says that it is on, and ignores being turned on, after
/// it was told to go off. Longer than turning on takes to believe it.
const WAY_DOWN: Duration = Duration::from_secs(5);

impl Things {
    /// What the TV says of itself.
    pub fn tv(&mut self) -> &'static str {
        if self.goes_off.is_some_and(|off| off <= Instant::now()) {
            (self.tv, self.goes_off) = ("off", None);
        }
        self.tv
    }

    /// Someone uses the TV's own remote.
    pub fn turn_tv_on_by_remote(&mut self) {
        self.tv = "on";
    }
}

/// Ids that differ only after a `#` are of one name.
pub fn device(id: &str) -> AudioDevice {
    let name = id.split('#').next().expect("a first part");
    AudioDevice {
        id: id.to_owned(),
        name: format!("The {name}"),
    }
}

impl Room {
    pub fn new(commands: UnboundedSender<Command>) -> Self {
        let things = Things {
            done: Vec::new(),
            twists: Vec::new(),
            commands: Some(commands),
            on: vec![DESK_SCREEN],
            connected: vec![DESK_SCREEN, TV_SCREEN],
            sounds: vec!["headset", "speakers"],
            sound: Some("headset".to_owned()),
            tv: "off",
            goes_off: None,
            tv_obeys: true,
            home_assistant_works: true,
        };
        Self {
            things: Arc::new(Mutex::new(things)),
            noted: Arc::default(),
        }
    }

    pub fn things(&self) -> MutexGuard<'_, Things> {
        self.things.lock().expect("the room")
    }

    /// Lets the next `step` go another way.
    pub fn twist(&self, step: &str, twist: Twist) {
        self.things().twists.push((step.to_owned(), twist));
    }

    pub fn send(&self, command: Command) {
        let commands = self.things().commands.clone();
        commands
            .expect("not stopped")
            .send(command)
            .expect("the engine runs");
    }

    /// Takes the commands of another engine.
    pub fn reconnect(&self) -> UnboundedReceiver<Command> {
        let (commands, waiting) = unbounded_channel();
        self.things().commands = Some(commands);
        waiting
    }

    /// Ends the commands, which stops the engine.
    pub fn stop(&self) {
        self.things().commands = None;
    }

    /// What was done since the last call.
    pub fn done(&self) -> Vec<String> {
        std::mem::take(&mut self.things().done)
    }

    pub fn has_done(&self, step: &str) -> bool {
        self.things().done.iter().any(|done| done == step)
    }

    /// Waits until `step` was done. Needs no time to pass, which it does not
    /// while a step hangs.
    pub async fn until_done(&self, step: &str) {
        while !self.has_done(step) {
            self.noted.notified().await;
        }
    }

    /// Notes a step, and returns its twist after doing what that asks for.
    fn note(&self, step: &str) -> Option<Twist> {
        self.things().done.push(step.to_owned());
        self.noted.notify_one();
        self.twisted(step)
    }

    fn twisted(&self, step: &str) -> Option<Twist> {
        let mut things = self.things();
        // A sound is noted with the way back.
        let short = step.split(',').next().expect("a first part");
        let index = things.twists.iter().position(|(it, _)| it == short)?;
        let (_, twist) = things.twists.remove(index);
        drop(things);
        match &twist {
            Twist::Send(command) => self.send(command.clone()),
            Twist::Stop => self.stop(),
            Twist::Fail | Twist::Panic | Twist::Hang(_) => {}
        }
        Some(twist)
    }

    /// Answers as Home Assistant does.
    pub fn answer(&self, request: &Request) -> Reply {
        if !self.things().home_assistant_works {
            return Reply::Status(500);
        }
        if request.method == "GET" {
            let mut things = self.things();
            return Reply::Json(match request.path.as_str() {
                "/api/" => json!({ "message": "API running." }),
                "/api/states" => json!([
                    { "entity_id": REMOTE, "attributes": { "friendly_name": "Living room TV", "supported_features": 4 } },
                    { "entity_id": "remote.den", "attributes": { "supported_features": 4 } },
                ]),
                _ => json!({ "state": things.tv() }),
            });
        }
        let service = request.path.rsplit('/').next().expect("a service");
        let step = match service {
            "turn_on" => "TV on",
            "turn_off" => "TV off",
            _ => request.body["command"].as_str().expect("a key"),
        };
        if let Some(Twist::Fail) = self.note(step) {
            return Reply::Status(500);
        }
        let mut things = self.things();
        let now = things.tv();
        match service {
            "turn_on" if things.tv_obeys && things.goes_off.is_none() => things.tv = "on",
            "turn_off" if things.tv_obeys && now == "on" => {
                things.goes_off.get_or_insert(Instant::now() + WAY_DOWN);
            }
            _ => {}
        }
        Reply::Json(json!([]))
    }
}

pub struct FakePc {
    room: Room,
    data: DataFolder,
    changes: Exclusive<()>,
    calls: Exclusive<()>,
    pub big_picture: Cell<bool>,
    /// Whether Big Picture opens and closes when it is asked to.
    pub steam_obeys: Cell<bool>,
    windows: RefCell<Arc<Notify>>,
}

impl FakePc {
    pub fn new(room: &Room, data: DataFolder, log: &Arc<Log>) -> Self {
        Self {
            room: room.clone(),
            data,
            changes: Exclusive::new(Arc::clone(log)),
            calls: Exclusive::new(Arc::clone(log)),
            big_picture: Cell::new(false),
            steam_obeys: Cell::new(true),
            windows: RefCell::default(),
        }
    }

    pub fn show_big_picture(&self, open: bool) {
        self.big_picture.set(open);
        self.windows.borrow().notify_one();
    }

    /// Does something as the real ones do: one thing at a time, on another
    /// thread, where giving it up ends only its waits.
    async fn change(
        &self,
        by: &Exclusive<()>,
        step: String,
        change: impl FnOnce(&mut Things) + Send + 'static,
    ) -> Result<()> {
        let room = self.room.clone();
        by.run(move |(), caller| {
            match room.note(&step) {
                Some(Twist::Fail) => return Err("It was refused.".into()),
                Some(Twist::Panic) => panic!("a slip"),
                Some(Twist::Send(_) | Twist::Stop) => caller.pause(Duration::from_secs(60))?,
                Some(Twist::Hang(end)) => {
                    let _ = end.recv();
                    room.note(&format!("{step} ends"));
                    caller.check()?;
                }
                None => {}
            }
            change(&mut room.things());
            Ok(())
        })
        .await?;
        // As fast as the fakes are, a switch could be over before anything else
        // gets its turn.
        sleep(Duration::from_millis(100)).await;
        Ok(())
    }
}

impl Pc for Rc<FakePc> {
    type Displays = FakePc;
    type Sound = FakePc;
    type Steam = FakePc;

    fn displays(&self) -> &FakePc {
        self
    }

    fn sound(&self) -> &FakePc {
        self
    }

    fn steam(&self) -> &FakePc {
        self
    }
}

impl Displays for FakePc {
    async fn list(&self) -> Result<Vec<Screen>> {
        let things = self.room.things();
        let screen = |(id, name, picture): (&'static str, &str, DisplayQuality)| {
            let active = things.on.contains(&id);
            Screen {
                id: id.to_owned(),
                name: name.to_owned(),
                active,
                modes: if active {
                    vec![picture, HD]
                } else {
                    Vec::new()
                },
                current: active.then_some(picture),
                hdr_supported: active && picture.hdr,
            }
        };
        Ok([(DESK_SCREEN, "Desk", HD), (TV_SCREEN, "TV", UHD)]
            .into_iter()
            .filter(|(id, ..)| things.connected.contains(id))
            .map(screen)
            .collect())
    }

    async fn switch(&self, to: Mode, play_screen: &str) -> Result<()> {
        assert_eq!(play_screen, TV_SCREEN);
        let (step, on) = match to {
            Mode::Play => ("show the TV", TV_SCREEN),
            Mode::Desktop => ("show the desk", DESK_SCREEN),
        };
        let change = |things: &mut Things| things.on = vec![on];
        self.change(&self.changes, step.to_owned(), change).await
    }

    async fn enable(&self, screen: &str) -> Result<()> {
        assert_eq!(screen, TV_SCREEN);
        let change = |things: &mut Things| things.on.push(TV_SCREEN);
        self.change(&self.changes, "enable the TV".to_owned(), change)
            .await
    }

    async fn apply_pins(&self, screen: &str, _: Pins) -> Result<DisplayQuality> {
        assert_eq!(screen, TV_SCREEN);
        self.change(&self.changes, "picture".to_owned(), |_| {})
            .await?;
        Ok(UHD)
    }

    async fn park_pointer(&self) -> Result<()> {
        self.change(&self.changes, "pointer".to_owned(), |_| {})
            .await
    }

    async fn idle(&self) {
        self.changes.idle().await;
    }
}

impl Sound for FakePc {
    async fn list(&self) -> Result<Vec<AudioDevice>> {
        let room = self.room.clone();
        quick(
            self.calls
                .run(move |(), _| Ok(room.things().sounds.iter().map(|id| device(id)).collect())),
        )
        .await
    }

    async fn default_output(&self) -> Result<Option<String>> {
        let room = self.room.clone();
        quick(self.calls.run(move |(), _| Ok(room.things().sound.clone()))).await
    }

    async fn set_default(&self, id: &str) -> Result<()> {
        if !self.room.things().sounds.contains(&id) {
            return Err("It is gone.".into());
        }
        let saved = SettingsStore::new(&self.data).load().expect("the settings");
        let way_back = saved.audio.pending_restore_device_id;
        let step = match way_back {
            Some(way_back) if !same_id(&way_back, id) => format!("sound {id}, back to {way_back}"),
            _ => format!("sound {id}"),
        };
        let id = id.to_owned();
        let change = move |things: &mut Things| things.sound = Some(id);
        quick(self.change(&self.calls, step, change)).await
    }
}

impl Steam for FakePc {
    type Subscription = ();

    fn is_big_picture_open(&self) -> bool {
        self.big_picture.get()
    }

    fn subscribe(&self, changed: Arc<Notify>) -> Result<()> {
        if let Some(Twist::Fail) = self.room.twisted("watch Steam") {
            return Err("No events.".into());
        }
        self.windows.replace(changed);
        Ok(())
    }

    async fn bring_to_front(&self) -> bool {
        match self.room.note("to the front") {
            None => true,
            Some(Twist::Fail) => false,
            Some(_) => pending().await,
        }
    }

    async fn open(&self, address: &'static str) -> Result<()> {
        let open = address == OPEN_BIG_PICTURE;
        let step = if open {
            "open Big Picture"
        } else {
            "close Big Picture"
        };
        self.room.note(step);
        if self.steam_obeys.get() {
            self.show_big_picture(open);
        }
        Ok(())
    }
}
