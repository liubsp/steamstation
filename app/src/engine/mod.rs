//! Runs the engine as a child process and carries the lines between. The
//! modules are the parts of its successor in this program, not used yet.

pub mod blocking;
mod commands;
pub mod diagnostics;
pub mod displays;
#[cfg(test)]
mod fake_home_assistant;
pub mod health;
pub mod home_assistant;
pub mod journal;
pub mod log;
mod play_sound;
pub mod redact;
pub mod settings;
pub mod settings_store;
pub mod sound;
pub mod sound_devices;
pub mod station;
mod status;
pub mod steam;
mod steam_watch;
pub mod storage;
mod switching;
#[cfg(test)]
mod tests;
pub mod token;
pub mod tv;
mod tv_power;
mod tv_tests;
mod view;

use crate::protocol::{Command, State};
use std::{
    io::{BufRead, BufReader, Write},
    os::windows::process::CommandExt,
    path::PathBuf,
    process::{Child, ChildStdin, Stdio},
    sync::{
        Arc, Mutex, MutexGuard, PoisonError,
        mpsc::{self, Receiver, RecvTimeoutError, Sender},
    },
    thread,
    time::{Duration, Instant},
};
use windows::Win32::System::Threading::CREATE_NO_WINDOW;

const PROGRAM: &str = "SteamStation.Engine.exe";
/// Names another engine program, for development.
const PROGRAM_VARIABLE: &str = "STEAMSTATION_ENGINE";
const SLOWEST_RESTART: Duration = Duration::from_secs(30);
/// An engine that ran this long had started well.
const STABLE: Duration = Duration::from_secs(60);
/// The engine takes up to 20 seconds to bring the desktop back when it is
/// stopped while entering Play mode.
const STOP_TIMEOUT: Duration = Duration::from_secs(25);

#[derive(Debug)]
pub enum EngineEvent {
    State(Box<State>),
    /// The engine is not running, and why. It is started again.
    Down(String),
}

struct Running {
    child: Child,
    input: Option<ChildStdin>,
}

type Shared = Arc<Mutex<Option<Running>>>;

pub struct Engine {
    running: Shared,
    events: Receiver<EngineEvent>,
    /// Dropped to stop starting the engine again.
    stop: Option<Sender<()>>,
    stopped: Receiver<()>,
}

impl Engine {
    /// Starts the engine, and again whenever it ends. `wake` is called after
    /// each event.
    pub fn start(wake: impl Fn() + Send + 'static) -> Self {
        let running = Shared::default();
        let (event_sender, events) = mpsc::channel();
        let (stop, stopping) = mpsc::channel();
        let (stopped_sender, stopped) = mpsc::channel();
        let shared = Arc::clone(&running);
        thread::spawn(move || {
            supervise(&shared, &stopping, &|event| {
                // Without a receiver the app is exiting.
                let _ = event_sender.send(event);
                wake();
            });
            drop(stopped_sender);
        });
        Self {
            running,
            events,
            stop: Some(stop),
            stopped,
        }
    }

    #[must_use]
    pub fn next_event(&self) -> Option<EngineEvent> {
        self.events.try_recv().ok()
    }

    /// Sends a command, or drops it while the engine is not running: what it
    /// referred to is gone.
    pub fn send(&self, command: &Command) {
        let mut line = serde_json::to_vec(command).expect("commands are plain data");
        line.push(b'\n');
        if let Some(input) = lock(&self.running)
            .as_mut()
            .and_then(|running| running.input.as_mut())
        {
            // A broken pipe shows as the engine ending.
            let _ = input.write_all(&line);
        }
    }

    #[must_use]
    pub fn process_id(&self) -> Option<u32> {
        lock(&self.running)
            .as_ref()
            .map(|running| running.child.id())
    }
}

impl Drop for Engine {
    /// Asks the engine to finish by closing its input, and ends it if it does
    /// not.
    fn drop(&mut self) {
        self.stop = None;
        if let Some(running) = lock(&self.running).as_mut() {
            running.input = None;
        }
        if self.stopped.recv_timeout(STOP_TIMEOUT) == Err(RecvTimeoutError::Timeout)
            && let Some(running) = lock(&self.running).as_mut()
        {
            let _ = running.child.kill();
        }
    }
}

fn lock(shared: &Shared) -> MutexGuard<'_, Option<Running>> {
    shared.lock().unwrap_or_else(PoisonError::into_inner)
}

fn supervise(shared: &Shared, stopping: &Receiver<()>, report: &dyn Fn(EngineEvent)) {
    let mut wait = Duration::from_secs(1);
    loop {
        let started = Instant::now();
        let reason = match run(shared, report) {
            Ok(()) => "Its engine stopped unexpectedly and is starting again.".to_owned(),
            Err(error) => error,
        };
        if started.elapsed() > STABLE {
            wait = Duration::from_secs(1);
        }
        // Checked before reporting, so that a wanted end is no problem.
        if stopping.try_recv() == Err(mpsc::TryRecvError::Disconnected) {
            return;
        }
        report(EngineEvent::Down(reason));
        if stopping.recv_timeout(wait) == Err(RecvTimeoutError::Disconnected) {
            return;
        }
        wait = (wait * 2).min(SLOWEST_RESTART);
    }
}

/// Runs the engine once, until it ends.
fn run(shared: &Shared, report: &dyn Fn(EngineEvent)) -> Result<(), String> {
    let program = program()?;
    let mut child = std::process::Command::new(&program)
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::null())
        .creation_flags(CREATE_NO_WINDOW.0)
        .spawn()
        .map_err(|error| format!("{PROGRAM} could not be started: {error}"))?;
    let output = child.stdout.take().expect("the output is piped");
    let input = child.stdin.take();
    *lock(shared) = Some(Running { child, input });
    for line in BufReader::new(output).lines() {
        let Ok(line) = line else { break };
        match serde_json::from_str(&line) {
            Ok(state) => report(EngineEvent::State(Box::new(state))),
            // Only a mismatched pair of programs gets here.
            Err(error) => {
                report(EngineEvent::Down(format!(
                    "{PROGRAM} belongs to another version of SteamStation ({error}). Install SteamStation again."
                )));
            }
        }
    }
    // The output has ended, so the engine is ending too.
    let running = lock(shared).take();
    if let Some(mut running) = running {
        running.input = None;
        let _ = running.child.wait();
    }
    Ok(())
}

fn program() -> Result<PathBuf, String> {
    if let Some(program) = std::env::var_os(PROGRAM_VARIABLE) {
        return Ok(program.into());
    }
    std::env::current_exe()
        .map(|own| own.with_file_name(PROGRAM))
        .map_err(|error| format!("The program folder could not be read: {error}"))
}
