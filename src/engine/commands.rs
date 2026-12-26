//! Carries out what the app asks for, above all changes of the settings.

use super::{
    blocking, diagnostics,
    displays::Displays,
    home_assistant::HomeAssistant,
    settings::{self, TCL_GOOGLE_TV},
    settings_store,
    sound_devices::{self, AudioDevice, same_id},
    station::{Done, Pc, Station},
};
use crate::protocol::{Check, CheckState, Command, Mode, Pins};
use std::{
    fs,
    path::{Path, PathBuf},
    rc::Rc,
};

impl<P: Pc> Station<P> {
    /// Does at once what needs no waiting, and starts the rest.
    pub fn dispatch(self: &Rc<Self>, name: &str, command: Command) -> Done {
        let station = Rc::clone(self);
        match command {
            Command::Refresh => {
                self.start(name, async move {
                    station.refresh_all().await;
                    Ok(())
                });
            }
            Command::SettingsOpened => {
                self.check_connection_if_configured();
                self.start(name, async move {
                    station.refresh_all().await;
                    Ok(())
                });
            }
            Command::EnterPlay => self.switch_by_hand(Mode::Play),
            Command::EnterDesktop => self.switch_by_hand(Mode::Desktop),
            Command::ToggleAutomatic => {
                let on = self.look(|view| view.settings.general.monitor_steam_automatically);
                self.ask_for_automatic(!on)?;
            }
            Command::SetAutomatic { on } => self.ask_for_automatic(on)?,
            Command::SetNotifications { on } => {
                self.edit(|settings| settings.general.show_notifications = on)?;
            }
            Command::SetStartMinimized { on } => {
                self.edit(|settings| settings.general.start_minimized_to_tray = on)?;
            }
            Command::SetScreen { id } => {
                self.edit(|settings| set_screen(&mut settings.displays, id))?;
                self.start(name, async move {
                    station.refresh().await;
                    Ok(())
                });
            }
            Command::SetPins { pins } => self.set_pins(pins)?,
            Command::PinCurrent => {
                let pins = self.look(|view| {
                    let screen = view.play_screen()?;
                    let picture = screen.current?;
                    Some(Pins {
                        width: Some(picture.width),
                        height: Some(picture.height),
                        rate: Some(picture.refresh_rate),
                        hdr: screen.hdr_supported.then_some(picture.hdr),
                    })
                });
                pins.map_or(Ok(()), |pins| self.set_pins(pins))?;
            }
            Command::EnableScreen => self.enable_screen(name),
            Command::AddSound { id } => self.add_sound(&id)?,
            Command::RemoveSound { id } => self.edit_sound(|list, connected| {
                sound_devices::remove(list, connected, &id);
            })?,
            Command::MoveSound { id, by } => self.edit_sound(|list, connected| {
                sound_devices::move_by(list, connected, &id, by);
            })?,
            Command::ForgetSound { id } => self.edit(|settings| {
                settings
                    .audio
                    .known
                    .retain(|device| !same_id(&device.id, &id));
            })?,
            Command::SetConnection {
                url,
                allow_untrusted,
            } => self.set_connection(url.trim(), allow_untrusted)?,
            Command::SetToken { token } => {
                self.edit(|settings| {
                    settings.control.connection_verified = false;
                    settings.control.power_verified = false;
                })?;
                self.tokens.store(token.trim())?;
                self.show(|view| {
                    view.token_stored = true;
                    view.notify(true, "Access token stored for this Windows account.");
                });
                self.connection_changed();
            }
            Command::RemoveToken => {
                self.tokens.remove()?;
                self.show(|view| view.token_stored = false);
                self.edit(|settings| settings.control.connection_verified = false)?;
                self.connection_changed();
            }
            Command::CheckConnection => self.check_connection(),
            Command::SetRemote { id } => self.set_remote(id)?,
            Command::SetHdmi { number } => self.set_hdmi(number)?,
            Command::TestPower => self.test_power(name),
            Command::TestInput => self.test_input(name),
            Command::ExportSettings { path } => {
                let settings = self.store.export()?;
                self.start(name, async move {
                    blocking::run(move || fs::write(path, settings)).await?;
                    station.show(|view| {
                        view.notify(
                            true,
                            "Settings saved. The Home Assistant token is not in the file.",
                        );
                    });
                    Ok(())
                });
            }
            Command::ExportDiagnostics { path } => {
                self.start(name, async move {
                    let (data, path) = (station.data.clone(), PathBuf::from(path));
                    blocking::run(move || diagnostics::export(&data, &path)).await?;
                    station
                        .show(|view| view.notify(true, "Diagnostics saved. Tokens are left out."));
                    Ok(())
                });
            }
            Command::PreviewImport { path } => {
                self.forget_import();
                let reading = self.start(name, async move {
                    let read = move || settings_store::read_export(Path::new(&path));
                    let import = blocking::run(read).await?;
                    station.show(|view| view.import = Some(import));
                    Ok(())
                });
                self.import_reading.replace(Some(reading));
            }
            Command::ApplyImport => self.apply_import(name)?,
            Command::CancelImport => self.forget_import(),
        }
        Ok(())
    }

    fn ask_for_automatic(&self, on: bool) -> Done {
        if on && !self.look(|view| view.is_ready()) {
            self.show(|view| {
                view.notify(
                    false,
                    "Finish the setup before turning on automatic switching.",
                );
            });
            return Ok(());
        }
        Ok(self.set_automatic(on)?)
    }

    pub fn set_automatic(&self, on: bool) -> std::io::Result<()> {
        self.edit(|settings| settings.general.monitor_steam_automatically = on)?;
        let state = if on { "enabled" } else { "disabled" };
        self.log
            .info("SteamAutomaticMonitoringPreferenceChanged", state);
        Ok(())
    }

    fn set_pins(&self, pins: Pins) -> Done {
        let supported = self.look(|view| {
            let size = pins.width.zip(pins.height);
            let current = view.settings.displays.pins();
            // One already pinned may stay, even if the screen no longer lists
            // it.
            (current.width, current.height, current.rate) == (pins.width, pins.height, pins.rate)
                || (size.is_none() && pins.rate.is_none())
                || view.pictures().1.iter().any(|mode| {
                    size.is_none_or(|size| size == (mode.width, mode.height))
                        && pins.rate.is_none_or(|rate| rate == mode.refresh_rate)
                })
        });
        if !supported {
            self.show(|view| {
                view.notify(
                    false,
                    "The play screen does not support that resolution and refresh rate together.",
                );
            });
            return Ok(());
        }
        self.edit(|settings| {
            let displays = &mut settings.displays;
            displays.pinned_width = pins.width;
            displays.pinned_height = pins.height;
            displays.pinned_refresh_rate = pins.rate;
            displays.pinned_hdr = pins.hdr;
        })?;
        Ok(())
    }

    fn enable_screen(self: &Rc<Self>, name: &str) {
        let screen = self.look(|view| {
            let screen = view.play_screen().filter(|screen| !screen.active);
            screen.map(|screen| screen.id.clone())
        });
        let Some(screen) = screen else {
            return;
        };
        if self.must_wait() {
            return;
        }
        let station = Rc::clone(self);
        self.start(name, async move {
            station.pc.displays().enable(&screen).await?;
            station.refresh().await;
            Ok(())
        });
    }

    fn add_sound(&self, id: &str) -> Done {
        let device = self.look(|view| {
            let find = |list: &[AudioDevice]| {
                let device = list.iter().find(|device| same_id(&device.id, id));
                device.cloned()
            };
            match find(view.sounds.as_deref().unwrap_or_default()) {
                Some(connected) => Some((connected, true)),
                None => find(&view.settings.audio.known).map(|known| (known, false)),
            }
        });
        let Some((device, connected)) = device else {
            return Ok(());
        };
        self.edit(|settings| {
            if connected {
                sound_devices::append(&mut settings.audio.known, device.clone());
            }
            sound_devices::append(&mut settings.audio.priority, device);
        })?;
        Ok(())
    }

    /// Changes the list for Play mode as it is shown, which depends on the
    /// connected devices.
    fn edit_sound(&self, change: impl FnOnce(&mut Vec<AudioDevice>, &[AudioDevice])) -> Done {
        let connected = self.look(|view| view.sounds.clone().unwrap_or_default());
        self.edit(|settings| change(&mut settings.audio.priority, &connected))?;
        Ok(())
    }

    fn set_connection(self: &Rc<Self>, url: &str, allow_untrusted: bool) -> Done {
        let unchanged = self.look(|view| {
            let control = &view.settings.control;
            control.base_url == url && control.allow_untrusted_certificate == allow_untrusted
        });
        if unchanged {
            return Ok(());
        }
        self.edit(|settings| {
            let control = &mut settings.control;
            url.clone_into(&mut control.base_url);
            control.allow_untrusted_certificate = allow_untrusted;
            control.connection_verified = false;
            control.power_verified = false;
        })?;
        self.connection_changed();
        Ok(())
    }

    fn connection_changed(self: &Rc<Self>) {
        if let Some(check) = self.connection_check.take() {
            check.abort();
        }
        self.show(|view| {
            view.connection = Check::idle();
            view.remotes.clear();
        });
        self.check_connection_if_configured();
    }

    /// Checks the connection, so that Settings shows what works now.
    fn check_connection_if_configured(self: &Rc<Self>) {
        let check = self.look(|view| {
            view.token_stored
                && !view.settings.control.base_url.is_empty()
                && !matches!(view.connection.state, CheckState::Ok | CheckState::Running)
        });
        if check {
            self.check_connection();
        }
    }

    /// Checks the connection and lists the remotes it offers. A check that
    /// still runs is given up.
    fn check_connection(self: &Rc<Self>) {
        self.show(|view| view.connection = Check::running("Connecting to Home Assistant…"));
        let control = self.settings().control;
        let station = Rc::clone(self);
        let check = self.start("CheckConnection", async move {
            let remotes = match HomeAssistant::new(&control, station.tokens.clone()) {
                Ok(home_assistant) => home_assistant.remotes().await,
                Err(error) => Err(error.to_string()),
            };
            let worked = remotes.is_ok();
            station.show(|view| {
                let (text, remotes) = match remotes {
                    Ok(remotes) => (found(remotes.len()), remotes),
                    Err(error) => (error, Vec::new()),
                };
                view.connection = Check::finished(worked, text);
                view.remotes = remotes;
            });
            if worked {
                let remotes = station.look(|view| view.remotes.clone());
                station.edit(|settings| {
                    settings.control.connection_verified = true;
                    let chosen = settings.input.remote_entity_id.as_ref();
                    let chosen = remotes.into_iter().find(|it| Some(&it.id) == chosen);
                    if let Some(chosen) = chosen {
                        settings.input.remote_entity_name = Some(chosen.name);
                    }
                })?;
            }
            Ok(())
        });
        if let Some(before) = self.connection_check.replace(Some(check)) {
            before.abort();
        }
    }

    fn set_remote(&self, id: String) -> Done {
        let (chosen, name) = self.look(|view| {
            let input = &view.settings.input;
            let chosen = input.provider_id == TCL_GOOGLE_TV
                && input.remote_entity_id.as_deref() == Some(&*id);
            let remote = view.remotes.iter().find(|remote| remote.id == id);
            (chosen, remote.map(|remote| remote.name.clone()))
        });
        if chosen {
            return Ok(());
        }
        self.edit(|settings| {
            let (control, input) = (&mut settings.control, &mut settings.input);
            control.power_entity_id = Some(id.clone());
            control.state_entity_id = Some(id.clone());
            control.power_verified = false;
            TCL_GOOGLE_TV.clone_into(&mut input.provider_id);
            input.remote_entity_id = Some(id);
            input.remote_entity_name = name;
            input.selection_verified = false;
        })?;
        self.forget_tests();
        Ok(())
    }

    fn set_hdmi(&self, number: u8) -> Done {
        let current = self.look(|view| view.settings.input.tcl_hdmi_number);
        if number == current || !(1..=4).contains(&number) {
            return Ok(());
        }
        self.edit(|settings| {
            settings.input.tcl_hdmi_number = number;
            settings.input.selection_verified = false;
        })?;
        self.forget_tests();
        Ok(())
    }

    /// Also one that is still being read.
    fn forget_import(&self) {
        if let Some(reading) = self.import_reading.take() {
            reading.abort();
        }
        self.show(|view| view.import = None);
    }

    fn apply_import(self: &Rc<Self>, name: &str) -> Done {
        let Some(import) = self.show(|view| view.import.take()) else {
            return Ok(());
        };
        self.edit(|settings| {
            // Where to go back to belongs to this PC and this Play mode.
            let way_back = settings.audio.way_back();
            *settings = import;
            settings.audio.observe(way_back.as_slice());
            settings.audio.pending_restore_device_id = way_back.map(|device| device.id);
        })?;
        self.forget_tests();
        self.connection_changed();
        let station = Rc::clone(self);
        self.start(name, async move {
            station.refresh().await;
            station.show(|view| {
                view.notify(
                    true,
                    "Settings imported. Choose the play screen and run the TV tests again.",
                );
            });
            Ok(())
        });
        Ok(())
    }
}

fn found(remotes: usize) -> String {
    match remotes {
        0 => "Connected, but Home Assistant has no compatible TV remote.".to_owned(),
        1 => "Connected. 1 TV remote found.".to_owned(),
        count => format!("Connected. {count} TV remotes found."),
    }
}

/// What was pinned and seen belongs to the screen it came from.
fn set_screen(displays: &mut settings::Displays, id: String) {
    let same = displays
        .target_display_id
        .as_deref()
        .is_some_and(|current| same_id(current, &id));
    if !same {
        *displays = settings::Displays::default();
        displays.target_display_id = Some(id);
    }
    displays.calibration_required = false;
}
