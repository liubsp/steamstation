//! What the user can do in the popup and in Settings, and what the engine is
//! asked to do for it.

use cpui::{App, Key, Ui};
use cpui_test::{Harness, Role, Setup};
use steamstation::{
    protocol::{Command, Mode, Pins, State, Step},
    station::Station,
    ui::{
        Action, popup,
        settings::{Page, Settings},
        theme::{Accent, Look},
    },
};

struct Views {
    station: Station,
    settings: Option<Settings>,
    actions: Vec<Action>,
}

impl App for Views {
    fn ui(&mut self, ui: &mut Ui<'_>) {
        let look = Look::windows_11(Accent::WINDOWS_DEFAULT);
        match &mut self.settings {
            Some(settings) => self
                .actions
                .extend(settings.ui(ui, &look, &self.station, false)),
            None => self
                .actions
                .extend(popup::show(ui, &look, &self.station, &mut false).action),
        }
    }
}

/// The station of the shared fixture, which is set up and on the desktop,
/// after `change`.
fn station(change: impl FnOnce(&mut State)) -> Station {
    let mut state =
        serde_json::from_str(include_str!("../../../tests/fixtures/engine/state.json")).unwrap();
    change(&mut state);
    Station {
        state: Some(state),
        down: None,
    }
}

fn harness(station: Station, settings: Option<Settings>) -> Harness<Views> {
    let views = Views {
        station,
        settings,
        actions: Vec::new(),
    };
    // Tall enough to need no scrolling.
    let mut harness = Harness::with(Setup::new().size(880, 1400), views);
    harness.settle();
    harness
}

fn popup(change: impl FnOnce(&mut State)) -> Harness<Views> {
    harness(station(change), None)
}

fn settings(page: Page, change: impl FnOnce(&mut State)) -> Harness<Views> {
    let station = station(change);
    let settings = Settings::new(page, &station);
    harness(station, Some(settings))
}

fn taken(harness: &mut Harness<Views>) -> Vec<Action> {
    harness.settle();
    std::mem::take(&mut harness.app.actions)
}

fn sent(harness: &mut Harness<Views>) -> Vec<Command> {
    let sent = taken(harness).into_iter().map(|action| match action {
        Action::Send(command) => command,
        other => panic!("{other:?} is not for the engine"),
    });
    sent.collect()
}

fn choose(harness: &mut Harness<Views>, select: &str, option: &str) {
    harness.click(Role::ComboBox, select);
    harness.settle();
    harness.click(Role::ListBoxOption, option);
}

fn undo(state: &mut State, step: Step) {
    state
        .setup
        .iter_mut()
        .find(|known| known.step == step)
        .unwrap()
        .done = false;
}

#[test]
fn a_mode_can_be_turned_back_while_it_is_being_entered() {
    let mut popup = popup(|_| {});
    popup.click(Role::Link, "Play mode");
    assert_eq!(sent(&mut popup), [Command::EnterPlay]);
    popup.app.station = station(|state| state.switching_to = Some(Mode::Play));
    popup.frame();
    popup.click(Role::Link, "Play mode");
    popup.click(Role::Link, "Desktop");
    popup.frame();
    assert_eq!(popup.app.actions, [Action::Send(Command::EnterDesktop)]);
}

#[test]
fn automatic_switching_waits_for_the_setup() {
    let mut ready = popup(|_| {});
    ready.click(Role::Switch, "Automatic switching");
    assert_eq!(sent(&mut ready), [Command::SetAutomatic { on: false }]);

    let mut left_on = popup(|state| undo(state, Step::Power));
    left_on.click(Role::Switch, "Automatic switching");
    assert_eq!(sent(&mut left_on), [Command::SetAutomatic { on: false }]);

    let mut open = popup(|state| {
        undo(state, Step::Power);
        state.automatic = false;
    });
    open.click(Role::Switch, "Automatic switching");
    assert_eq!(taken(&mut open), []);
    open.click(Role::Button, "Continue");
    assert_eq!(taken(&mut open), [Action::OpenSettings(Page::Overview)]);

    let mut overview = settings(Page::Overview, |state| undo(state, Step::Power));
    overview.click(Role::Button, "Open: Test turning the TV on and off");
    assert_eq!(overview.app.settings.as_ref().unwrap().page, Page::Tv);
}

#[test]
fn a_resolution_without_the_chosen_rate_leaves_the_rate_open() {
    let mut screen = settings(Page::Screen, |state| state.screen.pins.rate = Some(144));
    choose(&mut screen, "Resolution", "2560 × 1440");
    let pins = Pins {
        width: Some(2560),
        height: Some(1440),
        rate: None,
        hdr: Some(true),
    };
    assert_eq!(sent(&mut screen), [Command::SetPins { pins }]);

    let mut screen = settings(Page::Screen, |_| {});
    choose(&mut screen, "Resolution", "2560 × 1440");
    let pins = Pins {
        rate: Some(120),
        ..pins
    };
    assert_eq!(sent(&mut screen), [Command::SetPins { pins }]);
}

#[test]
fn sound_devices_are_ordered_added_and_removed() {
    let mut sound = settings(Page::Sound, |_| {});
    sound.click(Role::Button, "Move up: Living Room TV (HDMI)");
    sound.click(Role::Button, "Remove: Wireless Headset");
    sound.click(Role::Button, "Add Desk Speakers");
    sound.click(Role::Button, "Forget: Bedroom Soundbar");
    // The first is as far up as it goes.
    sound.click(Role::Button, "Move up: AV Receiver (HDMI)");
    let id = |id: &str| id.to_owned();
    let expected = [
        Command::MoveSound {
            id: id("sound-tv"),
            by: -1,
        },
        Command::RemoveSound {
            id: id("sound-headset"),
        },
        Command::AddSound {
            id: id("sound-desk"),
        },
        Command::ForgetSound {
            id: id("sound-old"),
        },
    ];
    assert_eq!(sent(&mut sound), expected);
}

fn connection(url: &str) -> Command {
    Command::SetConnection {
        url: url.to_owned(),
        allow_untrusted: false,
    }
}

#[test]
fn an_address_is_sent_once_it_is_complete() {
    let mut tv = settings(Page::Tv, |state| state.tv.url.clear());
    tv.click(Role::TextInput, "Address");
    tv.type_text("http://ha:8123 ");
    assert_eq!(sent(&mut tv), []);
    tv.key(Key::Tab);
    assert_eq!(sent(&mut tv), [connection("http://ha:8123")]);
}

#[test]
fn closing_sends_an_address_still_being_typed() {
    let mut tv = settings(Page::Tv, |state| state.tv.url.clear());
    tv.click(Role::TextInput, "Address");
    tv.type_text("http://ha:8123");
    let mut open = tv.app.settings.take().unwrap();
    assert!(open.may_close());
    assert_eq!(
        open.close(&tv.app.station),
        Some(connection("http://ha:8123"))
    );

    let untouched = settings(Page::Tv, |_| {}).app;
    assert_eq!(untouched.settings.unwrap().close(&untouched.station), None);
}

#[test]
fn a_typed_token_is_stored_or_knowingly_discarded() {
    let mut tv = settings(Page::Tv, |state| state.tv.token_stored = false);
    tv.click(Role::PasswordInput, "Access token");
    tv.type_text("example-token");
    assert!(!tv.app.settings.as_mut().unwrap().may_close());
    tv.settle();
    tv.click(Role::Button, "Keep editing");
    assert_eq!(taken(&mut tv), []);
    tv.click(Role::Button, "Store");
    let token = "example-token".to_owned();
    assert_eq!(sent(&mut tv), [Command::SetToken { token }]);
    assert!(tv.app.settings.as_mut().unwrap().may_close());

    let mut tv = settings(Page::Tv, |_| {});
    tv.click(Role::Button, "Replace");
    tv.settle();
    tv.click(Role::PasswordInput, "Access token");
    tv.type_text("example-token");
    assert!(!tv.app.settings.as_mut().unwrap().may_close());
    tv.settle();
    tv.click(Role::Button, "Discard");
    assert_eq!(taken(&mut tv), [Action::CloseSettings]);
    assert!(tv.app.settings.as_mut().unwrap().may_close());
}

#[test]
fn an_import_replaces_the_settings_only_when_confirmed() {
    let waiting = || {
        settings(Page::General, |state| {
            state.import = Some("2 displays".into())
        })
    };
    let mut confirmed = waiting();
    confirmed.click(Role::Button, "Import");
    assert_eq!(sent(&mut confirmed), [Command::ApplyImport]);
    let mut cancelled = waiting();
    cancelled.key(Key::Escape);
    assert_eq!(sent(&mut cancelled), [Command::CancelImport]);
}
