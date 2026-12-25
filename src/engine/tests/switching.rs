//! Whole switches, and what is left when one fails.

use super::*;
use crate::{engine::journal::Stage, protocol::Severity};
use room::{DESK_SCREEN, Twist, device};

/// What entering Play mode does, from the first step that needs undoing.
const ENTERING: [&str; 13] = [
    "TV on",
    "HOME",
    "HOME",
    "F3",
    "DPAD_RIGHT",
    "DPAD_RIGHT",
    "DPAD_RIGHT",
    "DPAD_CENTER",
    "show the TV",
    "picture",
    "sound speakers, back to headset",
    "pointer",
    "to the front",
];

#[test]
fn a_play_session_and_back() {
    test(async {
        let mut rig = Rig::new().await;
        rig.edit(|settings| {
            settings.audio.priority = vec![device("speakers")];
            // A switch that works is as good as the tests.
            settings.control.power_verified = false;
            settings.input.selection_verified = false;
        });
        let first = rig.start().await;
        assert_eq!((first.mode, first.switching_to), (Mode::Desktop, None));
        assert_eq!(first.message, "Ready");
        assert!(rig.room.done().is_empty());

        rig.send(Command::EnterPlay);
        let mut messages = Vec::new();
        let play = loop {
            let state = rig.until(|_| true).await;
            if state.switching_to.is_none() {
                break state;
            }
            assert_eq!(state.switching_to, Some(Mode::Play));
            if messages.last() != Some(&state.message) {
                messages.push(state.message);
            }
        };
        assert_eq!(
            messages[..5],
            [
                "Entering Play mode",
                "Turning on the TV.",
                "Selecting the configured input.",
                "Switching to the play display.",
                "Checking display quality.",
            ]
        );
        assert_eq!(play.mode, Mode::Play);
        assert_eq!(
            play.message,
            "Play mode is ready at 3840x2160, 120 Hz, HDR on."
        );
        assert!(play.is_set_up());
        assert_eq!(status(&play, "Play mode").text, "Ready, just now");
        let mut expected = vec!["open Big Picture"];
        expected.extend(ENTERING);
        assert_eq!(rig.room.done(), expected);
        assert_eq!(rig.way_back().as_deref(), Some("headset"));

        rig.send(Command::EnterDesktop);
        let desktop = rig.switched().await;
        assert_eq!(desktop.mode, Mode::Desktop);
        assert_eq!(desktop.message, "Desktop restored and TV is off.");
        assert_eq!(desktop.problem, None);
        assert_eq!(
            status(&desktop, "Back to desktop").text,
            "Restored, just now"
        );
        assert_eq!(
            rig.room.done(),
            [
                "close Big Picture",
                "show the desk",
                "sound headset",
                "TV off"
            ]
        );
        assert_eq!(rig.way_back(), None);
        // The picture modes of a screen that is off stay known.
        let later = rig.after(Duration::from_secs(1)).await;
        assert_eq!(later.screen.resolutions.len(), 2);
        assert!(!later.screen.active);

        let journal = rig.journal();
        assert_eq!(journal.in_flight, None);
        for mode in [Mode::Play, Mode::Desktop] {
            assert_eq!(journal.last(mode).expect("noted").stage, Stage::Completed);
        }
    });
}

/// The desktop is back in the right order, whatever had been done.
fn assert_brought_back(rig: &Rig, done: &[String], reached: &str) {
    let undone: Vec<&str> = done
        .iter()
        .map(String::as_str)
        .skip_while(|step| *step != "show the desk")
        .collect();
    let sound = done.iter().any(|step| step.starts_with("sound speakers"));
    let expected: &[&str] = if sound {
        &["show the desk", "sound headset", "TV off"]
    } else {
        &["show the desk", "TV off"]
    };
    assert_eq!(undone, expected, "after {reached}: {done:?}");
    let mut things = rig.room.things();
    assert_eq!(things.on, [DESK_SCREEN], "after {reached}");
    assert_eq!(things.tv(), "off", "after {reached}");
    assert_eq!(things.sound.as_deref(), Some("headset"), "after {reached}");
    drop(things);
    assert_eq!(rig.way_back(), None, "after {reached}");
}

#[test]
fn a_failure_at_any_step_of_entering_brings_the_desktop_back() {
    test(async {
        for (step, twist, reason) in [
            ("TV on", Twist::Fail, "Home Assistant returned 500."),
            ("HOME", Twist::Fail, "Home Assistant returned 500."),
            ("DPAD_CENTER", Twist::Fail, "Home Assistant returned 500."),
            ("show the TV", Twist::Fail, "It was refused."),
            ("show the TV", Twist::Panic, station::WENT_WRONG),
            ("picture", Twist::Fail, "It was refused."),
            ("pointer", Twist::Fail, "It was refused."),
            ("pointer", Twist::Panic, station::WENT_WRONG),
        ] {
            let mut rig = Rig::new().await;
            rig.edit(|settings| settings.audio.priority = vec![device("speakers")]);
            rig.start().await;
            rig.room.twist(step, twist);
            rig.send(Command::EnterPlay);
            let state = rig.switched().await;
            assert_eq!(state.mode, Mode::Desktop);
            let sentence = format!("Play mode failed: {reason}");
            assert_eq!(state.problem.as_ref(), Some(&sentence), "at {step}");
            assert_eq!(state.message, sentence);
            let line = status(&state, "Play mode");
            assert_eq!(line.severity, Severity::Problem);
            assert_eq!(line.text, format!("{sentence} (just now)"));
            assert_brought_back(&rig, &rig.room.done(), step);
            let journal = rig.journal();
            assert_eq!(journal.in_flight, None);
            let play = journal.last(Mode::Play).expect("noted");
            assert_eq!(play.failure_summary.as_ref(), Some(&sentence));

            // The next try works, and ends the problem.
            rig.play().await;
        }
    });
}

#[test]
fn a_tv_that_stays_off_ends_on_the_desktop() {
    test(async {
        let mut rig = Rig::started().await;
        rig.room.things().tv_obeys = false;
        rig.send(Command::EnterPlay);
        let state = rig.switched().await;
        assert_eq!(
            state.problem.as_deref(),
            Some(
                "Play mode failed: the TV did not become ready (Home Assistant reports the TV as off)."
            )
        );
        assert_eq!(
            rig.room.done(),
            ["open Big Picture", "TV on", "show the desk", "TV off"]
        );
    });
}

#[test]
fn a_tv_that_stays_on_is_told_three_times_and_the_desktop_is_back_all_the_same() {
    test(async {
        let mut rig = Rig::started().await;
        rig.play().await;
        rig.room.things().tv_obeys = false;
        rig.send(Command::EnterDesktop);
        let state = rig.switched().await;
        assert_eq!(state.mode, Mode::Desktop);
        assert_eq!(
            state.problem.as_deref(),
            Some(
                "Desktop restored, but the TV could not be confirmed off: Home Assistant reports the TV as on."
            )
        );
        let done = [
            "close Big Picture",
            "show the desk",
            "TV off",
            "TV off",
            "TV off",
        ];
        assert_eq!(rig.room.done(), done);

        // One failed try is no failure.
        rig.room.things().tv_obeys = true;
        rig.room.twist("TV off", Twist::Fail);
        rig.send(Command::EnterDesktop);
        assert_eq!(rig.switched().await.problem, None);

        rig.room.things().home_assistant_works = false;
        rig.send(Command::EnterDesktop);
        assert_eq!(
            rig.switched().await.problem.as_deref(),
            Some(
                "Desktop restored, but the TV could not be confirmed off: Home Assistant returned 500."
            )
        );
    });
}

#[test]
fn a_desktop_that_does_not_come_back_leaves_the_tv_on() {
    test(async {
        // It is all there is to see.
        let mut rig = Rig::started().await;
        rig.room.twist("pointer", Twist::Fail);
        rig.room.twist("show the desk", Twist::Fail);
        rig.send(Command::EnterPlay);
        let state = rig.switched().await;
        assert_eq!(state.mode, Mode::Play);
        assert!(state.problem.is_some());
        assert_eq!(rig.room.done().last().expect("a step"), "show the desk");
        assert_eq!(rig.room.things().tv(), "on");
        assert!(rig.log().contains("DesktopRecoveryFailed"));

        rig.room.twist("show the desk", Twist::Fail);
        rig.send(Command::EnterDesktop);
        let state = rig.switched().await;
        assert_eq!(state.mode, Mode::Play);
        assert_eq!(
            state.problem.as_deref(),
            Some("Return to desktop failed: It was refused.")
        );
        assert_eq!(rig.room.things().tv(), "on");

        rig.send(Command::EnterDesktop);
        let state = rig.switched().await;
        assert_eq!((state.mode, state.problem), (Mode::Desktop, None));

        // With another screen on, the TV is not needed.
        rig.room.twist("TV on", Twist::Fail);
        rig.room.twist("show the desk", Twist::Fail);
        rig.room.done();
        rig.send(Command::EnterPlay);
        assert_eq!(rig.switched().await.mode, Mode::Desktop);
        assert_eq!(
            rig.room.done(),
            ["open Big Picture", "TV on", "show the desk", "TV off"]
        );
    });
}

#[test]
fn an_unfinished_setup_switches_only_what_it_can() {
    test(async {
        let mut rig = Rig::new().await;
        rig.edit(|settings| settings.control.base_url.clear());
        rig.start().await;
        rig.send(Command::EnterPlay);
        assert_eq!(
            rig.switched().await.problem.as_deref(),
            Some("Play mode failed: Configure the Home Assistant connection first.")
        );
        assert_eq!(rig.room.done(), ["open Big Picture"]);

        // Without the TV the desktop can still be brought back.
        rig.room.things().on = vec![TV_SCREEN];
        rig.send(Command::EnterDesktop);
        let state = rig.switched().await;
        assert_eq!((state.mode, state.problem), (Mode::Desktop, None));
        assert_eq!(
            state.message,
            "Desktop restored. TV shutdown was skipped because device control is not configured."
        );
        assert_eq!(rig.room.done(), ["close Big Picture", "show the desk"]);

        rig.edit(|settings| settings.displays.calibration_required = true);
        rig.send(Command::Refresh);
        rig.until(|state| state.screen.selected.is_none()).await;
        rig.send(Command::EnterDesktop);
        assert_eq!(
            rig.switched().await.problem.as_deref(),
            Some("Return to desktop failed: Select a play screen before using Return to desktop.")
        );
        assert_eq!(rig.room.done(), ["close Big Picture"]);
    });
}

#[test]
fn play_mode_counts_even_if_steam_does_not_come_to_the_front() {
    test(async {
        let mut rig = Rig::started().await;
        rig.room.twist("to the front", Twist::Fail);
        rig.send(Command::EnterPlay);
        let state = rig.switched().await;
        assert_eq!((state.mode, state.problem), (Mode::Play, None));
        assert_eq!(
            state.message,
            "Play mode is ready, but Steam Big Picture could not be brought to the front."
        );
    });
}

#[test]
fn a_switch_goes_on_where_nothing_can_be_saved() {
    test(async {
        let mut rig = Rig::started().await;
        rig.play().await;
        // A folder in the place of each file, as a full disk is hard to have.
        let data = rig.home_assistant.data();
        for file in [data.settings(), data.journal()] {
            fs::remove_file(&file).expect("removed");
            fs::create_dir(&file).expect("in its place");
        }
        rig.send(Command::EnterDesktop);
        let state = rig.switched().await;
        assert_eq!((state.mode, state.problem), (Mode::Desktop, None));
        assert_eq!(
            rig.room.done(),
            ["close Big Picture", "show the desk", "TV off"]
        );
    });
}
