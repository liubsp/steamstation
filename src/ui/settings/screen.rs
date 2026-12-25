//! The play screen and the picture Play mode insists on.

use super::{Action, Context};
use crate::{
    protocol::{Command, Pins, Screen, Source},
    ui::components::{self, Below},
};
use cpui::Ui;

pub fn show(ui: &mut Ui<'_>, context: &mut Context<'_>) {
    let look = context.look;
    let screen = &context.state.screen;
    components::section_heading(ui, look, "Display");
    components::card_of(ui, look, |ui| {
        let below = match (&screen.selected, screen.connected, screen.active) {
            (None, ..) => Below::Caption("Choose the display games are played on."),
            (_, false, _) => {
                Below::Warning("Not connected. SteamStation waits for it when it enters Play mode.")
            }
            (_, _, false) => Below::Caption("Connected, and turned off while you use the desktop."),
            (_, _, true) => Below::Good("Connected and turned on."),
        };
        components::row(ui, look, "Play on", below, |ui| {
            let mut options: Vec<(Option<&str>, &str)> = screen
                .choices
                .iter()
                .map(|choice| (Some(choice.id.as_str()), choice.name.as_str()))
                .collect();
            if screen.selected.is_none() {
                options.insert(0, (None, "Choose a display"));
            }
            let mut selected = screen.selected.as_deref();
            let changed = ui
                .select(&mut selected, &options)
                .aria_label("Play on")
                .w(look.sizes.text_field)
                .changed();
            if let (true, Some(id)) = (changed, selected) {
                context
                    .actions
                    .push(Action::Send(Command::SetScreen { id: id.to_owned() }));
            }
        });
        if screen.connected && !screen.active {
            components::divider(ui, look);
            let below = Below::Caption(
                "Shows its current resolutions here. Windows adds it to your desktop.",
            );
            components::row(ui, look, "Turn the display on", below, |ui| {
                if ui.button("Turn on").outline().clicked() {
                    context.send(Command::EnableScreen);
                }
            });
        }
    });
    if screen.selected.is_some() {
        picture(ui, context, screen);
    }
}

fn picture(ui: &mut Ui<'_>, context: &mut Context<'_>, screen: &Screen) {
    let look = context.look;
    let pins = screen.pins;
    let width = look.sizes.text_field;
    components::section_heading(ui, look, "Picture in Play mode");
    if screen.source == Source::None {
        components::caption(
            ui,
            look,
            "The resolutions of this display show here once it has been turned on.",
        );
    }
    let mut wanted = pins;
    components::card_of(ui, look, |ui| {
        let size = |pins: Pins| pins.width.zip(pins.height);
        let mut sizes = vec![(None, "Leave as it is".to_owned())];
        let name = |(width, height): (u32, u32)| format!("{width} × {height}");
        sizes.extend(screen.resolutions.iter().map(|known| {
            let size = (known.width, known.height);
            (Some(size), name(size))
        }));
        // What is set stays visible when the display no longer offers it.
        if let Some(set) =
            size(pins).filter(|set| !sizes.iter().any(|(size, _)| *size == Some(*set)))
        {
            sizes.push((Some(set), name(set)));
        }
        components::row(ui, look, "Resolution", Below::Nothing, |ui| {
            let mut chosen = size(pins);
            if ui
                .select(&mut chosen, &sizes)
                .aria_label("Resolution")
                .w(width)
                .changed()
            {
                (wanted.width, wanted.height) = chosen.unzip();
                // A rate the new resolution lacks would be refused.
                wanted.rate = pins
                    .rate
                    .filter(|rate| rates(screen, chosen).contains(rate));
            }
        });
        components::divider(ui, look);
        let mut options = vec![(None, "Leave as it is".to_owned())];
        let mut offered = rates(screen, size(pins));
        if let Some(rate) = pins.rate.filter(|rate| !offered.contains(rate)) {
            offered.push(rate);
        }
        options.extend(
            offered
                .into_iter()
                .map(|rate| (Some(rate), format!("{rate} Hz"))),
        );
        components::row(ui, look, "Refresh rate", Below::Nothing, |ui| {
            ui.select(&mut wanted.rate, &options)
                .aria_label("Refresh rate")
                .w(width);
        });
        components::divider(ui, look);
        let offered = screen.hdr_supported || pins.hdr.is_some();
        let below = match offered {
            false if screen.source != Source::None => {
                Below::Caption("This display does not offer HDR.")
            }
            _ => Below::Nothing,
        };
        components::row(ui, look, "HDR", below, |ui| {
            let options = [
                (None, "Leave as it is"),
                (Some(true), "On"),
                (Some(false), "Off"),
            ];
            ui.select(&mut wanted.hdr, &options)
                .aria_label("HDR")
                .w(width)
                .disabled(!offered);
        });
        if let Some(now) = screen.current {
            components::divider(ui, look);
            let hdr = if now.hdr { ", HDR" } else { "" };
            let below = format!("{} × {} at {} Hz{hdr}", now.width, now.height, now.rate);
            components::row(
                ui,
                look,
                "Now on this display",
                Below::Caption(&below),
                |ui| {
                    if ui.button("Use these").outline().clicked() {
                        context.send(Command::PinCurrent);
                    }
                },
            );
        }
    });
    if wanted != pins {
        context.send(Command::SetPins { pins: wanted });
    }
}

/// The refresh rates of a resolution, or of all of them, fastest first.
fn rates(screen: &Screen, size: Option<(u32, u32)>) -> Vec<u32> {
    let mut rates: Vec<u32> = screen
        .resolutions
        .iter()
        .filter(|known| size.is_none_or(|size| size == (known.width, known.height)))
        .flat_map(|known| known.rates.iter().copied())
        .collect();
    rates.sort_unstable_by(|a, b| b.cmp(a));
    rates.dedup();
    rates
}
