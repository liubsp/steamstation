//! Switches the TV through Home Assistant and proves that it obeyed.

use super::{
    home_assistant::{Error, HomeAssistant},
    settings::{Input, Settings, TCL_GOOGLE_TV, Timings},
    token::TokenStore,
};
use serde_json::json;
use std::{fmt, time::Duration};
use tokio::time::{Instant, sleep};

/// How often the TV's state is read while waiting for it.
const POLL: Duration = Duration::from_secs(1);

pub struct Tv {
    home_assistant: HomeAssistant,
    power: Entity,
    /// Tells whether the TV is on.
    state: String,
    /// Takes the keys, and switches the TV off.
    remote: Entity,
    input: Input,
    timings: Timings,
}

struct Entity {
    domain: String,
    id: String,
}

/// What still has to be chosen before the TV can be switched.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum NotSetUp {
    Connection,
    Power,
    Input,
}

impl fmt::Display for NotSetUp {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        formatter.write_str(match self {
            Self::Connection => "Configure the Home Assistant connection first.",
            Self::Power => "Select and test a TV power controller first.",
            Self::Input => "Enter the TCL remote entity and an HDMI number from 1 to 4.",
        })
    }
}

#[derive(Debug)]
pub enum PowerError {
    /// The TV was in this state when the time was up.
    NotReached {
        turning_on: bool,
        state: String,
    },
    HomeAssistant(Error),
}

impl From<Error> for PowerError {
    fn from(error: Error) -> Self {
        Self::HomeAssistant(error)
    }
}

impl fmt::Display for PowerError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::NotReached { turning_on, state } => write!(
                formatter,
                "{} remained in Home Assistant state '{state}' until the configured timeout.",
                if *turning_on { "Power-on" } else { "Power-off" }
            ),
            Self::HomeAssistant(error) => error.fmt(formatter),
        }
    }
}

impl std::error::Error for PowerError {}

impl Tv {
    pub fn new(settings: &Settings, tokens: TokenStore) -> Result<Self, NotSetUp> {
        let (control, input) = (&settings.control, &settings.input);
        let home_assistant =
            HomeAssistant::new(control, tokens).map_err(|_| NotSetUp::Connection)?;
        if input.provider_id != TCL_GOOGLE_TV {
            return Err(NotSetUp::Power);
        }
        let power = Entity::parse(control.power_entity_id.as_deref()).ok_or(NotSetUp::Power)?;
        let remote = Entity::parse(input.remote_entity_id.as_deref())
            .filter(|_| (1..=4).contains(&input.tcl_hdmi_number))
            .ok_or(NotSetUp::Input)?;
        Ok(Self {
            home_assistant,
            state: control
                .state_entity_id
                .clone()
                .filter(|state| !state.trim().is_empty())
                .unwrap_or_else(|| power.id.clone()),
            power,
            remote,
            input: input.clone(),
            timings: settings.timings.clone(),
        })
    }

    /// Turns the TV on and waits until it has been ready for a moment.
    pub async fn turn_on(&self) -> Result<(), PowerError> {
        self.switch(&self.power, "turn_on").await?;
        let timings = &self.timings;
        sleep(Duration::from_secs(timings.power_command_delay_seconds)).await;
        self.wait_until(
            true,
            &self.state,
            POLL * u32::try_from(timings.ready_confirmations.saturating_sub(1)).unwrap_or(u32::MAX),
            Duration::from_secs(timings.ready_timeout_seconds),
        )
        .await
    }

    /// Turns the TV off and waits until it has stayed off for a while: one that
    /// is still going down may report itself on again.
    pub async fn turn_off(&self) -> Result<(), PowerError> {
        self.switch(&self.remote, "turn_off").await?;
        let timings = &self.timings;
        sleep(Duration::from_secs(timings.power_off_initial_delay_seconds)).await;
        self.wait_until(
            false,
            &self.remote.id,
            Duration::from_secs(timings.power_off_stable_seconds),
            Duration::from_secs(timings.power_off_timeout_seconds),
        )
        .await
    }

    async fn switch(&self, entity: &Entity, service: &str) -> Result<(), Error> {
        self.home_assistant
            .call(&entity.domain, service, json!({ "entity_id": entity.id }))
            .await
    }

    async fn wait_until(
        &self,
        on: bool,
        entity: &str,
        stable: Duration,
        limit: Duration,
    ) -> Result<(), PowerError> {
        let deadline = Instant::now() + limit;
        let mut since: Option<Instant> = None;
        let mut state = "unknown".to_owned();
        while Instant::now() <= deadline {
            state = self.home_assistant.state(entity).await?;
            if is(on, &state) {
                if since.get_or_insert_with(Instant::now).elapsed() >= stable {
                    return Ok(());
                }
            } else {
                since = None;
            }
            sleep(POLL).await;
        }
        Err(PowerError::NotReached {
            turning_on: on,
            state,
        })
    }

    /// Selects the HDMI input through the TV's own menu.
    pub async fn select_input(&self) -> Result<(), Error> {
        let settle = Duration::from_millis(self.input.tcl_menu_start_delay_milliseconds);
        let open = Duration::from_millis(self.input.tcl_menu_open_delay_milliseconds);
        let step = Duration::from_secs_f64(self.input.tcl_menu_key_delay_seconds);
        // The first Home may be consumed while waking or leaving an external
        // input. After it settles, a second idempotent Home establishes the
        // launcher so the selector opens with its stable first-item selection.
        self.press("HOME", settle).await?;
        self.press("HOME", settle).await?;
        // F3 requests the input selector. Its delay starts only after that
        // request completes and is the sole wait before the first Right.
        self.press("F3", open).await?;
        // Three items come before HDMI 1.
        for _ in 0..self.input.tcl_hdmi_number + 2 {
            self.press("DPAD_RIGHT", step).await?;
        }
        self.press("DPAD_CENTER", step).await
    }

    async fn press(&self, key: &str, wait: Duration) -> Result<(), Error> {
        let data = json!({ "entity_id": self.remote.id, "command": key });
        self.home_assistant
            .call("remote", "send_command", data)
            .await?;
        sleep(wait).await;
        Ok(())
    }
}

impl Entity {
    fn parse(id: Option<&str>) -> Option<Self> {
        let id = id?;
        let (domain, _) = id.split_once('.')?;
        Some(Self {
            domain: domain.to_owned(),
            id: id.to_owned(),
        })
    }
}

/// Whether a state means on, or off. Some, such as `unavailable`, mean neither.
fn is(on: bool, state: &str) -> bool {
    let state = state.trim().to_ascii_lowercase();
    match state.as_str() {
        "off" | "standby" => !on,
        "" | "unavailable" | "unknown" => false,
        _ => on,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::engine::fake_home_assistant::{FakeHomeAssistant, REMOTE, Reply};
    use serde_json::Value;

    /// A Home Assistant whose TV is in the next of `states` at each look, and
    /// stays in the last.
    async fn with_states(states: &'static [&'static str]) -> FakeHomeAssistant {
        let mut looks = 0;
        FakeHomeAssistant::start(move |request| {
            if request.method == "POST" {
                return Reply::Json(json!([]));
            }
            let state = states[looks.min(states.len() - 1)];
            looks += 1;
            Reply::Json(json!({ "state": state }))
        })
        .await
    }

    fn tv(fake: &FakeHomeAssistant, change: impl FnOnce(&mut Settings)) -> Tv {
        let mut settings = fake.settings();
        change(&mut settings);
        Tv::new(&settings, fake.tokens()).expect("set up")
    }

    /// When the TV was looked at, since `start`.
    fn looks(fake: &FakeHomeAssistant, start: Instant) -> Vec<Duration> {
        fake.requests()
            .iter()
            .filter(|request| request.method == "GET")
            .map(|request| request.at - start)
            .collect()
    }

    #[tokio::test(start_paused = true)]
    async fn the_tv_is_on_once_it_was_ready_twice_in_a_row() {
        let fake = with_states(&["off", "paused", "unavailable", "Buffering", "on"]).await;
        let start = Instant::now();
        tv(&fake, |_| {}).turn_on().await.expect("on");
        let looks = looks(&fake, start);
        assert_eq!(looks.len(), 5);
        assert!(looks[0] >= Duration::from_secs(3), "{looks:?}");
    }

    #[tokio::test(start_paused = true)]
    async fn the_tv_is_off_once_it_stayed_off() {
        let fake = with_states(&["off", "on", "standby", "off"]).await;
        let start = Instant::now();
        tv(&fake, |_| {}).turn_off().await.expect("off");
        let looks = looks(&fake, start);
        assert!(looks[0] >= Duration::from_secs(8), "{looks:?}");
        let last = looks[looks.len() - 1];
        assert!(last - looks[2] >= Duration::from_secs(8), "{looks:?}");
        assert!(last - looks[2] < Duration::from_secs(10), "{looks:?}");
    }

    #[tokio::test(start_paused = true)]
    async fn a_tv_that_does_not_obey_is_an_error_with_its_state() {
        let fake = with_states(&["off", "Standby"]).await;
        let start = Instant::now();
        let error = tv(&fake, |_| {}).turn_on().await.expect_err("still off");
        assert_eq!(
            error.to_string(),
            "Power-on remained in Home Assistant state 'Standby' until the configured timeout."
        );
        assert!(start.elapsed() >= Duration::from_secs(33));
        assert!(start.elapsed() < Duration::from_secs(36));

        let fake = with_states(&["unavailable"]).await;
        let error = tv(&fake, |_| {}).turn_off().await.expect_err("unknown");
        assert!(matches!(
            error,
            PowerError::NotReached { turning_on: false, state } if state == "unavailable"
        ));
    }

    #[tokio::test(start_paused = true)]
    async fn an_error_of_home_assistant_ends_the_wait() {
        let fake = FakeHomeAssistant::start(|_| Reply::Status(500)).await;
        let error = tv(&fake, |_| {}).turn_on().await.expect_err("refused");
        assert_eq!(error.to_string(), "Home Assistant returned 500.");
        assert_eq!(fake.requests().len(), 1);
    }

    #[tokio::test(start_paused = true)]
    async fn the_chosen_entities_switch_the_tv() {
        let fake = with_states(&["on", "on", "off"]).await;
        let tv = tv(&fake, |settings| {
            settings.control.power_entity_id = Some("switch.tv_plug".to_owned());
            settings.control.state_entity_id = Some("media_player.tv".to_owned());
        });
        tv.turn_on().await.expect("on");
        tv.turn_off().await.expect("off");
        let requests = fake.requests();
        let sent: Vec<(&str, &Value)> = requests
            .iter()
            .filter(|request| request.method == "POST")
            .map(|request| (request.path.as_str(), &request.body))
            .collect();
        assert_eq!(
            sent,
            [
                (
                    "/api/services/switch/turn_on",
                    &json!({ "entity_id": "switch.tv_plug" })
                ),
                (
                    "/api/services/remote/turn_off",
                    &json!({ "entity_id": REMOTE })
                ),
            ]
        );
        assert_eq!(requests[1].path, "/api/states/media_player.tv");
        let last = requests.last().expect("a look");
        assert_eq!(last.path, format!("/api/states/{REMOTE}"));
    }

    #[tokio::test(start_paused = true)]
    async fn an_hdmi_input_is_selected_through_the_menu_of_the_tv() {
        for (hdmi, rights) in [(1, 3), (2, 4), (3, 5), (4, 6)] {
            let fake = with_states(&["on"]).await;
            let tv = tv(&fake, |settings| {
                settings.input.tcl_hdmi_number = hdmi;
                settings.input.tcl_menu_start_delay_milliseconds = 1500;
                settings.input.tcl_menu_open_delay_milliseconds = 2500;
                settings.input.tcl_menu_key_delay_seconds = 0.3;
            });
            let start = Instant::now();
            tv.select_input().await.expect("selected");
            let end = Instant::now();
            let requests = fake.requests();
            let keys: Vec<&str> = requests
                .iter()
                .map(|request| {
                    assert_eq!(request.path, "/api/services/remote/send_command");
                    assert_eq!(request.body["entity_id"], REMOTE);
                    request.body["command"].as_str().expect("a key")
                })
                .collect();
            let mut expected = vec!["HOME", "HOME", "F3"];
            expected.extend(vec!["DPAD_RIGHT"; rights]);
            expected.push("DPAD_CENTER");
            assert_eq!(keys, expected);
            // Each key waits for the TV, and no longer than it has to.
            let mut times: Vec<Instant> = requests.iter().map(|request| request.at).collect();
            assert!(times[0] - start < Duration::from_millis(50));
            times.push(end);
            for (index, pair) in times.windows(2).enumerate() {
                let wait = Duration::from_millis(match index {
                    0 | 1 => 1500,
                    2 => 2500,
                    _ => 300,
                });
                let gap = pair[1] - pair[0];
                let expected = wait..wait + Duration::from_millis(50);
                assert!(expected.contains(&gap), "{gap:?} after key {index}");
            }
        }
    }

    #[tokio::test]
    async fn what_is_missing_is_named() {
        let fake = with_states(&["on"]).await;
        let missing = |change: fn(&mut Settings)| {
            let mut settings = fake.settings();
            change(&mut settings);
            Tv::new(&settings, fake.tokens()).err()
        };
        assert_eq!(missing(|_| {}), None);
        assert_eq!(
            missing(|it| it.control.base_url.clear()),
            Some(NotSetUp::Connection)
        );
        assert_eq!(
            missing(|it| it.control.base_url = "http://192.168.1.300".to_owned()),
            Some(NotSetUp::Connection)
        );
        assert_eq!(
            missing(|it| it.control.power_entity_id = None),
            Some(NotSetUp::Power)
        );
        assert_eq!(
            missing(|it| it.input.provider_id = "google-tv-remote".to_owned()),
            Some(NotSetUp::Power)
        );
        assert_eq!(
            missing(|it| it.input.remote_entity_id = Some(" ".to_owned())),
            Some(NotSetUp::Input)
        );
        assert_eq!(
            missing(|it| it.input.tcl_hdmi_number = 5),
            Some(NotSetUp::Input)
        );
    }
}
