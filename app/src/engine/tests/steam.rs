//! Switching with Steam's Big Picture.

use super::*;
use room::Twist;

async fn automatic() -> Rig {
    let mut rig = Rig::new().await;
    rig.edit(|settings| settings.general.monitor_steam_automatically = true);
    assert!(rig.start().await.automatic);
    rig
}

/// Nothing happens because of what was done with Steam's windows.
async fn assert_calm(rig: &mut Rig) {
    let mode = rig.after(Duration::ZERO).await.mode;
    let state = rig.after(NOTICED).await;
    assert_eq!((state.mode, state.switching_to), (mode, None));
    assert_eq!(rig.room.done(), [""; 0]);
}

#[test]
fn it_switches_with_big_picture() {
    test(async {
        let mut rig = automatic().await;
        rig.pc.show_big_picture(true);
        assert_eq!(rig.switched().await.mode, Mode::Play);
        let entering = [
            "TV on",
            "KEYS",
            "show the TV",
            "picture",
            "pointer",
            "to the front",
        ];
        assert_eq!(rig.room.done(), steps(&entering));

        rig.pc.show_big_picture(false);
        assert_eq!(rig.switched().await.mode, Mode::Desktop);
        assert_eq!(rig.room.done(), ["show the desk", "TV off"]);

        // Closing it early turns back.
        rig.pc.show_big_picture(true);
        rig.done("TV on").await;
        rig.pc.show_big_picture(false);
        let state = rig
            .until(|state| state.switching_to == Some(Mode::Desktop))
            .await;
        assert_eq!(state.mode, Mode::Desktop);
        assert_eq!(
            rig.until(|state| state.switching_to.is_none())
                .await
                .problem,
            None
        );
        rig.room.done();
        assert_calm(&mut rig).await;
    });
}

#[test]
fn switching_by_hand_is_not_undone_or_done_again_by_its_own_effect_on_steam() {
    test(async {
        let mut rig = automatic().await;
        // Steam is slow, or does nothing at all.
        rig.pc.steam_obeys.set(false);
        rig.play().await;
        assert_calm(&mut rig).await;
        // Much later than an echo would come, but Play mode is on already.
        rig.pc.show_big_picture(true);
        assert_calm(&mut rig).await;

        rig.send(Command::EnterDesktop);
        rig.switched().await;
        rig.room.done();
        rig.pc.show_big_picture(false);
        assert_calm(&mut rig).await;

        // The next time is not an echo.
        rig.pc.show_big_picture(true);
        assert_eq!(rig.switched().await.mode, Mode::Play);
    });
}

#[test]
fn a_switch_by_hand_happens_once_when_steam_follows() {
    test(async {
        let mut rig = automatic().await;
        rig.send(Command::EnterPlay);
        assert_eq!(rig.switched().await.mode, Mode::Play);
        rig.after(NOTICED).await;
        let entering = [
            "open Big Picture",
            "TV on",
            "KEYS",
            "show the TV",
            "picture",
            "pointer",
            "to the front",
        ];
        assert_eq!(rig.room.done(), steps(&entering));

        rig.send(Command::EnterDesktop);
        assert_eq!(rig.switched().await.mode, Mode::Desktop);
        rig.after(NOTICED).await;
        let leaving = ["close Big Picture", "show the desk", "TV off"];
        assert_eq!(rig.room.done(), leaving);
    });
}

#[test]
fn a_session_by_hand_ends_with_big_picture_while_automatic_switching_is_off() {
    test(async {
        let mut rig = Rig::started().await;
        rig.pc.show_big_picture(true);
        assert_calm(&mut rig).await;
        rig.pc.show_big_picture(false);
        assert_calm(&mut rig).await;

        rig.play().await;
        rig.pc.show_big_picture(false);
        let state = rig.switched().await;
        assert_eq!((state.mode, state.problem), (Mode::Desktop, None));
        assert_eq!(rig.room.done(), ["show the desk", "TV off"]);
        // Only that session.
        rig.pc.show_big_picture(true);
        assert_calm(&mut rig).await;
        rig.pc.show_big_picture(false);
        assert_calm(&mut rig).await;

        // Automatic switching in between makes no difference.
        rig.play().await;
        rig.send(Command::ToggleAutomatic);
        assert_calm(&mut rig).await;
        rig.send(Command::ToggleAutomatic);
        assert_calm(&mut rig).await;
        rig.pc.show_big_picture(false);
        assert_eq!(rig.switched().await.mode, Mode::Desktop);
    });
}

#[test]
fn a_session_goes_on_after_a_restart_of_the_engine() {
    test(async {
        for on in [false, true] {
            let mut rig = Rig::new().await;
            rig.edit(|settings| settings.general.monitor_steam_automatically = on);
            rig.start().await;
            rig.play().await;
            rig.stop().await;
            assert_eq!(rig.restart().await.mode, Mode::Play);
            assert_calm(&mut rig).await;
            rig.pc.show_big_picture(false);
            assert_eq!(rig.switched().await.mode, Mode::Desktop);
            assert_eq!(rig.room.done(), ["show the desk", "TV off"]);
        }
    });
}

#[test]
fn a_replaced_play_mode_is_not_left_again_when_big_picture_closes() {
    test(async {
        let mut rig = Rig::started().await;
        rig.pc.steam_obeys.set(false);
        rig.pc.show_big_picture(true);
        rig.send(Command::EnterPlay);
        rig.done("to the front").await;
        rig.send(Command::EnterDesktop);
        rig.until(|state| state.switching_to == Some(Mode::Desktop))
            .await;
        rig.until(|state| state.switching_to.is_none()).await;
        rig.room.done();
        rig.pc.show_big_picture(false);
        assert_calm(&mut rig).await;
    });
}

#[test]
fn it_can_only_be_automatic_once_the_setup_is_finished() {
    test(async {
        let mut rig = Rig::new().await;
        rig.edit(|settings| {
            settings.general.monitor_steam_automatically = true;
            settings.control.power_verified = false;
        });
        let state = rig.start().await;
        assert!(!state.automatic);
        assert_eq!(
            state.notice.expect("a notice").text,
            "Automatic switching was turned off, because the setup is not finished."
        );
        assert!(!rig.saved().general.monitor_steam_automatically);

        rig.send(Command::SetAutomatic { on: true });
        let state = rig.until(|_| true).await;
        assert!(!state.automatic);
        assert_eq!(
            state.notice.expect("a notice").text,
            "Finish the setup before turning on automatic switching."
        );
        rig.pc.show_big_picture(true);
        assert_calm(&mut rig).await;
    });
}

#[test]
fn losing_track_of_steam_is_shown_until_a_switch_works() {
    test(async {
        let mut rig = Rig::new().await;
        rig.edit(|settings| settings.general.monitor_steam_automatically = true);
        rig.room.twist("watch Steam", Twist::Fail);
        rig.start().await;
        let state = rig.until(|state| state.problem.is_some()).await;
        assert_eq!(
            state.problem.as_deref(),
            Some("SteamStation stopped following Steam. Restart it to try again.")
        );
        rig.play().await;
    });
}

#[test]
fn a_late_big_picture_does_not_undo_a_return_to_the_desktop() {
    test(async {
        // It opens while the return runs, and soon after it.
        for after_it in [false, true] {
            let mut rig = automatic().await;
            rig.pc.steam_obeys.set(false);
            rig.send(Command::EnterPlay);
            rig.done("DPAD_CENTER").await;
            rig.send(Command::EnterDesktop);
            rig.until(|state| state.switching_to == Some(Mode::Desktop))
                .await;
            rig.room.done();
            if after_it {
                rig.until(|state| state.switching_to.is_none()).await;
            }
            rig.pc.show_big_picture(true);
            rig.after(Duration::from_secs(60)).await;
            assert!(!rig.room.has_done("TV on"), "after it: {after_it}");
            assert_calm_at(&mut rig, Mode::Desktop).await;
        }
    });
}

async fn assert_calm_at(rig: &mut Rig, mode: Mode) {
    rig.room.done();
    assert_calm(rig).await;
    assert_eq!(rig.after(Duration::ZERO).await.mode, mode);
}

#[test]
fn play_mode_by_hand_does_not_end_before_big_picture_was_open() {
    test(async {
        for on in [false, true] {
            let mut rig = Rig::new().await;
            rig.edit(|settings| settings.general.monitor_steam_automatically = on);
            rig.start().await;
            if on {
                // One that was open before does not count.
                rig.pc.show_big_picture(true);
                rig.switched().await;
                rig.send(Command::EnterDesktop);
                rig.switched().await;
            }
            rig.pc.steam_obeys.set(false);
            rig.play().await;
            rig.after(Duration::from_secs(120)).await;
            assert_calm_at(&mut rig, Mode::Play).await;
            // Steam is there at last.
            rig.pc.show_big_picture(true);
            assert_calm_at(&mut rig, Mode::Play).await;
            rig.pc.show_big_picture(false);
            assert_eq!(rig.switched().await.mode, Mode::Desktop);
        }
    });
}

#[test]
fn closing_big_picture_while_entering_by_hand_turns_back() {
    test(async {
        let mut rig = Rig::started().await;
        rig.send(Command::EnterPlay);
        rig.done("HOME").await;
        rig.pc.show_big_picture(false);
        rig.until(|state| state.switching_to == Some(Mode::Desktop))
            .await;
        let state = rig.until(|state| state.switching_to.is_none()).await;
        assert_eq!((state.mode, state.problem), (Mode::Desktop, None));
        assert!(!rig.room.has_done("show the TV"));
    });
}

#[test]
fn automatic_switching_can_be_changed_during_a_switch() {
    test(async {
        for on in [false, true] {
            let mut rig = Rig::new().await;
            rig.edit(|settings| settings.general.monitor_steam_automatically = on);
            rig.start().await;
            rig.send(Command::EnterPlay);
            rig.done("DPAD_CENTER").await;
            rig.send(Command::SetAutomatic { on: !on });
            let state = rig.switched().await;
            assert_eq!((state.mode, state.automatic), (Mode::Play, !on));
            assert_calm_at(&mut rig, Mode::Play).await;
            rig.pc.steam_obeys.set(false);
            rig.send(Command::EnterDesktop);
            rig.done("show the desk").await;
            // Big Picture is still open, but the user wants the desktop.
            rig.send(Command::SetAutomatic { on });
            rig.send(Command::SetAutomatic { on: true });
            assert_eq!(rig.switched().await.mode, Mode::Desktop);
            assert!(!rig.room.has_done("TV on"));
        }
    });
}

#[test]
fn turning_automatic_switching_on_or_off_counts_at_once() {
    test(async {
        let mut rig = Rig::started().await;
        rig.send(Command::ToggleAutomatic);
        rig.pc.show_big_picture(true);
        assert_eq!(rig.switched().await.mode, Mode::Play);
        rig.send(Command::ToggleAutomatic);
        rig.pc.show_big_picture(false);
        assert_calm_at(&mut rig, Mode::Play).await;
    });
}

#[test]
fn a_play_mode_that_failed_has_no_session_to_end() {
    test(async {
        let mut rig = Rig::started().await;
        rig.room.twist("TV on", Twist::Fail);
        rig.send(Command::EnterPlay);
        assert!(rig.switched().await.problem.is_some());
        assert_calm_at(&mut rig, Mode::Desktop).await;
        rig.pc.show_big_picture(false);
        assert_calm_at(&mut rig, Mode::Desktop).await;
    });
}

#[test]
fn a_big_picture_that_still_closes_does_not_end_the_next_play_mode() {
    test(async {
        let mut rig = automatic().await;
        rig.play().await;
        rig.after(NOTICED).await;
        // Steam is slow to close it, and slower to open it again.
        rig.pc.steam_obeys.set(false);
        rig.send(Command::EnterDesktop);
        rig.after(Duration::from_secs(1)).await;
        rig.send(Command::EnterPlay);
        rig.after(Duration::from_millis(500)).await;
        rig.pc.show_big_picture(false);
        rig.after(Duration::from_secs(60)).await;
        rig.pc.show_big_picture(true);
        assert_calm_at(&mut rig, Mode::Play).await;
    });
}
