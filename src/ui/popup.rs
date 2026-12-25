//! The tray popup's view: the two modes, automatic switching, the status of
//! the station, then Settings and Exit.

use super::{
    Action,
    components::{self, Below},
    settings::Page,
    theme::Look,
};
use crate::{
    protocol::{Command, Mode, State},
    station::{Station, mode_name},
};
use cpui::{IconName, Response, Style, Ui};

/// What a frame of the popup produced.
#[derive(Clone, Debug, Default)]
pub struct PopupOutput {
    pub action: Option<Action>,
    /// The height the content needs, from the last layout, in logical pixels.
    pub content_height: f32,
}

/// Draws the popup filling its window. With `focus_first`, the first mode
/// takes the keyboard focus, which clears it.
pub fn show(
    ui: &mut Ui<'_>,
    look: &Look,
    station: &Station,
    focus_first: &mut bool,
) -> PopupOutput {
    let mut output = PopupOutput::default();
    ui.column().fill().children(|ui| {
        let (body, body_size) = ui.scroll().w_fill().h_fill().children(|ui| {
            ui.column()
                .w_fill()
                .p(look.space.m)
                .gap(look.space.s)
                .children_with_response(|ui| {
                    components::trouble(ui, look, station);
                    match &station.state {
                        Some(state) => body(ui, look, state, focus_first),
                        None => {
                            if station.down.is_none() {
                                starting(ui, look);
                            }
                            None
                        }
                    }
                })
        });
        let (footer, footer_size) = footer(ui, look);
        output.action = body.or(footer);
        output.content_height = body_size.rect().h + footer_size.rect().h;
    });
    output
}

/// Shown until the engine first reports its state.
pub fn starting(ui: &mut Ui<'_>, look: &Look) {
    ui.row()
        .w_fill()
        .p(look.space.m)
        .gap(look.space.s)
        .children(|ui| {
            ui.spinner().size(look.sizes.icon);
            ui.text("Starting…");
        });
}

fn body(ui: &mut Ui<'_>, look: &Look, state: &State, focus_first: &mut bool) -> Option<Action> {
    let mut action = None;
    let style = components::card(look, &ui.theme())
        .p(look.space.xs)
        .gap(look.space.lines);
    ui.container(style).children(|ui| {
        for (mode, icon, command) in [
            (Mode::Desktop, IconName::Monitor, Command::EnterDesktop),
            (Mode::Play, IconName::Play, Command::EnterPlay),
        ] {
            let response = mode_row(ui, look, state, mode, icon);
            if std::mem::take(focus_first) {
                ui.focus(&response);
            }
            if response.clicked() || response.changed() {
                action = Some(Action::Send(command));
            }
        }
        if state.switching_to.is_some() {
            ui.row()
                .w_fill()
                .px(look.space.m)
                .py(look.space.s)
                .gap(look.space.s)
                .children(|ui| {
                    ui.spinner().size(look.sizes.icon);
                    components::caption(ui, look, &state.message);
                });
        }
    });
    let ready = state.is_set_up();
    components::card_of(ui, look, |ui| {
        let below = Below::Caption(if ready {
            "Play mode follows Steam Big Picture."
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
                action = Some(Action::Send(Command::SetAutomatic { on }));
            }
        });
        if !ready {
            components::divider(ui, look);
            let missing = state.setup.iter().filter(|step| !step.done).count();
            let left = if missing == 1 {
                "1 step left".to_owned()
            } else {
                format!("{missing} steps left")
            };
            components::row(ui, look, "Setup", Below::Warning(&left), |ui| {
                if ui.button("Continue").primary().clicked() {
                    action = Some(Action::OpenSettings(Page::Overview));
                }
            });
        }
    });
    let style = components::card(look, &ui.theme())
        .p(look.space.m)
        .gap(look.space.s);
    ui.container(style)
        .children(|ui| components::status_lines(ui, look, &state.status));
    action
}

/// One mode. The current one has the subtle fill, an accent marker, and
/// semibold text, as a selected item does in Windows 11. The other can always
/// be chosen, also to turn back while switching.
fn mode_row(ui: &mut Ui<'_>, look: &Look, state: &State, mode: Mode, icon: IconName) -> Response {
    let accent = look.palette(&ui.theme()).accent;
    let current = state.mode == mode && state.switching_to.is_none();
    let stack = ui.stack().w_fill().items_center();
    let stack = if current {
        stack.font_semibold()
    } else {
        stack
    };
    stack.children(|ui| {
        // The item's own selection state only adds the fill; the stack draws
        // the marker over it.
        let mut selected = current;
        let response = ui
            .sidebar_item(&mut selected, true, mode_name(mode))
            .icon(icon)
            .disabled(state.switching_to == Some(mode))
            .response();
        if current {
            let (width, height) = look.sizes.marker;
            let marker = Style::row()
                .w(width)
                .h(height)
                .rounded(width / 2.0)
                .bg(accent);
            ui.container(marker).children(|_| {});
        }
        response
    })
}

fn footer(ui: &mut Ui<'_>, look: &Look) -> (Option<Action>, Response) {
    let background = look.palette(&ui.theme()).footer;
    ui.column()
        .w_fill()
        .bg(background)
        .children_with_response(|ui| {
            components::divider(ui, look);
            ui.row()
                .w_fill()
                .p(look.space.s)
                .gap(look.space.s)
                .children(|ui| {
                    let mut action = None;
                    if ui
                        .button("Settings")
                        .icon(IconName::Settings)
                        .ghost()
                        .clicked()
                    {
                        action = Some(Action::OpenSettings(Page::Overview));
                    }
                    ui.spacer();
                    if ui.button("Exit").icon(IconName::Power).ghost().clicked() {
                        action = Some(Action::Exit);
                    }
                    action
                })
        })
}
