//! The sound devices Play mode chooses from, in order.

use super::Context;
use crate::{
    protocol::{Command, SoundDevice},
    ui::components::{self, Below},
};
use cpui::{IconName, Ui};

pub fn show(ui: &mut Ui<'_>, context: &mut Context<'_>) {
    let look = context.look;
    let sound = &context.state.sound;
    if let Some(error) = &sound.error {
        components::error_bar(ui, look, "The sound devices couldn't be read", error);
    }
    components::section_heading(ui, look, "In Play mode");
    components::caption(
        ui,
        look,
        "Sound goes to the first of these that is connected, and back to where it was on the desktop.",
    );
    if sound.priority.is_empty() {
        components::card_of(ui, look, |ui| {
            let below = Below::Caption(
                "Play mode leaves the sound where it is. Add a device to change that.",
            );
            components::row(ui, look, "No devices chosen", below, |_| {});
        });
    } else {
        let last = sound.priority.len() - 1;
        components::card_of(ui, look, |ui| {
            for (index, device) in sound.priority.iter().enumerate() {
                if index > 0 {
                    components::divider(ui, look);
                }
                ui.key(&device.id, |ui| {
                    let title = format!("{}. {}", index + 1, device.name);
                    components::row(ui, look, &title, connection(device), |ui| {
                        let id = &device.id;
                        if tool(ui, IconName::ArrowUp, "Move up", device, index > 0) {
                            context.send(Command::MoveSound {
                                id: id.clone(),
                                by: -1,
                            });
                        }
                        if tool(ui, IconName::ArrowDown, "Move down", device, index < last) {
                            context.send(Command::MoveSound {
                                id: id.clone(),
                                by: 1,
                            });
                        }
                        if tool(ui, IconName::Close, "Remove", device, true) {
                            context.send(Command::RemoveSound { id: id.clone() });
                        }
                    });
                });
            }
        });
    }
    if sound.choices.is_empty() {
        return;
    }
    components::section_heading(ui, look, "More devices");
    components::card_of(ui, look, |ui| {
        for (index, device) in sound.choices.iter().enumerate() {
            if index > 0 {
                components::divider(ui, look);
            }
            ui.key(&device.id, |ui| {
                components::row(ui, look, &device.name, connection(device), |ui| {
                    // A connected device would only be listed again.
                    if device.connected == Some(false)
                        && tool(ui, IconName::Trash, "Forget", device, true)
                    {
                        context.send(Command::ForgetSound {
                            id: device.id.clone(),
                        });
                    }
                    let add = ui.button("Add").icon(IconName::Plus).outline();
                    if add
                        .aria_label(format_args!("Add {}", device.name))
                        .clicked()
                    {
                        context.send(Command::AddSound {
                            id: device.id.clone(),
                        });
                    }
                });
            });
        }
    });
}

fn connection(device: &SoundDevice) -> Below<'static> {
    match device.connected {
        Some(true) => Below::Good("Connected"),
        Some(false) => Below::Caption("Not connected"),
        None => Below::Nothing,
    }
}

fn tool(ui: &mut Ui<'_>, icon: IconName, name: &str, device: &SoundDevice, enabled: bool) -> bool {
    ui.button(name)
        .icon(icon)
        .icon_only()
        .ghost()
        .tooltip(name)
        .aria_label(format_args!("{name}: {}", device.name))
        .disabled(!enabled)
        .clicked()
}
