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
        assert_eq!(changes(&rig), ["sound SPEAKERS, back to headset"]);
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
        play(&mut rig).await;
        rig.room.things().sounds.push("dock");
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
        let mut rig = Rig::new().await;
        rig.edit(|settings| {
            settings.audio.priority = vec![device("speakers")];
            settings.audio.pending_restore_device_id = Some("dock".to_owned());
        });
        rig.room.things().sounds.push("dock");
        rig.start().await;
        rig.room.twist("pointer", Twist::Fail);
        rig.send(Command::EnterPlay);
        rig.switched().await;
        let expected = ["sound speakers, back to headset", "sound headset"];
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

        // A failed return is tried again the next time.
        rig.room.twist("sound headset", Twist::Fail);
        leave(&mut rig).await;
        assert_eq!(rig.room.things().tv(), "off");
        assert_eq!(rig.way_back().as_deref(), Some("headset"));
        leave(&mut rig).await;
        assert_eq!((sound(&rig).as_str(), rig.way_back()), ("headset", None));

        // An output that is gone is not waited for.
        play(&mut rig).await;
        rig.room.things().sounds.retain(|id| *id != "headset");
        leave(&mut rig).await;
        assert_eq!((sound(&rig).as_str(), rig.way_back()), ("speakers", None));
        assert!(rig.log().contains(
            "The previous audio output is no longer available, so the current output was kept."
        ));
    });
}
