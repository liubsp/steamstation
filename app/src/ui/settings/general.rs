//! Starting with Windows, notifications, and the files the user can save.

use super::{Action, Context};
use crate::{
    protocol::Command,
    ui::components::{self, Below},
    windows::shell::{self, STARTUP_APPS},
};
use cpui::{FileDialog, FileDialogOutcome, Ui};

const IMPORT: &str = "import";
const EXPORT: &str = "export";
const DIAGNOSTICS: &str = "diagnostics";

pub fn show(ui: &mut Ui<'_>, context: &mut Context<'_>, startup: bool, asked_import: &mut bool) {
    let (look, state) = (context.look, context.state);
    components::section_heading(ui, look, "Startup");
    components::card_of(ui, look, |ui| {
        let title = "Start with Windows";
        components::row(
            ui,
            look,
            title,
            Below::Caption("Automatic switching works only while SteamStation runs."),
            |ui| {
                if ui
                    .button("Startup apps")
                    .ghost()
                    .tooltip("Open the Windows settings")
                    .clicked()
                {
                    context
                        .actions
                        .push(Action::OpenWindowsSettings(STARTUP_APPS));
                }
                if let Some(on) = components::switch(ui, look, title, startup, true) {
                    context.actions.push(Action::SetStartup(on));
                }
            },
        );
        components::divider(ui, look);
        let title = "Stay in the tray at sign-in";
        components::row(
            ui,
            look,
            title,
            Below::Caption("Otherwise this window opens each time."),
            |ui| {
                if let Some(on) = components::switch(ui, look, title, state.start_minimized, true) {
                    context.send(Command::SetStartMinimized { on });
                }
            },
        );
    });

    components::section_heading(ui, look, "Notifications");
    components::card_of(ui, look, |ui| {
        let title = "Notify about problems";
        components::row(
            ui,
            look,
            title,
            Below::Caption("When a switch fails or the TV can't be controlled."),
            |ui| {
                if let Some(on) = components::switch(ui, look, title, state.notifications, true) {
                    context.send(Command::SetNotifications { on });
                }
            },
        );
    });

    components::section_heading(ui, look, "Files");
    components::card_of(ui, look, |ui| {
        let below = Below::Caption("The access token is not in the file.");
        components::row(ui, look, "Settings", below, |ui| {
            if ui.button("Import…").outline().clicked() {
                ui.show_file_dialog(
                    IMPORT,
                    FileDialog::open_file().filter("SteamStation settings", &["json"]),
                );
            }
            if ui.button("Export…").outline().clicked() {
                let name = format!("SteamStation-Settings-{}.json", shell::timestamp());
                ui.show_file_dialog(
                    EXPORT,
                    FileDialog::save_file()
                        .file_name(name)
                        .filter("SteamStation settings", &["json"]),
                );
            }
        });
        components::divider(ui, look);
        let below =
            Below::Caption("The logs and settings, without tokens, to look into a problem.");
        components::row(ui, look, "Diagnostics", below, |ui| {
            if ui
                .button("Save…")
                .outline()
                .aria_label("Save diagnostics")
                .clicked()
            {
                let name = format!("SteamStation-Diagnostics-{}.zip", shell::timestamp());
                ui.show_file_dialog(
                    DIAGNOSTICS,
                    FileDialog::save_file()
                        .file_name(name)
                        .filter("ZIP archive", &["zip"]),
                );
            }
        });
    });
    components::caption(
        ui,
        look,
        concat!("SteamStation ", env!("CARGO_PKG_VERSION")),
    );

    for (key, command) in [
        (
            IMPORT,
            (|path| Command::PreviewImport { path }) as fn(String) -> Command,
        ),
        (EXPORT, |path| Command::ExportSettings { path }),
        (DIAGNOSTICS, |path| Command::ExportDiagnostics { path }),
    ] {
        match ui.file_dialog_outcome(key) {
            Some(FileDialogOutcome::Chosen([path])) => {
                context.send(command(path.to_string_lossy().into_owned()))
            }
            Some(FileDialogOutcome::Unavailable) => {
                ui.toast("Windows couldn't show the file dialog.").danger();
            }
            _ => {}
        }
    }
    confirm_import(ui, context, asked_import);
}

/// Asks once before an import replaces the settings, while the engine holds
/// one. `asked` remembers that it was asked.
fn confirm_import(ui: &mut Ui<'_>, context: &mut Context<'_>, asked: &mut bool) {
    const CONFIRM: &str = "confirm import";
    let Some(summary) = &context.state.import else {
        *asked = false;
        return;
    };
    if !std::mem::replace(asked, true) {
        ui.open_dialog(CONFIRM);
    }
    let confirmed = ui
        .alert_dialog(CONFIRM, "Replace the settings?")
        .description(summary)
        .confirm("Import")
        .confirmed();
    if confirmed {
        context.send(Command::ApplyImport);
    } else if ui.dialog_dismissed(CONFIRM) {
        context.send(Command::CancelImport);
    }
}
