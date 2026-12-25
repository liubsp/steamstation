//! The list that tells at a glance what works.

use super::{
    health::{Health, Link, TvState},
    journal::Stage,
    view::View,
};
use crate::protocol::{Mode, Severity, StatusLine};
use jiff::Timestamp;

/// How the last switch in one direction went, since the engine runs.
pub struct Outcome {
    /// The sentence shown for a failure.
    pub failure: Option<String>,
    pub at: Timestamp,
}

pub fn lines(view: &View, now: Timestamp) -> Vec<StatusLine> {
    let health = view.health.latest.as_ref();
    let line = |name: &str, (severity, text): (Severity, String)| StatusLine {
        name: name.to_owned(),
        severity,
        text,
    };
    let (home_assistant, tv) = (home_assistant(view, health), tv_remote(view, health));
    let owned = |(severity, text): (Severity, &str)| (severity, text.to_owned());
    vec![
        line("Home Assistant", owned(home_assistant)),
        line("TV remote", tv),
        line("Play screen", owned(play_screen(view))),
        line("Play mode", direction(view, Mode::Play, now)),
        line("Back to desktop", direction(view, Mode::Desktop, now)),
    ]
}

fn home_assistant(view: &View, health: Option<&Health>) -> (Severity, &'static str) {
    if view.settings.control.base_url.trim().is_empty() {
        return (Severity::NotApplicable, "Not configured");
    }
    match health.map(|health| health.link) {
        None => (Severity::NotApplicable, "Not checked yet"),
        Some(Link::Connected) => (Severity::Ok, "Connected"),
        Some(Link::TokenRejected) => (Severity::Problem, "Token rejected"),
        Some(Link::Unreachable) => (Severity::Problem, "Unreachable"),
    }
}

fn tv_remote(view: &View, health: Option<&Health>) -> (Severity, String) {
    let settings = &view.settings;
    let named = [
        &settings.input.remote_entity_id,
        &settings.control.state_entity_id,
        &settings.control.power_entity_id,
    ];
    let state = match health.filter(|health| health.link == Link::Connected) {
        _ if named.iter().all(|id| is_blank(id.as_deref())) => {
            return (Severity::NotApplicable, "Not configured".to_owned());
        }
        None => return (Severity::NotApplicable, "Unknown".to_owned()),
        Some(health) => match &health.tv {
            TvState::Missing => return (Severity::Problem, "Not found".to_owned()),
            TvState::Unknown => "",
            TvState::Known(state) => state,
        },
    };
    match state.to_ascii_lowercase().as_str() {
        "" => (Severity::Attention, "No state".to_owned()),
        "unavailable" => (Severity::Problem, "Unavailable".to_owned()),
        "off" | "standby" => (Severity::Ok, "Off".to_owned()),
        "on" => (Severity::Ok, "On".to_owned()),
        _ => {
            let mut letters = state.chars();
            let first = letters.next().into_iter().flat_map(char::to_uppercase);
            (Severity::Attention, first.chain(letters).collect())
        }
    }
}

fn is_blank(id: Option<&str>) -> bool {
    id.is_none_or(|id| id.trim().is_empty())
}

/// Not connected is normal while the TV is off, so it is never a problem.
fn play_screen(view: &View) -> (Severity, &'static str) {
    match view.settings.displays.play_screen() {
        None => (Severity::Attention, "Not selected"),
        Some(_) if !view.screens_known => (Severity::NotApplicable, "Selected"),
        Some(_) if view.play_screen().is_some() => (Severity::Ok, "Selected, connected"),
        Some(_) => (Severity::NotApplicable, "Selected, not connected"),
    }
}

/// The result since the engine runs, else a switch that never finished, else
/// the last result of an earlier run.
fn direction(view: &View, mode: Mode, now: Timestamp) -> (Severity, String) {
    if let Some(outcome) = &view.outcome(mode) {
        return result(mode, outcome.failure.as_deref(), age(outcome.at, now));
    }
    let last = view.journal.last(mode);
    if view.switching_to.is_none()
        && let Some(running) = &view.journal.in_flight
        && running.mode == mode
        && last.is_none_or(|last| running.updated_at > last.updated_at)
    {
        let interrupted = format!("Interrupted, {}", age(running.updated_at, now));
        return (Severity::NotApplicable, interrupted);
    }
    let Some(last) = last else {
        return (Severity::NotApplicable, "Not used yet".to_owned());
    };
    let failure = (last.stage != Stage::Completed).then(|| {
        last.failure_summary.clone().unwrap_or_else(|| {
            let what = match mode {
                Mode::Play => "Play mode failed",
                Mode::Desktop => "Return to desktop failed",
            };
            let detail = last.redacted_detail.as_deref().unwrap_or_default();
            let text = format!("{what}: {detail}");
            text.trim_end_matches([':', ' ']).to_owned()
        })
    });
    result(mode, failure.as_deref(), age(last.updated_at, now))
}

fn result(mode: Mode, failure: Option<&str>, age: String) -> (Severity, String) {
    match (failure, mode) {
        (Some(failure), _) => (Severity::Problem, format!("{failure} ({age})")),
        (None, Mode::Play) => (Severity::Ok, format!("Ready, {age}")),
        (None, Mode::Desktop) => (Severity::Ok, format!("Restored, {age}")),
    }
}

fn age(at: Timestamp, now: Timestamp) -> String {
    match now.duration_since(at).as_secs() / 60 {
        ..1 => "just now".to_owned(),
        minutes @ 1..60 => format!("{minutes} min ago"),
        minutes @ 60..1440 => format!("{} h ago", minutes / 60),
        minutes => format!("{} d ago", minutes / 1440),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use jiff::ToSpan;
    use serde_json::{Value, json};

    const NOW: Timestamp = Timestamp::UNIX_EPOCH;

    fn configured() -> View {
        let mut view = View::default();
        let settings = &mut view.settings;
        settings.displays.target_display_id = Some("play".to_owned());
        settings.displays.calibration_required = false;
        settings.control.base_url = "https://ha.example.invalid".to_owned();
        settings.input.remote_entity_id = Some("remote.tv".to_owned());
        view
    }

    fn line(view: &View, name: &str) -> (Severity, String) {
        let mut lines = lines(view, NOW).into_iter();
        let line = lines.find(|line| line.name == name).expect("a line");
        (line.severity, line.text)
    }

    #[test]
    fn the_connection_and_the_tv_show_what_the_last_check_found() {
        use Severity::{Attention, NotApplicable, Ok, Problem};
        let known = |state: &str| TvState::Known(state.to_owned());
        for (link, tv, home_assistant, remote) in [
            (
                Link::Connected,
                known("off"),
                (Ok, "Connected"),
                (Ok, "Off"),
            ),
            (
                Link::Connected,
                known("standby"),
                (Ok, "Connected"),
                (Ok, "Off"),
            ),
            (Link::Connected, known("on"), (Ok, "Connected"), (Ok, "On")),
            (
                Link::Connected,
                known("unavailable"),
                (Ok, "Connected"),
                (Problem, "Unavailable"),
            ),
            (
                Link::Connected,
                known("unknown"),
                (Ok, "Connected"),
                (Attention, "Unknown"),
            ),
            (
                Link::Connected,
                TvState::Missing,
                (Ok, "Connected"),
                (Problem, "Not found"),
            ),
            (
                Link::Unreachable,
                TvState::Unknown,
                (Problem, "Unreachable"),
                (NotApplicable, "Unknown"),
            ),
            (
                Link::TokenRejected,
                TvState::Unknown,
                (Problem, "Token rejected"),
                (NotApplicable, "Unknown"),
            ),
        ] {
            let mut view = configured();
            view.health.latest = Some(Health {
                link,
                tv,
                problem: None,
            });
            let owned = |(severity, text): (Severity, &str)| (severity, text.to_owned());
            assert_eq!(line(&view, "Home Assistant"), owned(home_assistant));
            assert_eq!(line(&view, "TV remote"), owned(remote));
        }
    }

    #[test]
    fn nothing_is_claimed_without_a_check_or_a_setup() {
        let text = |view: &View, name| line(view, name).1;
        let new = View::default();
        assert_eq!(text(&new, "Home Assistant"), "Not configured");
        assert_eq!(text(&new, "TV remote"), "Not configured");
        assert_eq!(text(&new, "Play screen"), "Not selected");
        assert_eq!(text(&new, "Play mode"), "Not used yet");
        let mut view = configured();
        assert_eq!(text(&view, "Home Assistant"), "Not checked yet");
        assert_eq!(text(&view, "Play screen"), "Selected");
        view.screens_known = true;
        let unplugged = (
            Severity::NotApplicable,
            "Selected, not connected".to_owned(),
        );
        assert_eq!(line(&view, "Play screen"), unplugged);
    }

    /// An entry of the journal from an earlier run.
    fn entry(mode: &str, stage: &str, minutes: i64, sentence: Option<&str>) -> Value {
        json!({
            "operationId": "1",
            "intent": mode,
            "stage": stage,
            "updatedAt": (NOW - minutes.minutes()).to_string(),
            "completed": stage != "Starting",
            "redactedDetail": "boom",
            "failureSummary": sentence,
        })
    }

    #[test]
    fn each_direction_shows_how_it_went_last() {
        let mut view = configured();
        let mut shown = |journal: Value| {
            view.journal = serde_json::from_value(journal).expect("a journal");
            (line(&view, "Play mode"), line(&view, "Back to desktop"))
        };
        let (play, desktop) = shown(json!({
            "target": entry("Target", "Failed", 30, Some("Play mode failed: x.")),
            "desktop": entry("Desktop", "Completed", 180, None),
        }));
        let failed = "Play mode failed: x. (30 min ago)".to_owned();
        assert_eq!(play, (Severity::Problem, failed));
        assert_eq!(desktop, (Severity::Ok, "Restored, 3 h ago".to_owned()));

        // Without a sentence there is still the detail.
        let (_, desktop) = shown(json!({ "desktop": entry("Desktop", "Failed", 1, None) }));
        assert_eq!(desktop.1, "Return to desktop failed: boom (1 min ago)");

        let interrupted = json!({
            "inFlight": entry("Target", "Starting", 8, None),
            "target": entry("Target", "Failed", 2 * 1440, Some("Play mode failed: x.")),
        });
        let (play, desktop) = shown(interrupted.clone());
        let expected = "Interrupted, 8 min ago".to_owned();
        assert_eq!(play, (Severity::NotApplicable, expected));
        assert_eq!(desktop.1, "Not used yet");
        // It is the one that runs now.
        view.journal = serde_json::from_value(interrupted).expect("a journal");
        view.switching_to = Some(Mode::Play);
        assert_eq!(line(&view, "Play mode").1, "Play mode failed: x. (2 d ago)");
    }
}
