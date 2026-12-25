#![windows_subsystem = "windows"]
// The program is named as the user sees it.
#![allow(non_snake_case)]

use std::{
    process::ExitCode,
    time::{Duration, Instant},
};
use steamstation::{
    activation::Activation,
    ui,
    windows::{instance::InstanceMutex, window},
};

/// How long a launch waits for an app that is starting or exiting.
const HANDOVER_TIMEOUT: Duration = Duration::from_secs(30);

fn main() -> ExitCode {
    let activation = Activation::from_args(std::env::args().skip(1));
    let result = start(activation);
    match result {
        Ok(()) => ExitCode::SUCCESS,
        Err(error) => {
            window::show_error(&error);
            ExitCode::FAILURE
        }
    }
}

fn start(activation: Activation) -> Result<(), String> {
    let deadline = Instant::now() + HANDOVER_TIMEOUT;
    loop {
        match InstanceMutex::claim().map_err(|error| error.to_string())? {
            // Nothing is running that could exit.
            Some(_) if activation == Activation::Exit => return Ok(()),
            Some(_instance) => return ui::run(activation),
            None => {}
        }
        let taken = window::forward(activation)
            .map_err(|error| format!("The running SteamStation did not answer: {error}"))?;
        if taken {
            return Ok(());
        }
        if Instant::now() > deadline {
            return Err("SteamStation is still closing. Try again in a moment.".to_owned());
        }
        std::thread::sleep(Duration::from_millis(100));
    }
}
