//! Whether the TV could be controlled now.

use super::{
    home_assistant::{Error, HomeAssistant},
    settings::Settings,
    token::TokenStore,
};
use reqwest::StatusCode;
use std::time::Duration;
use tokio::time::Instant;

/// How long a result is recent enough not to ask again.
const FRESH: Duration = Duration::from_secs(30);

pub const UNREACHABLE: &str = "Home Assistant is unreachable";

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Link {
    Connected,
    Unreachable,
    TokenRejected,
}

/// What Home Assistant says about the TV.
#[derive(Clone, Debug, PartialEq, Eq)]
pub enum TvState {
    /// Nothing, or it was not asked.
    Unknown,
    Known(String),
    /// It has no such entity.
    Missing,
}

/// What one check found.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Health {
    pub link: Link,
    pub tv: TvState,
    /// Why the TV can't be controlled, or `None` when it can.
    pub problem: Option<String>,
}

impl Health {
    #[must_use]
    pub fn unreachable() -> Self {
        Self {
            link: Link::Unreachable,
            tv: TvState::Unknown,
            problem: Some(UNREACHABLE.to_owned()),
        }
    }
}

/// What the checks so far say together.
#[derive(Default)]
pub struct Monitor {
    /// What the last one found.
    pub latest: Option<Health>,
    checked: Option<Instant>,
    failures: u32,
    /// Why the TV can't be controlled, once that is certain.
    pub problem: Option<String>,
}

impl Monitor {
    #[must_use]
    pub fn is_fresh(&self) -> bool {
        self.checked.is_some_and(|at| at.elapsed() < FRESH)
    }

    /// Home Assistant may be out of reach for a moment, so that counts only
    /// when the next check finds it too.
    pub fn observe(&mut self, found: Health) {
        let certain = found.link == Link::TokenRejected
            || match &found.tv {
                TvState::Missing => true,
                TvState::Known(state) => state.eq_ignore_ascii_case("unavailable"),
                TvState::Unknown => false,
            };
        if certain || found.problem.is_none() {
            self.failures = 0;
        } else {
            self.failures += 1;
        }
        if self.failures != 1 {
            self.problem.clone_from(&found.problem);
        }
        self.latest = Some(found);
        self.checked = Some(Instant::now());
    }

    /// Without a finished setup there is nothing that could be wrong.
    pub fn not_set_up(&mut self) {
        self.failures = 0;
        self.problem = None;
    }
}

/// Asks Home Assistant for every entity the settings name.
pub async fn check(settings: &Settings, tokens: TokenStore) -> Health {
    match examine(settings, tokens).await {
        Ok(health) => health,
        Err(error) if error.rejects_token() => Health {
            link: Link::TokenRejected,
            tv: TvState::Unknown,
            problem: Some("Home Assistant rejected the saved token".to_owned()),
        },
        Err(_) => Health::unreachable(),
    }
}

async fn examine(settings: &Settings, tokens: TokenStore) -> Result<Health, Error> {
    let home_assistant = HomeAssistant::new(&settings.control, tokens)?;
    home_assistant.check().await?;

    let named = |entity: &Option<String>| {
        let entity = entity.as_deref().unwrap_or_default().trim();
        (!entity.is_empty()).then(|| entity.to_owned())
    };
    let power = named(&settings.control.power_entity_id);
    let state = named(&settings.control.state_entity_id);
    let remote = named(&settings.input.remote_entity_id);
    // The one whose state tells whether the TV can be switched on.
    let tv_entity = remote.clone().or(state.clone()).or(power.clone());
    let mut entities: Vec<String> = Vec::new();
    for entity in [power, state, remote].into_iter().flatten() {
        if !entities.contains(&entity) {
            entities.push(entity);
        }
    }

    let mut tv = TvState::Unknown;
    let mut problem = None;
    for entity in entities {
        let found = match home_assistant.state(&entity).await {
            Ok(state) => {
                if state.eq_ignore_ascii_case("unavailable") {
                    let kind = if entity.starts_with("remote.") {
                        "TV remote"
                    } else {
                        "Entity"
                    };
                    problem
                        .get_or_insert(format!("{kind} {entity} is unavailable in Home Assistant"));
                }
                TvState::Known(state)
            }
            Err(Error::Status(StatusCode::NOT_FOUND)) => {
                problem.get_or_insert(format!("Entity {entity} was not found"));
                TvState::Missing
            }
            Err(Error::NoState) => {
                problem.get_or_insert(format!("Entity {entity} returned no state"));
                TvState::Unknown
            }
            Err(error) => return Err(error),
        };
        if Some(&entity) == tv_entity.as_ref() {
            tv = found;
        }
    }
    Ok(Health {
        link: Link::Connected,
        tv,
        problem,
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::engine::fake_home_assistant::{FakeHomeAssistant, REMOTE, Reply};
    use serde_json::json;

    /// Checks against a Home Assistant that answers for each entity.
    async fn found(answer: impl Fn(&str) -> Reply + Send + 'static) -> (Health, FakeHomeAssistant) {
        let fake = FakeHomeAssistant::start(move |request| {
            match request.path.strip_prefix("/api/states/") {
                Some(entity) => answer(entity),
                None => Reply::Json(json!({ "message": "API running." })),
            }
        })
        .await;
        let mut settings = fake.settings();
        settings.control.power_entity_id = Some("switch.plug".to_owned());
        (check(&settings, fake.tokens()).await, fake)
    }

    fn state(state: &str) -> Reply {
        Reply::Json(json!({ "state": state }))
    }

    fn connected(tv: TvState, problem: Option<&str>) -> Health {
        Health {
            link: Link::Connected,
            tv,
            problem: problem.map(str::to_owned),
        }
    }

    #[tokio::test(start_paused = true)]
    async fn a_tv_in_any_state_it_reports_is_healthy() {
        for reported in ["on", "off", "unknown"] {
            let (health, fake) = found(move |_| state(reported)).await;
            assert_eq!(health, connected(TvState::Known(reported.to_owned()), None));
            // The remote also tells the state: it is asked for once.
            assert_eq!(
                fake.paths(),
                [
                    "/api/",
                    "/api/states/switch.plug",
                    "/api/states/remote.invented_tv"
                ]
            );
        }
    }

    #[tokio::test(start_paused = true)]
    async fn the_first_entity_with_a_problem_is_named() {
        let (health, _fake) = found(|_| state("Unavailable")).await;
        assert_eq!(
            health,
            connected(
                TvState::Known("Unavailable".to_owned()),
                Some("Entity switch.plug is unavailable in Home Assistant")
            )
        );
        let of_the_remote = |reply: fn() -> Reply| {
            found(move |entity| {
                if entity == REMOTE {
                    reply()
                } else {
                    state("on")
                }
            })
        };
        assert_eq!(
            of_the_remote(|| state("unavailable")).await.0,
            connected(
                TvState::Known("unavailable".to_owned()),
                Some("TV remote remote.invented_tv is unavailable in Home Assistant")
            )
        );
        assert_eq!(
            of_the_remote(|| Reply::Status(404)).await.0,
            connected(
                TvState::Missing,
                Some("Entity remote.invented_tv was not found")
            )
        );
        assert_eq!(
            of_the_remote(|| Reply::Json(json!({ "attributes": {} })))
                .await
                .0,
            connected(
                TvState::Unknown,
                Some("Entity remote.invented_tv returned no state")
            )
        );
    }

    #[tokio::test(start_paused = true)]
    async fn a_rejected_token_differs_from_an_unreachable_home_assistant() {
        for (status, link, problem) in [
            (
                401,
                Link::TokenRejected,
                "Home Assistant rejected the saved token",
            ),
            (
                403,
                Link::TokenRejected,
                "Home Assistant rejected the saved token",
            ),
            (500, Link::Unreachable, "Home Assistant is unreachable"),
        ] {
            let (health, _fake) = found(move |_| Reply::Status(status)).await;
            assert_eq!(health.link, link);
            assert_eq!(health.problem.as_deref(), Some(problem));
        }
    }

    #[tokio::test(start_paused = true)]
    async fn without_an_address_or_a_token_nothing_is_asked() {
        let fake = FakeHomeAssistant::start(|_| Reply::Json(json!({}))).await;
        let mut settings = fake.settings();
        fake.tokens().remove().expect("removed");
        let health = check(&settings, fake.tokens()).await;
        assert_eq!(health.link, Link::TokenRejected);
        settings.control.base_url.clear();
        let health = check(&settings, fake.tokens()).await;
        assert_eq!(health, Health::unreachable());
        assert!(fake.requests().is_empty());
    }
}
