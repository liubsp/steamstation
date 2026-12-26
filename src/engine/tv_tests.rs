//! The tests in Settings, which switch the real TV.

use super::{
    station::{Done, Pc, Station},
    switching::Unfinished,
    tv::{NotSetUp, PowerError, Tv},
    view::View,
};
use crate::protocol::{Check, CheckState, Mode};
use std::rc::Rc;
use tokio::task::AbortHandle;

pub(super) struct RunningTest {
    task: AbortHandle,
    /// The TV, if the test turns it on.
    turns_on: Option<Rc<Tv>>,
}

impl<P: Pc> Station<P> {
    /// Says why a test, or anything else that would get in the way of a switch,
    /// has to wait.
    pub fn must_wait(&self) -> bool {
        let testing = self.test.borrow();
        let reason = if self.is_switching() {
            "Wait until the switch is finished."
        } else if testing
            .as_ref()
            .is_some_and(|test| !test.task.is_finished())
        {
            "Wait until the running test is finished."
        } else {
            return false;
        };
        self.show(|view| view.notify(false, reason));
        true
    }

    /// Gives up the running test. A TV it turned on is off again after the
    /// switch that comes instead, or before the engine ends.
    pub fn give_up_test(&self) {
        let test = self.test.take();
        let Some(test) = test.filter(|test| !test.task.is_finished()) else {
            return;
        };
        test.task.abort();
        self.show(show_no_running_test);
        if let Some(tv) = test.turns_on {
            self.unfinished.replace(Some(Unfinished {
                play_screen: None,
                tv: Some(tv),
            }));
        }
    }

    /// Asks for the tests again, as the settings they proved have changed.
    pub fn forget_tests(&self) {
        self.show(|view| {
            view.power = Check::idle();
            view.input = Check::idle();
        });
    }

    pub fn test_power(self: &Rc<Self>, command: &str) {
        if self.must_wait() {
            return;
        }
        if self.look(View::shown_mode) == Mode::Play {
            self.show(|view| {
                view.notify(
                    false,
                    "The test turns the TV off, and it is the only screen in use. Return to the desktop first.",
                );
            });
            return;
        }
        self.show(|view| {
            view.power =
                Check::running("Turning the TV on and off again. This takes about a minute…");
        });
        let used = self.settings();
        let tv = Tv::new(&used, self.tokens.clone()).map(Rc::new);
        let turns_on = tv.as_ref().ok().cloned();
        let station = Rc::clone(self);
        let task = self.start(command, async move {
            let result = station.turn_on_and_off(tv).await;
            station.test.take();
            if !used.same_tv(&station.settings()) {
                station.show(show_no_running_test);
                return Ok(());
            }
            let worked = result.is_ok();
            let text = result.err();
            station.show(|view| {
                view.power = Check::finished(
                    worked,
                    text.unwrap_or_else(|| "The TV turned on and off as asked.".to_owned()),
                );
            });
            // A failure now does not undo what has worked before: the TV may
            // only be out of reach for a moment.
            if worked {
                station.edit(|settings| settings.control.power_verified = true)?;
            }
            station.refresh().await;
            Ok(())
        });
        self.test.replace(Some(RunningTest { task, turns_on }));
    }

    pub fn test_input(self: &Rc<Self>, command: &str) {
        if self.must_wait() {
            return;
        }
        let used = self.settings();
        let number = used.input.tcl_hdmi_number;
        self.show(|view| view.input = Check::running(format!("Selecting HDMI {number}…")));
        let tv = Tv::new(&used, self.tokens.clone());
        let station = Rc::clone(self);
        let task = self.start(command, async move {
            let result = match tv {
                Ok(tv) => tv.select_input().await.map_err(|error| error.to_string()),
                Err(NotSetUp::Connection) => Err("Configure Home Assistant first.".to_owned()),
                Err(_) => Err(NotSetUp::Input.to_string()),
            };
            station.test.take();
            if !used.same_tv(&station.settings()) {
                station.show(show_no_running_test);
                return Ok(());
            }
            station.show(|view| {
                view.input = match &result {
                    Ok(()) => Check::finished(
                        true,
                        format!("HDMI {number} was selected. Check that the TV shows this PC."),
                    ),
                    Err(error) => Check::finished(false, error),
                };
            });
            if result.is_ok() {
                station.edit(|settings| settings.input.selection_verified = true)?;
            }
            Done::Ok(())
        });
        self.test.replace(Some(RunningTest {
            task,
            turns_on: None,
        }));
    }

    async fn turn_on_and_off(&self, tv: Result<Rc<Tv>, NotSetUp>) -> Result<(), String> {
        let tv = tv.map_err(|_| "Configure Home Assistant and select a remote first.")?;
        let explain = |error: PowerError| match error {
            PowerError::NotReached {
                turning_on: true, ..
            } => format!("Power on failed: {error}"),
            PowerError::NotReached { .. } => format!("Power off failed: {error}"),
            PowerError::HomeAssistant(error) => error.to_string(),
        };
        self.wait_until_off().await;
        tv.turn_on().await.map_err(explain)?;
        self.turn_off(&tv).await.map_err(explain)
    }
}

/// For a test whose result means nothing any more.
fn show_no_running_test(view: &mut View) {
    for check in [&mut view.power, &mut view.input] {
        if check.state == CheckState::Running {
            *check = Check::idle();
        }
    }
}
