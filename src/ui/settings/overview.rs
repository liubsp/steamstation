//! What is left to set up, the mode, and how the station is.

use super::{Action, Context, Page};
use crate::{
    protocol::{Command, Mode, Step},
    station::mode_name,
    ui::components::{self, Below},
};
use cpui::Ui;

pub fn show(ui: &mut Ui<'_>, context: &mut Context<'_>, page: &mut Page) {
    let (look, state) = (context.look, context.state);
    let ready = state.is_set_up();
    if !ready {
        components::section_heading(ui, look, "Finish setting up");
        components::card_of(ui, look, |ui| {
            for (index, step) in state.setup.iter().enumerate() {
                if index > 0 {
                    components::divider(ui, look);
                }
                let (title, caption) = describe(step.step);
                let below = if step.done {
                    Below::Good("Done")
                } else {
                    Below::Caption(caption)
                };
                ui.key(index, |ui| {
                    components::row(ui, look, title, below, |ui| {
                        if !step.done
                            && ui
                                .button("Open")
                                .outline()
                                .aria_label(format_args!("Open: {title}"))
                                .clicked()
                        {
                            *page = Page::of(step.step);
                        }
                    });
                });
            }
        });
    }

    components::section_heading(ui, look, "Mode");
    components::card_of(ui, look, |ui| {
        let title = match state.switching_to {
            Some(mode) => format!("Switching to {}", mode_name(mode)),
            None => mode_name(state.mode).to_owned(),
        };
        components::row(ui, look, &title, Below::Caption(&state.message), |ui| {
            if state.switching_to.is_some() {
                ui.spinner().size(look.sizes.icon_large);
            }
            let play = state.switching_to.unwrap_or(state.mode) == Mode::Play;
            // Both stay available: a mode can be repeated to put it right.
            let desktop = ui
                .button("Desktop")
                .disabled(state.switching_to == Some(Mode::Desktop));
            if if play {
                desktop.primary()
            } else {
                desktop.outline()
            }
            .clicked()
            {
                context.send(Command::EnterDesktop);
            }
            let enter = ui
                .button("Play mode")
                .disabled(state.switching_to == Some(Mode::Play));
            if if play {
                enter.outline()
            } else {
                enter.primary()
            }
            .clicked()
            {
                context.send(Command::EnterPlay);
            }
        });
        components::divider(ui, look);
        let below = Below::Caption(if ready {
            "Enter Play mode when Steam opens Big Picture, and return to the desktop when it closes."
        } else if state.automatic {
            "On, but the setup is not finished."
        } else {
            "Available once SteamStation is set up."
        });
        components::row(ui, look, "Automatic switching", below, |ui| {
            if let Some(on) = components::switch(
                ui,
                look,
                "Automatic switching",
                state.automatic,
                ready || state.automatic,
            ) {
                context
                    .actions
                    .push(Action::Send(Command::SetAutomatic { on }));
            }
        });
    });

    components::section_heading(ui, look, "Status");
    let style = components::card(look, &ui.theme())
        .p(look.space.l)
        .gap(look.space.m);
    ui.container(style)
        .children(|ui| components::status_lines(ui, look, &state.status));
}

fn describe(step: Step) -> (&'static str, &'static str) {
    match step {
        Step::Screen => ("Choose the play screen", "The display games are played on."),
        Step::Connection => (
            "Connect to Home Assistant",
            "It controls the TV. You need its address and an access token.",
        ),
        Step::Remote => (
            "Choose the TV remote",
            "The TV in Home Assistant that shows this PC.",
        ),
        Step::Power => (
            "Test turning the TV on and off",
            "Shows that SteamStation can rely on it.",
        ),
        Step::Input => (
            "Test selecting the HDMI input",
            "Shows that the TV switches to this PC.",
        ),
    }
}
