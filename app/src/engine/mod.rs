//! The engine: owns the settings and does the switching, on a thread of its own.
//! Commands go in, and its whole state comes out after each change.

mod blocking;
mod commands;
mod diagnostics;
mod displays;
#[cfg(test)]
mod fake_home_assistant;
mod health;
mod home_assistant;
mod journal;
mod log;
mod play_sound;
mod redact;
mod settings;
mod settings_store;
mod sound;
mod sound_devices;
mod station;
mod status;
mod steam;
mod steam_watch;
mod storage;
mod switching;
#[cfg(test)]
mod tests;
mod token;
mod tv;
mod tv_power;
mod tv_tests;
mod view;

use self::{
    blocking::panic_text,
    log::Log,
    station::{ThisPc, run_here},
    storage::DataFolder,
};
use crate::protocol::{Command, State};
use std::{
    panic::{AssertUnwindSafe, catch_unwind},
    rc::Rc,
    sync::{
        Arc,
        mpsc::{self, Receiver},
    },
    thread,
    time::{Duration, Instant},
};
use tokio::sync::mpsc::{UnboundedReceiver, UnboundedSender, unbounded_channel};

/// The engine takes up to 20 seconds to bring the desktop back when it is
/// stopped while entering Play mode.
const STOP_TIMEOUT: Duration = Duration::from_secs(25);

#[derive(Debug)]
pub enum EngineEvent {
    State(Box<State>),
    /// The engine has ended unasked, and what the user can do. It is not started
    /// again.
    Down(String),
}

pub struct Engine {
    /// Dropped to stop the engine.
    commands: Option<UnboundedSender<Command>>,
    /// Ends with the engine.
    events: Receiver<EngineEvent>,
}

impl Engine {
    /// Starts the engine. `wake` is called after each event.
    pub fn start(wake: impl Fn() + Send + 'static) -> Self {
        let (commands, received) = unbounded_channel();
        let (sender, events) = mpsc::channel();
        thread::spawn(move || {
            let report = Rc::new(move |event| {
                // Without a receiver the app is exiting.
                let _ = sender.send(event);
                wake();
            });
            let states = Rc::clone(&report);
            let state = move |state| states(EngineEvent::State(Box::new(state)));
            if let Err(reason) = run(received, state) {
                report(EngineEvent::Down(format!(
                    "{reason} Exit SteamStation and start it again. If your screens are wrong then, choose Desktop, or press Win+P."
                )));
            }
        });
        Self {
            commands: Some(commands),
            events,
        }
    }

    #[must_use]
    pub fn next_event(&self) -> Option<EngineEvent> {
        self.events.try_recv().ok()
    }

    /// Sends a command, or drops it if the engine has ended.
    pub fn send(&self, command: Command) {
        if let Some(commands) = &self.commands {
            let _ = commands.send(command);
        }
    }
}

impl Drop for Engine {
    /// Lets the engine finish, but not for ever: a call into Windows may hang,
    /// and the end of the process ends that too.
    fn drop(&mut self) {
        self.commands = None;
        let deadline = Instant::now() + STOP_TIMEOUT;
        let left = || deadline.saturating_duration_since(Instant::now());
        while self.events.recv_timeout(left()).is_ok() {}
    }
}

/// Runs the engine until it is stopped, or returns why it ended before.
fn run(
    commands: UnboundedReceiver<Command>,
    report: impl Fn(State) + 'static,
) -> Result<(), String> {
    let data = DataFolder::from_environment()
        .map_err(|error| format!("The folder of the settings was not found: {error}"))?;
    let log = Arc::new(Log::new(&data));
    let engine = || run_here(ThisPc::new(&log), data, Arc::clone(&log), commands, report);
    let error = match catch_unwind(AssertUnwindSafe(engine)) {
        Ok(Ok(())) => return Ok(()),
        Ok(Err(error)) => error.to_string(),
        Err(panic) => format!("Panicked: {}", panic_text(&*panic)),
    };
    log.error("EngineFailed", &error);
    Err("SteamStation stopped working because of an error.".to_owned())
}
