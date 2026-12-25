//! Requests that replace each other, and stopping in the middle.

use super::*;
use crate::engine::{journal::Stage, storage::DataFolder};
use room::{DESK_SCREEN, Twist, device};
use std::sync::mpsc;

/// How long the app waits for the engine to end.
const PATIENCE: Duration = Duration::from_secs(25);

/// Every step of entering that can be interrupted. The same key or a later one
/// adds nothing.
const STEPS: [&str; 9] = [
    "TV on",
    "HOME",
    "F3",
    "DPAD_CENTER",
    "show the TV",
    "picture",
    "sound speakers",
    "pointer",
    "to the front",
];

async fn with_sound() -> Rig {
    let mut rig = Rig::new().await;
    rig.edit(|settings| settings.audio.priority = vec![device("speakers")]);
    rig.start().await;
    rig
}

/// Nothing is left of Play mode.
fn assert_at_the_desk(rig: &Rig, step: &str) {
    let mut things = rig.room.things();
    assert_eq!(things.on, [DESK_SCREEN], "at {step}");
    assert_eq!(things.tv(), "off", "at {step}");
    assert_eq!(things.sound.as_deref(), Some("headset"), "at {step}");
    drop(things);
    assert_eq!(rig.way_back(), None, "at {step}");
    assert!(!rig.log().contains("RecoveryFailed"), "at {step}");
}

/// What was done after `step`, which was the last of entering.
fn after<'a>(done: &'a [String], step: &str) -> Vec<&'a str> {
    let last = done.iter().rposition(|it| it.starts_with(step));
    let last = last.unwrap_or_else(|| panic!("no {step} in {done:?}"));
    done[last + 1..].iter().map(String::as_str).collect()
}

#[test]
fn stopping_at_any_step_of_entering_brings_the_desktop_back() {
    test(async {
        for step in STEPS {
            let mut rig = with_sound().await;
            rig.room.twist(step, Twist::Stop);
            rig.send(Command::EnterPlay);
            rig.ended().await;
            if step == "to the front" {
                // Play mode was reached, and stays.
                assert_eq!(rig.room.things().on, [TV_SCREEN]);
                assert_eq!(rig.room.things().tv(), "on");
                assert_eq!(rig.way_back().as_deref(), Some("headset"));
                let journal = rig.journal();
                let play = journal.last(Mode::Play).expect("noted");
                assert_eq!(play.stage, Stage::Completed);
                continue;
            }
            assert_at_the_desk(&rig, step);
            let done = rig.room.done();
            let sound = done.iter().any(|it| it == "sound headset");
            let expected: &[&str] = if sound {
                &["show the desk", "sound headset", "TV off"]
            } else {
                &["show the desk", "TV off"]
            };
            // A key may be on its way when the engine is stopped.
            let since: Vec<&str> = after(&done, step)
                .into_iter()
                .filter(|it| !KEYS.contains(it))
                .collect();
            assert_eq!(since, expected, "at {step}");
            let journal = rig.journal();
            assert_eq!(journal.in_flight, None);
            assert_eq!(
                journal
                    .last(Mode::Play)
                    .expect("noted")
                    .failure_summary
                    .as_deref(),
                Some("Play mode failed: The transition was cancelled.")
            );
        }
    });
}

#[test]
fn stopping_takes_no_longer_than_the_app_waits() {
    test(async {
        // From the moment the TV is on and the picture is there.
        let mut rig = with_sound().await;
        rig.send(Command::EnterPlay);
        rig.done("DPAD_CENTER").await;
        let took = rig.stop().await;
        assert!(took < PATIENCE, "{took:?}");
        assert_at_the_desk(&rig, "DPAD_CENTER");

        // Home Assistant is gone, and so is the TV.
        let mut rig = with_sound().await;
        rig.send(Command::EnterPlay);
        rig.done("TV on").await;
        rig.room.things().home_assistant_works = false;
        let took = rig.stop().await;
        assert!(took < PATIENCE, "{took:?}");
        assert_eq!(rig.room.things().on, [DESK_SCREEN]);
    });
}

#[test]
fn an_engine_that_fails_while_entering_brings_the_desktop_back() {
    test(async {
        let mut rig = with_sound().await;
        rig.send(Command::EnterPlay);
        rig.done("DPAD_CENTER").await;
        rig.broken.set(true);
        rig.end().await.expect_err("it failed");
        assert_at_the_desk(&rig, "DPAD_CENTER");
    });
}

#[test]
fn choosing_the_desktop_at_any_step_of_entering_turns_back() {
    test(async {
        for step in STEPS {
            let mut rig = with_sound().await;
            rig.room.twist(step, Twist::Send(Command::EnterDesktop));
            rig.send(Command::EnterPlay);
            rig.until(|state| state.switching_to == Some(Mode::Play))
                .await;
            // The new goal shows at once, and nothing of the old one after it.
            let state = rig
                .until(|state| state.switching_to != Some(Mode::Play))
                .await;
            assert_eq!(state.switching_to, Some(Mode::Desktop), "at {step}");
            let state = rig
                .until(|state| {
                    assert_ne!(state.switching_to, Some(Mode::Play), "at {step}");
                    state.switching_to.is_none()
                })
                .await;
            assert_eq!((state.mode, state.problem), (Mode::Desktop, None));
            assert_eq!(state.message, "Desktop restored and TV is off.");
            assert_at_the_desk(&rig, step);
            // Not once more later.
            rig.room.done();
            let later = rig.after(Duration::from_secs(60)).await;
            assert_eq!(later.switching_to, None);
            assert_eq!(rig.room.done(), [""; 0], "at {step}");

            let journal = rig.journal();
            assert_eq!(journal.in_flight, None);
            let desktop = journal.last(Mode::Desktop).expect("noted");
            assert_eq!(desktop.stage, Stage::Completed);
            // One that was replaced leaves no result.
            assert_eq!(journal.last(Mode::Play).is_some(), step == "to the front");
        }
    });
}

#[test]
fn a_screen_change_that_was_given_up_ends_before_the_desktop_comes_back() {
    test(async {
        for stop in [false, true] {
            let mut rig = Rig::started().await;
            let (end, hangs) = mpsc::channel();
            rig.room.twist("show the TV", Twist::Hang(hangs));
            rig.send(Command::EnterPlay);
            rig.done("show the TV").await;
            if stop {
                rig.room.stop();
            } else {
                rig.send(Command::EnterDesktop);
            }
            // Longer than bringing the desktop back may take once it can begin.
            for _ in 0..60 {
                tokio::time::advance(Duration::from_secs(1)).await;
            }
            assert!(!rig.room.has_done("show the desk"));
            drop(end);
            if stop {
                rig.ended().await;
            } else {
                rig.until(|state| state.switching_to == Some(Mode::Desktop))
                    .await;
                rig.until(|state| state.switching_to.is_none()).await;
            }
            let mut expected = vec!["show the TV ends", "show the desk", "TV off"];
            if !stop {
                expected.extend(["show the desk", "TV off"]);
            }
            let done = rig.room.done();
            let mut since = after(&done, "show the TV");
            since.insert(0, "show the TV ends");
            since.retain(|step| *step != "close Big Picture");
            assert_eq!(since, expected);
            assert_at_the_desk(&rig, "a hanging change");
        }
    });
}

#[test]
fn choosing_play_mode_while_leaving_goes_back_to_it() {
    test(async {
        for step in ["show the desk", "sound headset", "TV off"] {
            let mut rig = with_sound().await;
            rig.play().await;
            rig.room.twist(step, Twist::Send(Command::EnterPlay));
            rig.send(Command::EnterDesktop);
            rig.until(|state| state.switching_to == Some(Mode::Desktop))
                .await;
            let state = rig
                .until(|state| state.switching_to != Some(Mode::Desktop))
                .await;
            assert_eq!(state.switching_to, Some(Mode::Play), "at {step}");
            let state = rig.until(|state| state.switching_to.is_none()).await;
            assert_eq!((state.mode, state.problem), (Mode::Play, None));
            let mut things = rig.room.things();
            assert_eq!((things.tv(), &*things.on), ("on", &[TV_SCREEN][..]));
            assert_eq!(things.sound.as_deref(), Some("speakers"));
            drop(things);
            assert_eq!(rig.way_back().as_deref(), Some("headset"), "at {step}");
            assert_eq!(rig.journal().last(Mode::Desktop), None);
        }
    });
}

#[test]
fn only_the_last_of_several_requests_counts() {
    test(async {
        // While the desktop is being brought back after the first.
        let mut rig = with_sound().await;
        rig.send(Command::EnterPlay);
        rig.done("show the TV").await;
        rig.send(Command::EnterDesktop);
        rig.done("show the desk").await;
        rig.room.done();
        rig.send(Command::EnterPlay);
        rig.send(Command::EnterDesktop);
        rig.send(Command::EnterPlay);
        let state = rig
            .until(|state| state.switching_to.is_none() && state.mode == Mode::Play)
            .await;
        assert_eq!(state.problem, None);
        let done = rig.room.done();
        let done = done.iter().filter(|step| !step.contains("Big Picture"));
        let mut expected = steps(&["TV off", "TV on", "KEYS", "show the TV", "picture"]);
        expected.extend(["sound speakers, back to headset", "pointer", "to the front"]);
        let done: Vec<&String> = done.collect();
        assert_eq!(done, expected);

        // And before the first has begun.
        rig.send(Command::EnterDesktop);
        rig.send(Command::EnterPlay);
        rig.send(Command::EnterDesktop);
        let state = rig.switched().await;
        assert_eq!((state.mode, state.problem), (Mode::Desktop, None));
        assert_at_the_desk(&rig, "the end");

        // A change of mind while leaving does not make it leave twice.
        rig.play().await;
        rig.send(Command::EnterDesktop);
        rig.done("show the desk").await;
        rig.room.done();
        rig.send(Command::EnterPlay);
        rig.send(Command::EnterDesktop);
        rig.after(Duration::from_secs(60)).await;
        assert_at_the_desk(&rig, "the end");
        let mut done = rig.room.done();
        done.retain(|step| !step.contains("Big Picture"));
        assert_eq!(done, ["show the desk", "sound headset", "TV off"]);
    });
}

#[test]
fn asking_again_for_the_same_changes_nothing() {
    test(async {
        let mut rig = Rig::started().await;
        rig.room.twist("HOME", Twist::Send(Command::EnterPlay));
        rig.send(Command::EnterPlay);
        rig.switched().await;
        let expected = [
            "open Big Picture",
            "TV on",
            "KEYS",
            "show the TV",
            "picture",
            "pointer",
            "to the front",
        ];
        assert_eq!(rig.room.done(), steps(&expected));
    });
}

#[test]
fn a_failure_is_not_shown_over_a_newer_request() {
    test(async {
        let mut rig = Rig::started().await;
        rig.room.twist("show the TV", Twist::Fail);
        let (end, hangs) = mpsc::channel();
        rig.room.twist("show the desk", Twist::Hang(hangs));
        rig.send(Command::EnterPlay);
        rig.done("show the desk").await;
        rig.send(Command::EnterDesktop);
        drop(end);
        rig.until(|state| state.switching_to == Some(Mode::Desktop))
            .await;
        let state = rig
            .until(|state| {
                assert_eq!(state.problem, None);
                state.switching_to.is_none()
            })
            .await;
        assert_eq!(state.mode, Mode::Desktop);
        // It did fail, though.
        let journal = rig.journal();
        assert_eq!(
            journal.last(Mode::Play).expect("noted").stage,
            Stage::Failed
        );
    });
}

#[test]
fn stopping_while_leaving_finishes_that() {
    test(async {
        for step in ["show the desk", "TV off"] {
            let mut rig = with_sound().await;
            rig.play().await;
            rig.send(Command::EnterDesktop);
            rig.done(step).await;
            rig.stop().await;
            assert_at_the_desk(&rig, step);
            let journal = rig.journal();
            let desktop = journal.last(Mode::Desktop).expect("noted");
            assert_eq!(desktop.stage, Stage::Completed);
        }

        // Also one that only waits for its turn.
        let mut rig = with_sound().await;
        rig.send(Command::EnterPlay);
        rig.done("show the TV").await;
        rig.send(Command::EnterDesktop);
        rig.stop().await;
        assert_at_the_desk(&rig, "waiting");
        assert!(rig.journal().last(Mode::Desktop).is_some());
    });
}

#[test]
fn stopping_after_leaving_was_interrupted_brings_the_desktop_back() {
    test(async {
        let mut rig = with_sound().await;
        rig.play().await;
        let (end, hangs) = mpsc::channel();
        rig.room.twist("show the desk", Twist::Hang(hangs));
        rig.send(Command::EnterDesktop);
        rig.done("show the desk").await;
        rig.send(Command::EnterPlay);
        rig.room.stop();
        drop(end);
        rig.ended().await;
        assert_at_the_desk(&rig, "leaving");
        assert!(!rig.room.has_done("TV on"));
    });
}

#[test]
fn stopping_with_nothing_to_do_changes_nothing() {
    test(async {
        let mut rig = Rig::started().await;
        rig.play().await;
        let took = rig.stop().await;
        assert!(took < Duration::from_secs(1), "{took:?}");
        assert_eq!(rig.room.done(), [""; 0]);
        assert_eq!(rig.room.things().on, [TV_SCREEN]);
    });
}

#[test]
fn the_engine_has_its_thread_until_the_commands_end() {
    let folder = tempfile::tempdir().expect("a folder");
    let data = DataFolder::new(folder.path());
    let (commands, waiting) = unbounded_channel();
    let room = Room::new(commands);
    let log = Arc::new(Log::new(&data));
    let pc = Rc::new(FakePc::new(&room, data.clone(), &log));
    let (report, states) = mpsc::channel();
    // The first state ends the commands.
    let report = move |state: State| {
        room.stop();
        let _ = report.send(state);
    };
    station::run_here(pc, data, log, waiting, report).expect("a runtime");
    let first = states.try_recv().expect("a state");
    assert_eq!(
        (first.message.as_str(), first.is_set_up()),
        ("Ready", false)
    );
}

#[test]
fn a_tv_on_its_way_down_is_waited_for_before_it_is_turned_on() {
    test(async {
        let mut rig = with_sound().await;
        rig.play().await;
        rig.send(Command::EnterDesktop);
        rig.done("TV off").await;
        rig.after(Duration::from_secs(1)).await;
        rig.send(Command::EnterPlay);
        let state = rig
            .until(|state| state.message.starts_with("Waiting"))
            .await;
        assert_eq!(state.switching_to, Some(Mode::Play));
        assert_eq!(state.message, "Waiting for the TV to finish turning off.");
        assert_at_the_desk_but_for_the_tv(&rig);
        let state = rig.until(|state| state.switching_to.is_none()).await;
        assert_eq!((state.mode, state.problem), (Mode::Play, None));
        let done = rig.room.done();
        let done = after(&done, "sound headset");
        assert_eq!(done[..3], ["TV off", "open Big Picture", "TV on"]);

        // Changing one's mind again does not tell it twice.
        rig.send(Command::EnterDesktop);
        rig.done("TV off").await;
        rig.send(Command::EnterPlay);
        rig.until(|state| state.message.starts_with("Waiting"))
            .await;
        rig.room.done();
        rig.send(Command::EnterDesktop);
        rig.after(Duration::from_secs(10)).await;
        assert!(!rig.room.has_done("TV on"));
        assert!(!rig.room.has_done("TV off"));
        rig.after(Duration::from_secs(60)).await;
        assert_at_the_desk(&rig, "the end");
        assert!(!rig.room.has_done("TV on"));
    });
}

fn assert_at_the_desk_but_for_the_tv(rig: &Rig) {
    let mut things = rig.room.things();
    assert_eq!((things.tv(), &*things.on), ("on", &[DESK_SCREEN][..]));
    assert_eq!(things.sound.as_deref(), Some("headset"));
}

#[test]
fn stopping_while_play_mode_waits_for_the_tv_leaves_it_off() {
    test(async {
        let mut rig = with_sound().await;
        rig.play().await;
        rig.send(Command::EnterDesktop);
        rig.done("TV off").await;
        rig.send(Command::EnterPlay);
        rig.until(|state| state.message.starts_with("Waiting"))
            .await;
        let took = rig.stop().await;
        assert!(took < PATIENCE, "{took:?}");
        assert_at_the_desk(&rig, "waiting");
        let done = rig.room.done();
        assert_eq!(done.iter().filter(|step| *step == "TV off").count(), 1);
    });
}

#[test]
fn a_sound_service_that_hangs_does_not_keep_the_tv_on() {
    test(async {
        let mut rig = with_sound().await;
        rig.play().await;
        let (end, hangs) = mpsc::channel();
        rig.room.twist("sound headset", Twist::Hang(hangs));
        rig.send(Command::EnterDesktop);
        rig.done("sound headset").await;
        // No time passes on its own while it hangs.
        for _ in 0..200 {
            tokio::time::advance(Duration::from_millis(250)).await;
            // The answers of Home Assistant take real time.
            std::thread::sleep(Duration::from_millis(2));
        }
        let state = rig.after(Duration::ZERO).await;
        assert_eq!((state.mode, state.switching_to), (Mode::Desktop, None));
        assert_eq!(rig.room.things().tv(), "off");
        assert_eq!(rig.way_back().as_deref(), Some("headset"));
        drop(end);
    });
}

#[test]
fn a_recovery_that_takes_too_long_is_given_up() {
    test(async {
        let mut rig = Rig::started().await;
        let (end, hangs) = mpsc::channel();
        rig.room.twist("pointer", Twist::Fail);
        rig.room.twist("show the desk", Twist::Hang(hangs));
        rig.send(Command::EnterPlay);
        rig.done("show the desk").await;
        for _ in 0..30 {
            tokio::time::advance(Duration::from_secs(1)).await;
        }
        let state = rig.after(Duration::ZERO).await;
        assert!(state.problem.is_some());
        assert_eq!((state.mode, state.switching_to), (Mode::Play, None));
        assert!(rig.log().contains("It took too long with the screens."));
        // The user can try again, once Windows is done with the first.
        drop(end);
        rig.send(Command::EnterDesktop);
        assert_eq!(rig.switched().await.problem, None);
        let mut things = rig.room.things();
        assert_eq!((things.tv(), &*things.on), ("off", &[DESK_SCREEN][..]));
    });
}

#[test]
fn a_tv_turned_on_again_after_a_slow_recovery_is_turned_off() {
    test(async {
        let mut rig = Rig::started().await;
        let (end, hangs) = mpsc::channel();
        rig.room.twist("pointer", Twist::Fail);
        rig.room.twist("show the desk", Twist::Hang(hangs));
        rig.send(Command::EnterPlay);
        rig.done("show the desk").await;
        // Leaves the TV less of the recovery's time than it needs.
        for _ in 0..6 {
            tokio::time::advance(Duration::from_secs(1)).await;
        }
        drop(end);
        rig.until(|state| state.switching_to.is_none()).await;
        assert!(rig.log().contains("It took too long with the TV"));
        rig.after(Duration::from_secs(60)).await;
        assert_eq!(rig.room.things().tv(), "off");

        rig.room.things().turn_tv_on_by_remote();
        rig.send(Command::EnterDesktop);
        rig.switched().await;
        assert_eq!(rig.room.things().tv(), "off");
    });
}
