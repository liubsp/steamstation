//! What Settings changes, checks and shows.

use super::*;
use crate::{
    engine::fake_home_assistant::{REMOTE, TOKEN},
    protocol::{Check, CheckState, Pins, Source, Step},
};
use room::{DESK_SCREEN, device};
use std::os::windows::fs::OpenOptionsExt;

const FILE_SHARE_DELETE: u32 = 4;

fn open(state: &State) -> Vec<Step> {
    let open = state.setup.iter().filter(|step| !step.done);
    open.map(|step| step.step).collect()
}

fn pins(width: u32, height: u32, rate: u32, hdr: Option<bool>) -> Pins {
    Pins {
        width: Some(width),
        height: Some(height),
        rate: Some(rate),
        hdr,
    }
}

impl Rig {
    /// The state after everything a command does at once.
    async fn change(&mut self, command: Command) -> State {
        self.send(command);
        self.after(Duration::from_millis(500)).await
    }

    async fn checked(&mut self, command: Command, check: fn(&State) -> &Check) -> State {
        self.send(command);
        self.until(|state| check(state).state == CheckState::Running)
            .await;
        self.until(|state| check(state).state != CheckState::Running)
            .await
    }

    async fn power_tested(&mut self) -> State {
        self.checked(Command::TestPower, |state| &state.tv.power)
            .await
    }

    async fn input_tested(&mut self) -> State {
        self.checked(Command::TestInput, |state| &state.tv.input)
            .await
    }

    fn address(&self) -> String {
        self.home_assistant.settings().control.base_url
    }
}

fn notice(state: &State) -> (bool, &str) {
    let notice = state.notice.as_ref().expect("a notice");
    (notice.ok, &notice.text)
}

#[test]
fn a_new_installation_is_ready_once_everything_is_chosen_and_tested() {
    test(async {
        let mut rig = Rig::new().await;
        rig.edit(|settings| *settings = Settings::default());
        rig.home_assistant.tokens().remove().expect("removed");
        let state = rig.start().await;
        let all = [
            Step::Screen,
            Step::Connection,
            Step::Remote,
            Step::Power,
            Step::Input,
        ];
        assert_eq!(open(&state), all);
        assert_eq!(state.health, None);

        let id = TV_SCREEN.to_owned();
        let state = rig.change(Command::SetScreen { id }).await;
        assert_eq!(open(&state), all[1..]);
        let url = format!(" {} ", rig.address());
        rig.change(Command::SetConnection {
            url,
            allow_untrusted: false,
        })
        .await;
        let token = TOKEN.to_owned();
        let state = rig.change(Command::SetToken { token }).await;
        assert_eq!(
            notice(&state),
            (true, "Access token stored for this Windows account.")
        );
        // The check comes on its own.
        assert_eq!(state.tv.connection.text, "Connected. 2 TV remotes found.");
        assert_eq!(open(&state), all[2..]);
        let remotes: Vec<(&str, &str)> = state
            .tv
            .remotes
            .iter()
            .map(|remote| (&*remote.id, &*remote.name))
            .collect();
        let expected = [(REMOTE, "Living room TV"), ("remote.den", "remote.den")];
        assert_eq!(remotes, expected);

        let id = REMOTE.to_owned();
        let state = rig.change(Command::SetRemote { id }).await;
        assert_eq!(open(&state), all[3..]);
        let state = rig.power_tested().await;
        assert_eq!(state.tv.power.text, "The TV turned on and off as asked.");
        let state = rig.input_tested().await;
        assert_eq!(
            state.tv.input.text,
            "HDMI 1 was selected. Check that the TV shows this PC."
        );
        assert_eq!(open(&state), []);
        let mut expected = vec!["TV on", "TV off"];
        expected.extend(KEYS);
        assert_eq!(rig.room.done(), expected);
        assert!(rig.change(Command::ToggleAutomatic).await.automatic);

        rig.stop().await;
        assert!(rig.restart().await.automatic);
        assert!(!rig.log().contains(TOKEN));
    });
}

#[test]
fn changing_what_was_tested_asks_for_the_test_again() {
    test(async {
        let mut rig = Rig::started().await;
        let state = rig.change(Command::SetHdmi { number: 5 }).await;
        assert_eq!((open(&state), state.tv.hdmi), (vec![], 1));
        let state = rig.change(Command::SetHdmi { number: 3 }).await;
        assert_eq!(open(&state), [Step::Input]);
        let id = "remote.den".to_owned();
        let state = rig.change(Command::SetRemote { id }).await;
        assert_eq!(open(&state), [Step::Power, Step::Input]);
        rig.room.things().home_assistant_works = false;
        let url = rig.address().replace("127.0.0.1", "localhost");
        let state = rig
            .change(Command::SetConnection {
                url: url.clone(),
                allow_untrusted: false,
            })
            .await;
        assert_eq!(open(&state), [Step::Connection, Step::Power, Step::Input]);
        assert_eq!(state.tv.connection.state, CheckState::Failed);

        // One that can't be right is not saved.
        let state = rig
            .change(Command::SetConnection {
                url: "ha.example".to_owned(),
                allow_untrusted: false,
            })
            .await;
        assert_eq!(state.tv.url, url);
        assert_eq!(
            notice(&state),
            (
                false,
                "The Home Assistant address must start with http:// or https://."
            )
        );
        let state = rig.change(Command::RemoveToken).await;
        assert!(!state.tv.token_stored);
    });
}

#[test]
fn a_failed_check_does_not_undo_the_setup() {
    test(async {
        let mut rig = Rig::started().await;
        rig.room.things().home_assistant_works = false;
        rig.checked(Command::CheckConnection, |state| &state.tv.connection)
            .await;
        rig.power_tested().await;
        let state = rig.input_tested().await;
        for check in [&state.tv.connection, &state.tv.power, &state.tv.input] {
            assert_eq!(check.state, CheckState::Failed);
        }
        assert_eq!(state.tv.power.text, "Home Assistant returned 500.");
        assert_eq!(open(&state), []);
        assert_eq!(state.tv.remote.as_deref(), Some(REMOTE));

        rig.room.things().home_assistant_works = true;
        assert_eq!(rig.power_tested().await.tv.power.state, CheckState::Ok);

        rig.room.things().tv_obeys = false;
        assert_eq!(
            rig.power_tested().await.tv.power.text,
            "Power on failed: Power-on remained in Home Assistant state 'off' until the configured timeout."
        );
    });
}

#[test]
fn tests_and_switches_do_not_run_beside_each_other() {
    test(async {
        let mut rig = Rig::started().await;
        rig.send(Command::EnterPlay);
        rig.done("TV on").await;
        let state = rig.change(Command::TestPower).await;
        assert_eq!(
            notice(&state),
            (false, "Wait until the switch is finished.")
        );
        rig.send(Command::EnterDesktop);
        rig.until(|state| state.switching_to == Some(Mode::Desktop))
            .await;
        rig.until(|state| state.switching_to.is_none()).await;
        rig.room.done();

        rig.send(Command::TestPower);
        rig.done("TV on").await;
        let state = rig.change(Command::TestInput).await;
        assert_eq!(
            notice(&state),
            (false, "Wait until the running test is finished.")
        );
        rig.until(|state| state.tv.power.state == CheckState::Ok)
            .await;
        assert_eq!(rig.room.done(), ["TV on", "TV off"]);
    });
}

#[test]
fn the_power_test_never_turns_off_the_only_screen() {
    test(async {
        let mut rig = Rig::started().await;
        rig.play().await;
        let state = rig.change(Command::TestPower).await;
        assert_eq!(
            notice(&state),
            (
                false,
                "The test turns the TV off, and it is the only screen in use. Return to the desktop first."
            )
        );
        rig.after(Duration::from_secs(120)).await;
        assert_eq!(rig.room.things().tv(), "on");

        rig.send(Command::EnterDesktop);
        rig.switched().await;
        assert_eq!(rig.power_tested().await.tv.power.state, CheckState::Ok);
    });
}

#[test]
fn a_switch_takes_the_tv_over_from_a_running_test() {
    test(async {
        let mut rig = Rig::started().await;
        rig.send(Command::TestPower);
        rig.done("TV on").await;
        rig.room.done();
        rig.send(Command::EnterPlay);
        let state = rig.switched().await;
        assert_eq!((state.mode, state.problem), (Mode::Play, None));
        assert_eq!(state.tv.power.state, CheckState::Idle);
        // Long after the test would have turned it off.
        rig.after(Duration::from_secs(120)).await;
        assert_eq!(rig.room.things().tv(), "on");
        assert!(!rig.room.has_done("TV off"));
    });
}

#[test]
fn a_switch_proves_nothing_about_settings_it_did_not_use() {
    test(async {
        let mut rig = Rig::started().await;
        rig.send(Command::EnterPlay);
        rig.done("DPAD_CENTER").await;
        rig.send(Command::SetHdmi { number: 2 });
        let state = rig.switched().await;
        assert_eq!((state.mode, open(&state)), (Mode::Play, vec![Step::Input]));
    });
}

#[test]
fn a_tv_that_a_test_turned_on_is_off_again_when_the_test_is_given_up() {
    test(async {
        let mut rig = Rig::started().await;
        rig.send(Command::TestPower);
        rig.done("TV on").await;
        let took = rig.stop().await;
        assert!(took < Duration::from_secs(25), "{took:?}");
        assert_eq!(rig.room.done(), ["TV on", "TV off"]);

        // It may be on its way off already.
        for command in [Command::EnterPlay, Command::EnterDesktop] {
            let mut rig = Rig::started().await;
            let mode = if command == Command::EnterPlay {
                Mode::Play
            } else {
                Mode::Desktop
            };
            rig.send(Command::TestPower);
            rig.done("TV off").await;
            rig.send(command);
            let state = rig.switched().await;
            assert_eq!((state.mode, state.problem), (mode, None));
            let done = rig.room.done();
            assert_eq!(done.iter().filter(|step| *step == "TV off").count(), 1);
        }

        // Also by a switch that can't begin.
        for command in [Command::EnterPlay, Command::EnterDesktop] {
            let mut rig = Rig::new().await;
            rig.edit(|settings| settings.displays.calibration_required = true);
            rig.start().await;
            rig.send(Command::TestPower);
            rig.done("TV on").await;
            rig.send(command);
            assert!(rig.switched().await.problem.is_some());
            assert_eq!(rig.room.things().tv(), "off");
        }
    });
}

#[test]
fn the_picture_follows_what_the_screen_can_show() {
    test(async {
        let mut rig = Rig::started().await;
        let state = rig.change(Command::EnableScreen).await;
        assert_eq!(state.screen.source, Source::Live);
        let wrong = pins(1920, 1080, 120, None);
        let state = rig.change(Command::SetPins { pins: wrong }).await;
        assert_eq!(
            notice(&state),
            (
                false,
                "The play screen does not support that resolution and refresh rate together."
            )
        );
        assert_eq!(state.screen.pins, Pins::default());
        let state = rig.change(Command::PinCurrent).await;
        assert_eq!(state.screen.pins, pins(3840, 2160, 120, Some(true)));

        // The pictures stay known while it is unplugged.
        rig.room.things().on = vec![DESK_SCREEN];
        rig.room.things().connected = vec![DESK_SCREEN];
        let screen = rig.change(Command::Refresh).await.screen;
        assert_eq!((screen.source, screen.connected), (Source::Saved, false));
        assert_eq!(screen.selected.as_deref(), Some(TV_SCREEN));
        let name = "Saved play screen (not connected)";
        assert!(screen.choices.iter().any(|choice| choice.name == name));
        let widths: Vec<u32> = screen.resolutions.iter().map(|size| size.width).collect();
        assert_eq!(widths, [3840, 1920]);
        let known = pins(1920, 1080, 60, None);
        let state = rig.change(Command::SetPins { pins: known }).await;
        assert_eq!(state.screen.pins, known);

        // Another screen has its own.
        let id = DESK_SCREEN.to_owned();
        let screen = rig.change(Command::SetScreen { id }).await.screen;
        assert_eq!(screen.pins, Pins::default());
        assert_eq!(screen.resolutions.len(), 1);
    });
}

#[test]
fn a_sound_device_keeps_its_place_while_it_is_unplugged() {
    test(async {
        fn shown(list: &[crate::protocol::SoundDevice]) -> Vec<(&str, Option<bool>)> {
            list.iter().map(|it| (&*it.id, it.connected)).collect()
        }
        let mut rig = Rig::started().await;
        let id = |id: &str| id.to_owned();
        rig.send(Command::AddSound { id: id("headset") });
        rig.send(Command::AddSound { id: id("speakers") });
        rig.send(Command::MoveSound {
            id: id("speakers"),
            by: -1,
        });
        rig.room.things().sounds = vec!["speakers"];
        let state = rig.change(Command::Refresh).await;
        assert_eq!(
            shown(&state.sound.priority),
            [("speakers", Some(true)), ("headset", Some(false))]
        );
        let state = rig.change(Command::RemoveSound { id: id("headset") }).await;
        assert_eq!(shown(&state.sound.choices), [("headset", Some(false))]);
    });
}

#[test]
fn a_sound_device_with_several_ids_is_one_in_the_lists() {
    test(async {
        fn shown(list: &[crate::protocol::SoundDevice]) -> Vec<(&str, Option<bool>)> {
            list.iter().map(|it| (&*it.name, it.connected)).collect()
        }
        let mut rig = Rig::new().await;
        rig.edit(|settings| {
            let list = |ids: &[&str]| ids.iter().map(|id| device(id)).collect();
            settings.audio.priority = list(&["tv#1", "monitor#1", "tv#2", "onboard"]);
            settings.audio.known = list(&[
                "tv#1",
                "tv#2",
                "tv#3",
                "monitor#1",
                "monitor#2",
                "old#1",
                "old#2",
            ]);
        });
        rig.room.things().sounds = vec!["onboard", "monitor#2", "dock"];
        let state = rig.start().await;
        let (tv, monitor) = (("The tv", Some(false)), ("The monitor", Some(true)));
        let onboard = ("The onboard", Some(true));
        assert_eq!(shown(&state.sound.priority), [tv, monitor, onboard]);
        let more = [("The dock", Some(true)), ("The old", Some(false))];
        assert_eq!(shown(&state.sound.choices), more);

        let id = |state: &State, index: usize| state.sound.priority[index].id.clone();
        let down = Command::MoveSound {
            id: id(&state, 0),
            by: 1,
        };
        let state = rig.change(down).await;
        assert_eq!(shown(&state.sound.priority), [monitor, tv, onboard]);
        let state = rig.change(Command::RemoveSound { id: id(&state, 1) }).await;
        assert_eq!(shown(&state.sound.priority), [monitor, onboard]);
        assert_eq!(shown(&state.sound.choices), [more[0], tv, more[1]]);
        let add = Command::AddSound {
            id: state.sound.choices[1].id.clone(),
        };
        let state = rig.change(add).await;
        assert_eq!(shown(&state.sound.priority), [monitor, onboard, tv]);
        assert_eq!(shown(&state.sound.choices), more);

        // Two that are there at once are two.
        rig.room.things().sounds = vec!["monitor#1", "monitor#2"];
        let state = rig.change(Command::Refresh).await;
        let onboard = ("The onboard", Some(false));
        assert_eq!(shown(&state.sound.priority), [monitor, onboard, tv]);
        assert_eq!(state.sound.choices[0].id, "monitor#2");
        assert_eq!(shown(&state.sound.choices), [monitor, more[1]]);
    });
}

#[test]
fn exported_settings_come_back_with_the_screen_and_the_tests_open() {
    test(async {
        let mut rig = Rig::started().await;
        rig.play().await;
        rig.change(Command::PinCurrent).await;
        rig.change(Command::ToggleAutomatic).await;
        rig.edit(|settings| settings.audio.pending_restore_device_id = Some("headset".to_owned()));
        let folder = tempfile::tempdir().expect("a folder");
        let path = |name: &str| folder.path().join(name).display().to_string();
        let file = path("export.json");
        let state = rig
            .change(Command::ExportSettings { path: file.clone() })
            .await;
        assert_eq!(
            notice(&state),
            (
                true,
                "Settings saved. The Home Assistant token is not in the file."
            )
        );
        assert!(!fs::read_to_string(&file).expect("the file").contains(TOKEN));

        let address = rig.address();
        rig.edit(|settings| settings.audio.known = vec![device("headset")]);
        rig.change(Command::SetConnection {
            url: "http://127.0.0.1:9".to_owned(),
            allow_untrusted: true,
        })
        .await;
        for wanted in [false, true] {
            let state = rig
                .change(Command::PreviewImport { path: file.clone() })
                .await;
            assert!(state.import.is_some());
            assert_eq!(state.tv.url, "http://127.0.0.1:9");
            let end = if wanted {
                Command::ApplyImport
            } else {
                Command::CancelImport
            };
            let state = rig.change(end).await;
            assert_eq!(state.import, None);
            assert_eq!(state.tv.url == address, wanted);
        }
        let state = rig.after(Duration::from_secs(1)).await;
        assert_eq!(
            notice(&state),
            (
                true,
                "Settings imported. Choose the play screen and run the TV tests again."
            )
        );
        assert!(!state.automatic);
        assert_eq!(state.screen.selected, None);
        assert_eq!(open(&state), [Step::Screen, Step::Power, Step::Input]);
        // It is not a setting.
        assert_eq!(rig.saved().audio.way_back(), Some(device("headset")));
        let id = TV_SCREEN.to_owned();
        let state = rig.change(Command::SetScreen { id }).await;
        assert_eq!(state.screen.pins, pins(3840, 2160, 120, Some(true)));

        let file = path("nothing.json");
        let state = rig.change(Command::PreviewImport { path: file }).await;
        assert!(!notice(&state).0);
        let file = path("diagnostics.zip");
        rig.send(Command::ExportDiagnostics { path: file.clone() });
        let state = rig
            .until(|state| notice(state).0 && notice(state).1.starts_with("Diag"))
            .await;
        assert_eq!(notice(&state).1, "Diagnostics saved. Tokens are left out.");
        assert!(fs::metadata(&file).expect("the file").len() > 0);
    });
}

#[test]
fn one_failed_check_of_home_assistant_is_no_trouble_yet() {
    test(async {
        let mut rig = Rig::started().await;
        let state = rig.after(Duration::from_secs(1)).await;
        assert_eq!(status(&state, "Home Assistant").text, "Connected");
        assert_eq!(status(&state, "TV remote").text, "Off");
        rig.room.things().home_assistant_works = false;
        let state = rig.after(Duration::from_secs(60)).await;
        assert_eq!(status(&state, "Home Assistant").text, "Unreachable");
        assert_eq!(state.health, None);
        let state = rig.after(Duration::from_secs(60)).await;
        assert_eq!(
            state.health.as_deref(),
            Some("Home Assistant is unreachable")
        );
        rig.room.things().home_assistant_works = true;
        assert_eq!(rig.after(Duration::from_secs(60)).await.health, None);
    });
}

#[test]
fn settings_that_cannot_be_read_are_not_taken_for_none() {
    test(async {
        let mut rig = Rig::new().await;
        rig.edit(|settings| settings.general.monitor_steam_automatically = true);
        let file = rig.home_assistant.data().settings();
        let before = fs::read(&file).expect("the file");
        // As a backup or a virus scanner may. It could still be replaced.
        let held = fs::File::options()
            .read(true)
            .share_mode(FILE_SHARE_DELETE)
            .open(&file)
            .expect("held");
        let state = rig.start().await;
        let unreadable = "The settings could not be read. SteamStation keeps trying.";
        assert_eq!(notice(&state), (false, unreadable));
        assert!(!state.automatic);
        // Nothing is made up in their place.
        let state = rig.change(Command::SetNotifications { on: false }).await;
        assert!(!notice(&state).0);
        let state = rig.change(Command::SetHdmi { number: 2 }).await;
        assert!(!notice(&state).0);
        let told = state.notice;
        drop(held);
        assert_eq!(fs::read(&file).expect("the file"), before);

        let state = rig.after(Duration::from_secs(61)).await;
        assert_eq!((state.automatic, &state.notice), (true, &told));
        assert_eq!(open(&state), []);
        // What is shown is also what happens.
        rig.pc.show_big_picture(true);
        assert_eq!(rig.switched().await.mode, Mode::Play);

        // A switch reads them by itself.
        let mut rig = Rig::new().await;
        let file = rig.home_assistant.data().settings();
        let held = fs::File::options()
            .read(true)
            .share_mode(FILE_SHARE_DELETE)
            .open(&file)
            .expect("held");
        rig.start().await;
        drop(held);
        rig.play().await;
    });
}
