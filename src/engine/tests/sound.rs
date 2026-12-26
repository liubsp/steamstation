//! The sound output of Play mode, and the way back from it.

use super::*;
use room::{Twist, device};
use std::sync::mpsc;

/// Longer than a new device is waited for.
const TOO_LATE: Duration = Duration::from_secs(35);

async fn with(priority: &[&str]) -> Rig {
    let mut rig = Rig::new().await;
    let priority = priority.iter().map(|id| device(id)).collect();
    rig.edit(|settings| settings.audio.priority = priority);
    rig.start().await;
    rig
}

fn sound(rig: &Rig) -> String {
    rig.room.things().sound.clone().expect("a default")
}

/// What was done to the sound since the last call.
fn changes(rig: &Rig) -> Vec<String> {
    let mut done = rig.room.done();
    done.retain(|step| step.starts_with("sound"));
    done
}

async fn play(rig: &mut Rig) {
    rig.send(Command::EnterPlay);
    let state = rig.switched().await;
    assert_eq!((state.mode, state.problem), (Mode::Play, None));
}

async fn leave(rig: &mut Rig) {
    rig.send(Command::EnterDesktop);
    let state = rig.switched().await;
    assert_eq!((state.mode, state.problem), (Mode::Desktop, None));
}

#[test]
fn the_first_connected_device_of_the_list_is_used() {
    test(async {
        let mut rig = with(&["receiver", "SPEAKERS", "headset"]).await;
        play(&mut rig).await;
        assert_eq!(changes(&rig), ["sound speakers, back to headset"]);
        leave(&mut rig).await;
        assert_eq!(changes(&rig), ["sound headset"]);

        // It may be in use already, or nothing in the list is there.
        for priority in ["headset", "receiver"] {
            let mut rig = with(&[priority]).await;
            play(&mut rig).await;
            rig.after(TOO_LATE).await;
            leave(&mut rig).await;
            assert_eq!(changes(&rig), [""; 0], "with {priority}");
        }
    });
}

#[test]
fn the_way_back_outlives_the_engine() {
    test(async {
        let mut rig = with(&["speakers"]).await;
        play(&mut rig).await;
        rig.stop().await;
        assert_eq!(rig.way_back().as_deref(), Some("headset"));
        rig.restart().await;
        rig.after(TOO_LATE).await;
        assert_eq!(sound(&rig), "speakers");
        // Entering again does not take Play mode's own output for the way back.
        play(&mut rig).await;
        assert_eq!(rig.way_back().as_deref(), Some("headset"));
        leave(&mut rig).await;
        assert_eq!(sound(&rig), "headset");
        assert_eq!(rig.way_back(), None);

        // Killed right after the change.
        rig.room.done();
        let (end, hangs) = mpsc::channel();
        rig.room.twist("pointer", Twist::Hang(hangs));
        rig.send(Command::EnterPlay);
        rig.done("pointer").await;
        let restarted = rig.restart();
        drop(end);
        restarted.await;
        assert_eq!(sound(&rig), "speakers");
        leave(&mut rig).await;
        assert_eq!(sound(&rig), "headset");
    });
}

#[test]
fn an_output_of_play_mode_is_never_the_way_back() {
    test(async {
        let mut rig = with(&["receiver", "speakers"]).await;
        play(&mut rig).await;
        rig.stop().await;
        rig.room.things().sounds.push("receiver");
        rig.restart().await;
        play(&mut rig).await;
        assert_eq!(sound(&rig), "receiver");
        leave(&mut rig).await;
        assert_eq!(sound(&rig), "headset");
    });
}

#[test]
fn an_output_the_user_chooses_in_play_mode_stays() {
    test(async {
        let mut rig = with(&["speakers"]).await;
        rig.room.things().sounds.push("dock");
        play(&mut rig).await;
        wait(3000).await;
        rig.room.things().sound = Some("dock".to_owned());
        rig.after(TOO_LATE).await;
        assert_eq!(sound(&rig), "dock");
        leave(&mut rig).await;
        assert_eq!(sound(&rig), "headset");
    });
}

#[test]
fn a_way_back_from_long_ago_gives_way_to_the_output_in_use() {
    test(async {
        let mut rig = with(&["speakers"]).await;
        rig.room.things().sounds.push("dock");
        play(&mut rig).await;
        rig.after(TOO_LATE).await;
        // The user goes back without SteamStation.
        rig.room.things().on = vec![room::DESK_SCREEN];
        rig.room.things().sound = Some("dock".to_owned());
        rig.send(Command::Refresh);
        rig.after(Duration::from_secs(1)).await;
        changes(&rig);
        rig.room.twist("pointer", Twist::Fail);
        rig.send(Command::EnterPlay);
        rig.switched().await;
        let expected = ["sound speakers, back to dock", "sound dock"];
        assert_eq!(changes(&rig), expected);
    });
}

#[test]
fn a_better_device_that_appears_late_is_used() {
    test(async {
        let mut rig = with(&["receiver", "speakers", "dock"]).await;
        play(&mut rig).await;
        // One further down the list changes nothing.
        rig.room.things().sounds.push("dock");
        rig.after(Duration::from_secs(5)).await;
        assert_eq!(changes(&rig), ["sound speakers, back to headset"]);
        rig.room.things().sounds.push("receiver");
        rig.after(Duration::from_secs(5)).await;
        assert_eq!(changes(&rig), ["sound receiver, back to headset"]);
        leave(&mut rig).await;
        assert_eq!(sound(&rig), "headset");

        // Once Play mode is left, or after half a minute, nothing is.
        let mut rig = with(&["receiver"]).await;
        play(&mut rig).await;
        leave(&mut rig).await;
        rig.room.things().sounds.push("receiver");
        rig.after(TOO_LATE).await;
        assert_eq!(changes(&rig), [""; 0]);
        rig.room.things().sounds.pop();
        play(&mut rig).await;
        rig.after(TOO_LATE).await;
        rig.room.things().sounds.push("receiver");
        rig.after(TOO_LATE).await;
        assert_eq!(changes(&rig), [""; 0]);

        // Nor when there was no output to go back to.
        let mut rig = with(&["receiver"]).await;
        rig.room.things().sound = None;
        play(&mut rig).await;
        leave(&mut rig).await;
        rig.room.things().sounds.push("receiver");
        rig.after(TOO_LATE).await;
        assert_eq!(changes(&rig), [""; 0]);
    });
}

#[test]
fn trouble_with_the_sound_never_fails_a_switch() {
    test(async {
        let mut rig = with(&["speakers"]).await;
        rig.room.twist("sound speakers", Twist::Fail);
        play(&mut rig).await;
        assert!(
            rig.log()
                .contains("Audio output was not changed: It was refused.")
        );
        assert_eq!(rig.way_back().as_deref(), Some("headset"));
        // It is tried again as if it had just appeared.
        rig.after(Duration::from_secs(2)).await;
        assert_eq!(sound(&rig), "speakers");

        rig.room.twist("sound headset", Twist::Fail);
        leave(&mut rig).await;
        assert!(
            rig.log()
                .contains("Audio output was not restored: It was refused.")
        );
        assert_eq!((sound(&rig).as_str(), rig.way_back()), ("headset", None));
    });
}

/// The outputs that are there now, and the one Windows went to.
fn outputs(rig: &Rig, sounds: &[&'static str], default: &str) {
    let mut things = rig.room.things();
    things.sounds = sounds.to_vec();
    things.sound = Some(default.to_owned());
}

/// A PC whose sound comes from its monitor. The ids in the list are old.
async fn at_the_monitor(priority: &[&str]) -> Rig {
    let rig = with(priority).await;
    outputs(&rig, &["monitor#2", "onboard"], "monitor#2");
    rig
}

async fn wait(milliseconds: u64) {
    sleep(Duration::from_millis(milliseconds)).await;
}

/// Asks for a mode, and waits until its screen shows and the outputs of the
/// other are gone.
async fn show(rig: &Rig, command: Command) {
    let step = if command == Command::EnterPlay {
        "show the TV"
    } else {
        "show the desk"
    };
    rig.room.done();
    rig.send(command);
    rig.done(step).await;
    outputs(rig, &["onboard"], "onboard");
}

#[test]
fn outputs_that_come_and_go_under_other_ids_are_found_in_both_directions() {
    test(async {
        let mut rig = at_the_monitor(&["tv#1", "monitor#1", "onboard"]).await;
        show(&rig, Command::EnterPlay).await;
        wait(1000).await;
        outputs(&rig, &["onboard", "tv#2"], "onboard");
        wait(200).await;
        outputs(&rig, &["onboard"], "onboard");
        wait(2000).await;
        outputs(&rig, &["onboard", "tv#3"], "onboard");
        wait(3000).await;
        assert_eq!(sound(&rig), "tv#3");
        assert_eq!(rig.way_back().as_deref(), Some("monitor#2"));
        // Windows may leave it a little before the list says that it is gone.
        rig.room.things().sound = Some("onboard".to_owned());
        wait(700).await;
        outputs(&rig, &["onboard"], "onboard");
        wait(1500).await;
        outputs(&rig, &["onboard", "tv#3"], "onboard");
        let state = rig.after(TOO_LATE).await;
        assert_eq!(sound(&rig), "tv#3");
        assert_eq!(state.sound.priority[0].connected, Some(true));

        show(&rig, Command::EnterDesktop).await;
        wait(1000).await;
        outputs(&rig, &["onboard", "monitor#3"], "onboard");
        wait(2400).await;
        assert_eq!(sound(&rig), "monitor#3");
        outputs(&rig, &["onboard"], "onboard");
        wait(1600).await;
        outputs(&rig, &["onboard", "monitor#4"], "onboard");
        wait(1500).await;
        assert_eq!(sound(&rig), "monitor#4");
        let state = rig.after(TOO_LATE).await;
        assert_eq!((state.mode, state.problem), (Mode::Desktop, None));
        assert_eq!((sound(&rig).as_str(), rig.way_back()), ("monitor#4", None));
        assert!(!rig.log().contains("no longer available"));
    });
}

#[test]
fn of_two_outputs_with_one_name_the_very_same_is_used() {
    test(async {
        let mut rig = with(&["twin#2"]).await;
        rig.room.things().sounds.extend(["twin#1", "twin#2"]);
        play(&mut rig).await;
        assert_eq!(sound(&rig), "twin#2");
        leave(&mut rig).await;

        let mut rig = with(&["speakers"]).await;
        let there = ["twin#1", "twin#2", "speakers"];
        outputs(&rig, &there, "twin#2");
        play(&mut rig).await;
        assert_eq!(sound(&rig), "speakers");
        leave(&mut rig).await;
        assert_eq!(sound(&rig), "twin#2");

        // Either will do for one that is not there.
        let mut rig = with(&["twin#3"]).await;
        outputs(&rig, &there, "twin#2");
        play(&mut rig).await;
        assert_eq!(changes(&rig), [""; 0]);
    });
}

#[test]
fn the_way_back_is_kept_when_windows_itself_goes_to_another_output() {
    test(async {
        let mut rig = with(&["tv"]).await;
        show(&rig, Command::EnterPlay).await;
        outputs(&rig, &["headset", "onboard", "tv"], "tv");
        rig.after(TOO_LATE).await;
        leave(&mut rig).await;
        assert_eq!(sound(&rig), "headset");

        // Nor does Play mode, chosen again, take what it finds for the way back.
        let mut rig = at_the_monitor(&["tv"]).await;
        show(&rig, Command::EnterPlay).await;
        rig.after(TOO_LATE).await;
        rig.send(Command::EnterPlay);
        rig.switched().await;
        show(&rig, Command::EnterDesktop).await;
        outputs(&rig, &["onboard", "monitor#2"], "onboard");
        rig.after(TOO_LATE).await;
        assert_eq!(sound(&rig), "monitor#2");
    });
}

#[test]
fn an_output_the_user_chooses_while_another_is_looked_for_stays() {
    test(async {
        let mut rig = at_the_monitor(&["tv", "onboard"]).await;
        rig.send(Command::EnterPlay);
        rig.done("show the TV").await;
        outputs(&rig, &["onboard", "headset"], "onboard");
        wait(3000).await;
        rig.room.things().sound = Some("headset".to_owned());
        wait(3000).await;
        outputs(&rig, &["onboard", "headset", "tv"], "headset");
        rig.after(TOO_LATE).await;
        assert_eq!(sound(&rig), "headset");
        assert_eq!(rig.way_back().as_deref(), Some("monitor#2"));

        show(&rig, Command::EnterDesktop).await;
        outputs(&rig, &["onboard", "headset"], "onboard");
        wait(3000).await;
        rig.room.things().sound = Some("headset".to_owned());
        wait(3000).await;
        assert_eq!(rig.way_back(), None);
        outputs(&rig, &["onboard", "headset", "monitor#2"], "headset");
        rig.after(TOO_LATE).await;
        assert_eq!(sound(&rig), "headset");
        assert!(!rig.log().contains("no longer available"));
    });
}

#[test]
fn play_mode_during_the_way_back_does_not_lose_it() {
    test(async {
        // Once before the output is there again, and once while it is gone after
        // it had been.
        for seen in [false, true] {
            let mut rig = at_the_monitor(&["tv"]).await;
            show(&rig, Command::EnterPlay).await;
            rig.switched().await;
            show(&rig, Command::EnterDesktop).await;
            if seen {
                outputs(&rig, &["onboard", "monitor#3"], "onboard");
                wait(2000).await;
                assert_eq!((sound(&rig).as_str(), rig.way_back()), ("monitor#3", None));
                outputs(&rig, &["onboard"], "onboard");
            }
            rig.switched().await;
            show(&rig, Command::EnterPlay).await;
            rig.switched().await;
            show(&rig, Command::EnterDesktop).await;
            wait(5000).await;
            outputs(&rig, &["onboard", "monitor#4"], "onboard");
            rig.after(TOO_LATE).await;
            assert_eq!(
                (sound(&rig).as_str(), rig.way_back()),
                ("monitor#4", None),
                "{seen}"
            );
        }
    });
}

#[test]
fn a_play_mode_that_fails_finds_the_way_back_too() {
    test(async {
        let mut rig = at_the_monitor(&["tv", "onboard"]).await;
        rig.room.twist("pointer", Twist::Fail);
        show(&rig, Command::EnterPlay).await;
        rig.done("show the desk").await;
        wait(3000).await;
        // Windows goes to one that appears, which is not the user's choice.
        outputs(&rig, &["onboard", "tv"], "tv");
        wait(3000).await;
        outputs(&rig, &["onboard", "monitor#3"], "onboard");
        let state = rig.after(TOO_LATE).await;
        assert_eq!(state.mode, Mode::Desktop);
        assert!(state.problem.is_some());
        assert_eq!((sound(&rig).as_str(), rig.way_back()), ("monitor#3", None));

        // Unless there is no desktop to hear it at.
        rig.room.twist("pointer", Twist::Fail);
        rig.room.twist("show the desk", Twist::Fail);
        show(&rig, Command::EnterPlay).await;
        assert_eq!(rig.after(TOO_LATE).await.mode, Mode::Play);
        assert_eq!(rig.way_back().as_deref(), Some("monitor#3"));
    });
}

#[test]
fn an_output_that_never_comes_back_holds_nothing_up() {
    test(async {
        const MISSING: &str =
            "The previous audio output is no longer available, so the current output was kept.";
        let mut rig = at_the_monitor(&["tv"]).await;
        show(&rig, Command::EnterPlay).await;
        rig.switched().await;
        show(&rig, Command::EnterDesktop).await;
        let began = Instant::now();
        rig.switched().await;
        assert!(began.elapsed() < Duration::from_secs(25));
        assert_eq!(rig.room.things().tv(), "off");
        assert!(!rig.log().contains(MISSING));
        rig.after(TOO_LATE).await;
        assert!(rig.log().contains(MISSING));
        assert_eq!((sound(&rig).as_str(), rig.way_back()), ("onboard", None));

        // An exit does not wait for it, and the next start looks again.
        outputs(&rig, &["onboard", "monitor#2"], "monitor#2");
        show(&rig, Command::EnterPlay).await;
        rig.switched().await;
        show(&rig, Command::EnterDesktop).await;
        rig.switched().await;
        assert!(rig.stop().await < Duration::from_secs(1));
        assert_eq!(rig.way_back().as_deref(), Some("monitor#2"));
        rig.restart().await;
        wait(3000).await;
        outputs(&rig, &["onboard", "monitor#3"], "onboard");
        rig.after(TOO_LATE).await;
        assert_eq!((sound(&rig).as_str(), rig.way_back()), ("monitor#3", None));
    });
}

#[test]
fn a_monitor_that_wakes_while_play_mode_begins_is_the_way_back() {
    test(async {
        for fails in [false, true] {
            let mut rig = with(&["tv", "monitor#1", "onboard"]).await;
            outputs(&rig, &["onboard"], "onboard");
            if fails {
                rig.room.twist("DPAD_CENTER", Twist::Fail);
            }
            rig.send(Command::EnterPlay);
            rig.done("TV on").await;
            outputs(&rig, &["onboard", "monitor#2"], "monitor#2");
            if !fails {
                rig.done("show the TV").await;
                outputs(&rig, &["onboard", "tv"], "onboard");
                rig.after(TOO_LATE).await;
                assert_eq!(rig.way_back().as_deref(), Some("monitor#2"));
                show(&rig, Command::EnterDesktop).await;
                outputs(&rig, &["onboard", "monitor#2"], "monitor#2");
            }
            rig.after(TOO_LATE).await;
            assert_eq!(
                (sound(&rig).as_str(), rig.way_back()),
                ("monitor#2", None),
                "{fails}"
            );
        }
    });
}

#[test]
fn an_output_that_goes_while_play_mode_begins_stays_the_way_back() {
    test(async {
        // The list may still have it when Windows has left it.
        for lag in [0, 600] {
            let mut rig = at_the_monitor(&["tv"]).await;
            rig.send(Command::EnterPlay);
            rig.done("DPAD_CENTER").await;
            rig.room.things().sound = Some("onboard".to_owned());
            wait(lag).await;
            outputs(&rig, &["onboard"], "onboard");
            rig.switched().await;
            assert_eq!(rig.way_back().as_deref(), Some("monitor#2"), "{lag}");
        }
    });
}

#[test]
fn what_windows_chooses_does_not_pass_for_the_users_choice() {
    test(async {
        type Moves = [(u64, &'static [&'static str], &'static str)];
        let cases: [&Moves; 3] = [
            // Windows follows a new one, at once or a little later.
            &[
                (3000, &["onboard", "tv"], "tv"),
                (0, &["onboard", "tv", "headset"], "headset"),
            ],
            &[
                (3000, &["onboard"], "onboard"),
                (300, &["onboard", "headset"], "onboard"),
                (3000, &["onboard", "headset"], "headset"),
                (0, &["onboard", "headset", "tv"], "headset"),
            ],
            // Two moves are not one choice that lasts.
            &[
                (3000, &["onboard", "headset", "dock"], "onboard"),
                (600, &["onboard", "headset", "dock"], "headset"),
                (900, &["onboard", "headset", "dock"], "dock"),
                (0, &["onboard", "headset", "dock", "tv"], "onboard"),
            ],
        ];
        for moves in cases {
            let mut rig = at_the_monitor(&["tv"]).await;
            show(&rig, Command::EnterPlay).await;
            for (time, sounds, default) in moves {
                outputs(&rig, sounds, default);
                wait(*time).await;
            }
            rig.after(TOO_LATE).await;
            assert_eq!(sound(&rig), "tv", "{moves:?}");
        }

        // Gone for a moment, whenever that is, and Windows stays where it went.
        for time in [3000, 3200, 3400, 3600, 3800] {
            let mut rig = at_the_monitor(&["tv"]).await;
            show(&rig, Command::EnterPlay).await;
            outputs(&rig, &["onboard", "tv"], "tv");
            wait(time).await;
            outputs(&rig, &["onboard"], "onboard");
            wait(600).await;
            outputs(&rig, &["onboard", "tv"], "onboard");
            rig.after(TOO_LATE).await;
            assert_eq!(sound(&rig), "tv", "after {time} ms");
        }
    });
}
