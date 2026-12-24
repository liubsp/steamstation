//! Home Assistant, the TV remote it offers, and the tests of both.

use super::{Action, Context};
use crate::{
    protocol::{Check, CheckState, Command, State, Step},
    ui::components::{self, Below},
};
use cpui::{IconName, Ui};

const REMOVE_TOKEN: &str = "remove token";

/// What is typed but not sent.
#[derive(Debug, Default)]
pub struct Drafts {
    url: String,
    /// The address `url` was last taken from.
    url_from: Option<String>,
    token: String,
    /// A new token is entered over the stored one.
    replacing: bool,
}

impl Drafts {
    #[must_use]
    pub fn has_token(&self) -> bool {
        !self.token.trim().is_empty()
    }

    pub fn discard_token(&mut self) {
        self.token.clear();
        self.replacing = false;
    }

    /// The command for an address that was typed and not sent.
    #[must_use]
    pub fn connection_change(&self, state: &State) -> Option<Command> {
        let changed = self.url_from.is_some() && self.url.trim() != state.tv.url;
        changed.then(|| self.connection(state.tv.allow_untrusted))
    }

    fn connection(&self, allow_untrusted: bool) -> Command {
        Command::SetConnection {
            url: self.url.trim().to_owned(),
            allow_untrusted,
        }
    }

    /// Follows an address that changed in the engine, as after an import.
    fn follow(&mut self, url: &str) {
        if self.url_from.as_deref() != Some(url) {
            url.clone_into(&mut self.url);
            self.url_from = Some(url.to_owned());
        }
    }
}

pub fn show(ui: &mut Ui<'_>, context: &mut Context<'_>, drafts: &mut Drafts) {
    let (look, tv) = (context.look, &context.state.tv);
    drafts.follow(&tv.url);
    components::section_heading(ui, look, "Home Assistant");
    components::card_of(ui, look, |ui| {
        let below = Below::Caption("Such as http://homeassistant.local:8123");
        components::row(ui, look, "Address", below, |ui| {
            let theme = components::for_controls(look, &ui.theme());
            let response = ui.with_theme(theme, |ui| {
                ui.text_input(&mut drafts.url)
                    .aria_label("Address")
                    .w(look.sizes.text_field)
                    .response()
            });
            if (response.lost_focus() || response.submitted())
                && let Some(command) = drafts.connection_change(context.state)
            {
                context.send(command);
            }
        });
        components::divider(ui, look);
        token_row(ui, context, drafts);
        components::divider(ui, look);
        let below =
            Below::Caption("Only for your own Home Assistant with a certificate it signed itself.");
        components::row(ui, look, "Accept an untrusted certificate", below, |ui| {
            let name = "Accept an untrusted certificate";
            if let Some(on) = components::switch(ui, look, name, tv.allow_untrusted, true) {
                context.send(drafts.connection(on));
            }
        });
        components::divider(ui, look);
        let below = Below::check(
            &tv.connection,
            Below::Caption("Not checked since SteamStation started."),
        );
        components::row(ui, look, "Connection", below, |ui| {
            let running = tv.connection.state == CheckState::Running;
            let possible = tv.token_stored && !tv.url.is_empty();
            if ui
                .button("Check")
                .outline()
                .loading(running)
                .disabled(!possible)
                .clicked()
            {
                context.send(Command::CheckConnection);
            }
        });
    });
    remote(ui, context);
}

fn token_row(ui: &mut Ui<'_>, context: &mut Context<'_>, drafts: &mut Drafts) {
    let look = context.look;
    let stored = context.state.tv.token_stored;
    let entering = !stored || drafts.replacing;
    let below = if entering {
        Below::Caption(
            "Create one in Home Assistant: your profile, Security, Long-lived access tokens.",
        )
    } else {
        Below::Good("Stored, encrypted for this Windows account.")
    };
    components::row(ui, look, "Access token", below, |ui| {
        if !entering {
            drafts.replacing = ui.button("Replace").outline().clicked();
            if ui.button("Remove").ghost().clicked() {
                ui.open_dialog(REMOVE_TOKEN);
            }
            return;
        }
        let theme = components::for_controls(look, &ui.theme());
        let submitted = ui.with_theme(theme, |ui| {
            ui.text_input(&mut drafts.token)
                .aria_label("Access token")
                .placeholder("Paste the token")
                .password()
                .revealable()
                .w(look.sizes.text_field)
                .submitted()
        });
        // Kept in the field while it can't be stored.
        let ready = drafts.has_token() && context.running;
        let store = ui.button("Store").primary().disabled(!ready).clicked();
        if (store || submitted) && ready {
            context.send(Command::SetToken {
                token: drafts.token.trim().to_owned(),
            });
            drafts.discard_token();
        }
        if stored && ui.button("Cancel").ghost().clicked() {
            drafts.discard_token();
        }
    });
    let remove = ui
        .alert_dialog(REMOVE_TOKEN, "Remove the access token?")
        .description("SteamStation can't control the TV until you store a new one.")
        .confirm("Remove")
        .danger()
        .confirmed();
    if remove {
        context.send(Command::RemoveToken);
    }
}

fn remote(ui: &mut Ui<'_>, context: &mut Context<'_>) {
    let (look, state) = (context.look, context.state);
    let tv = &state.tv;
    components::section_heading(ui, look, "TV");
    components::card_of(ui, look, |ui| {
        let below = if tv.remotes.is_empty() {
            Below::Caption("The remotes show here once Home Assistant is connected.")
        } else {
            Below::Caption("The remote of the TV this PC is connected to.")
        };
        components::row(ui, look, "Remote", below, |ui| {
            let mut options: Vec<(Option<&str>, &str)> = tv
                .remotes
                .iter()
                .map(|remote| (Some(remote.id.as_str()), remote.name.as_str()))
                .collect();
            if tv.remote.is_none() {
                options.insert(0, (None, "Choose a remote"));
            }
            let mut selected = tv.remote.as_deref();
            let select = ui
                .select(&mut selected, &options)
                .aria_label("Remote")
                .w(look.sizes.text_field);
            if let (true, Some(id)) = (select.disabled(tv.remotes.is_empty()).changed(), selected) {
                context
                    .actions
                    .push(Action::Send(Command::SetRemote { id: id.to_owned() }));
            }
        });
        components::divider(ui, look);
        let below = Below::Caption("The TV's HDMI port this PC is plugged into.");
        components::row(ui, look, "HDMI port", below, |ui| {
            let mut number = tv.hdmi;
            let changed = ui
                .segmented(&mut number)
                .aria_label("HDMI port")
                .children(|ui| {
                    for port in 1..=4 {
                        ui.item(port, format_args!("HDMI {port}"));
                    }
                });
            if changed {
                context.send(Command::SetHdmi { number });
            }
        });
        components::divider(ui, look);
        let caption = "Turns the TV on and off again. This takes about a minute.";
        test_row(
            ui,
            context,
            "Power",
            &tv.power,
            Step::Power,
            caption,
            Command::TestPower,
        );
        components::divider(ui, look);
        let caption = "Turn the TV on first, then see whether it switches to this PC.";
        test_row(
            ui,
            context,
            "HDMI selection",
            &tv.input,
            Step::Input,
            caption,
            Command::TestInput,
        );
    });
}

fn test_row(
    ui: &mut Ui<'_>,
    context: &mut Context<'_>,
    title: &str,
    check: &Check,
    step: Step,
    caption: &str,
    command: Command,
) {
    let (look, state) = (context.look, context.state);
    let idle = if state.is_done(step) {
        Below::Good("Works.")
    } else {
        Below::Caption(caption)
    };
    components::row(ui, look, title, Below::check(check, idle), |ui| {
        let testing = [&state.tv.power, &state.tv.input]
            .iter()
            .any(|check| check.state == CheckState::Running);
        let possible = state.is_done(Step::Connection) && state.is_done(Step::Remote);
        let button = ui
            .button("Test")
            .icon(IconName::Play)
            .outline()
            .aria_label(format_args!("Test: {title}"))
            .loading(check.state == CheckState::Running)
            .disabled(!possible || testing || state.switching_to.is_some());
        if button.clicked() {
            context.send(command);
        }
    });
}
