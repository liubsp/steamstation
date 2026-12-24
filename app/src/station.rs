//! What the tray shows of the engine's state: the icon, its tooltip, and
//! which changes are worth a notification.

use crate::protocol::{Mode, State};

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum TrayImage {
    Desktop,
    Play,
    Switching,
    Problem,
}

/// Something the user should know is wrong.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Trouble {
    pub title: &'static str,
    pub text: String,
}

/// The engine as the app knows it.
#[derive(Clone, Debug, Default)]
pub struct Station {
    /// The last state the engine reported; `None` until the first.
    pub state: Option<State>,
    /// Why the engine is not running, while it is not.
    pub down: Option<String>,
}

impl Station {
    /// Takes over a new state and returns what to notify the user of: a
    /// problem that was not there before.
    pub fn update(&mut self, state: State) -> Option<Trouble> {
        let before = self.trouble();
        let first = self.state.is_none();
        let was_switching = self
            .state
            .as_ref()
            .is_some_and(|state| state.switching_to.is_some());
        self.down = None;
        self.state = Some(state);
        let state = self.state.as_ref()?;
        let wanted = !first && state.notifications && state.switching_to.is_none();
        // The same failure of another try is news too.
        let failed_again = was_switching && state.problem.is_some();
        self.trouble()
            .filter(|now| wanted && (failed_again || before.as_ref() != Some(now)))
    }

    /// Returns what to notify the user of, once until the engine runs again.
    pub fn engine_down(&mut self, reason: String) -> Option<Trouble> {
        let notify =
            self.down.is_none() && self.state.as_ref().is_none_or(|state| state.notifications);
        // Whatever it was doing has ended with it.
        if let Some(state) = &mut self.state {
            state.switching_to = None;
        }
        self.down = Some(reason);
        self.trouble().filter(|_| notify)
    }

    /// What is wrong now, the most serious first.
    #[must_use]
    pub fn trouble(&self) -> Option<Trouble> {
        let state = self.state.as_ref();
        let (title, text) = if let Some(down) = &self.down {
            ("SteamStation can't switch now", down)
        } else if let Some(problem) = state.and_then(|state| state.problem.as_ref()) {
            ("The last switch failed", problem)
        } else {
            ("The TV can't be controlled now", state?.health.as_ref()?)
        };
        Some(Trouble {
            title,
            text: text.clone(),
        })
    }

    #[must_use]
    pub fn image(&self) -> TrayImage {
        let Some(state) = &self.state else {
            return if self.down.is_some() {
                TrayImage::Problem
            } else {
                TrayImage::Desktop
            };
        };
        match state.mode {
            _ if state.switching_to.is_some() => TrayImage::Switching,
            _ if self.trouble().is_some() => TrayImage::Problem,
            Mode::Desktop => TrayImage::Desktop,
            Mode::Play => TrayImage::Play,
        }
    }

    #[must_use]
    pub fn tooltip(&self) -> String {
        let line = match &self.state {
            Some(state) if state.switching_to.is_some() => state.message.clone(),
            state => match (self.trouble(), state) {
                (Some(trouble), _) => trouble.text,
                (None, Some(state)) => mode_name(state.mode).to_owned(),
                (None, None) => "Starting".to_owned(),
            },
        };
        format!("SteamStation\n{line}")
    }
}

#[must_use]
pub fn mode_name(mode: Mode) -> &'static str {
    match mode {
        Mode::Desktop => "Desktop",
        Mode::Play => "Play mode",
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn state() -> State {
        serde_json::from_str(include_str!("../../tests/fixtures/engine/state.json")).unwrap()
    }

    fn with(change: impl FnOnce(&mut State)) -> State {
        let mut state = state();
        change(&mut state);
        state
    }

    #[test]
    fn a_problem_is_notified_once_and_again_after_it_was_gone() {
        let failed = || with(|state| state.problem = Some("The TV did not turn on.".into()));
        let mut station = Station::default();
        assert_eq!(station.update(state()), None);
        assert_eq!(
            station.update(failed()).unwrap().text,
            "The TV did not turn on."
        );
        assert_eq!(station.update(failed()), None);
        assert_eq!(station.update(state()), None);
        assert!(station.update(failed()).is_some());
    }

    #[test]
    fn the_same_failure_of_another_try_is_notified_again() {
        let failed = || with(|state| state.problem = Some("The TV did not turn on.".into()));
        let mut station = Station::default();
        station.update(state());
        assert!(station.update(failed()).is_some());
        let mut retry = failed();
        retry.switching_to = Some(Mode::Play);
        assert_eq!(station.update(retry), None);
        assert!(station.update(failed()).is_some());
    }

    #[test]
    fn nothing_is_notified_when_the_user_turned_it_off() {
        let mut station = Station::default();
        station.update(state());
        let lost = with(|state| {
            state.health = Some("Home Assistant is unreachable".into());
            state.notifications = false;
        });
        assert_eq!(station.update(lost), None);
        assert_eq!(station.image(), TrayImage::Problem);
        assert_eq!(station.engine_down("It stopped.".into()), None);
    }

    #[test]
    fn a_stopped_engine_outranks_what_it_last_said() {
        let mut station = Station::default();
        station.update(with(|state| state.switching_to = Some(Mode::Play)));
        assert_eq!(station.image(), TrayImage::Switching);
        assert!(station.engine_down("It stopped.".into()).is_some());
        assert_eq!(station.engine_down("It stopped.".into()), None);
        assert_eq!(station.image(), TrayImage::Problem);
        assert_eq!(station.tooltip(), "SteamStation\nIt stopped.");
        station.update(with(|state| state.mode = Mode::Play));
        assert_eq!(
            (station.image(), station.tooltip().as_str()),
            (TrayImage::Play, "SteamStation\nPlay mode")
        );
    }
}
