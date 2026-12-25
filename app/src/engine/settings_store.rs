//! The settings file, and the copies the user exports and imports.
//!
//! Nothing here awaits, so on the engine's one thread no edit can come between
//! the reading and the writing of another.

use super::{
    settings::Settings,
    storage::{self, DataFolder},
};
use jiff::Timestamp;
use std::{cell::Cell, fs, io, path::Path, path::PathBuf};

/// What an import does, to be confirmed first.
pub const IMPORT_SUMMARY: &str = "Everything SteamStation saves is replaced, except the Home Assistant token. Afterwards, choose the play screen and run the TV tests again.";

pub struct SettingsStore {
    file: PathBuf,
    recovery: Cell<Option<String>>,
}

impl SettingsStore {
    #[must_use]
    pub fn new(folder: &DataFolder) -> Self {
        Self {
            file: folder.settings(),
            recovery: Cell::default(),
        }
    }

    /// Reads the settings. A file that can't be used is moved aside, and
    /// [`Self::take_recovery_message`] tells of it.
    pub fn load(&self) -> io::Result<Settings> {
        let Some(json) = storage::read(&self.file)? else {
            return Ok(Settings::default());
        };
        let error = match Settings::from_json(&json) {
            Ok(settings) => return Ok(settings),
            Err(error) => error,
        };
        let backup = format!(
            "settings.json.corrupt-{}",
            Timestamp::now().strftime("%Y%m%d%H%M%S")
        );
        fs::rename(&self.file, self.file.with_file_name(&backup))?;
        let moved = format!("Invalid settings were moved to {backup}.");
        self.recovery
            .set(Some(if error.kind() == io::ErrorKind::Unsupported {
                format!("{error} {moved}")
            } else {
                moved
            }));
        Ok(Settings::default())
    }

    /// What happened to a settings file that could not be used, once.
    #[must_use]
    pub fn take_recovery_message(&self) -> Option<String> {
        self.recovery.take()
    }

    /// Changes the settings as they are on disk now, and returns them. Writes
    /// nothing when `edit` changed nothing or left them invalid.
    pub fn update(&self, edit: impl FnOnce(&mut Settings)) -> io::Result<Settings> {
        let current = self.load()?;
        let mut updated = current.clone();
        edit(&mut updated);
        if updated.control.base_url != current.control.base_url {
            updated.control.check_address()?;
        }
        if updated != current {
            storage::replace(&self.file, &updated.to_json()?)?;
        }
        Ok(updated)
    }

    /// The contents of a file to export.
    pub fn export(&self) -> io::Result<Vec<u8>> {
        self.load()?.to_json()
    }
}

/// Reads exported settings as they would be used here: this PC's play screen
/// and the TV have to be confirmed again.
pub fn read_export(path: &Path) -> io::Result<Settings> {
    let mut settings = Settings::from_json(&fs::read(path)?)?;
    settings.control.check_address()?;
    settings.general.monitor_steam_automatically = false;
    settings.displays.calibration_required = true;
    settings.control.connection_verified = false;
    settings.control.power_verified = false;
    settings.input.selection_verified = false;
    settings.audio.pending_restore_device_id = None;
    Ok(settings)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::engine::{settings::DisplayQuality, sound_devices::AudioDevice};
    use serde_json::{Value, json};
    use std::time::UNIX_EPOCH;
    use tempfile::TempDir;

    /// Written by version 2.0.0.
    const RELEASED: &str = include_str!("../../../tests/fixtures/2.0.0-settings.json");

    struct Saved {
        folder: TempDir,
        file: PathBuf,
        store: SettingsStore,
    }

    impl Saved {
        fn new(contents: &str) -> Self {
            let folder = tempfile::tempdir().expect("a folder");
            let data = DataFolder::new(folder.path());
            fs::write(data.settings(), contents).expect("the file");
            Self {
                file: data.settings(),
                store: SettingsStore::new(&data),
                folder,
            }
        }

        fn json(&self) -> Value {
            serde_json::from_slice(&fs::read(&self.file).expect("the file")).expect("valid JSON")
        }

        fn names(&self) -> Vec<String> {
            fs::read_dir(self.folder.path())
                .expect("the folder")
                .map(|entry| entry.expect("an entry").file_name().into_string().unwrap())
                .collect()
        }
    }

    fn released() -> Value {
        serde_json::from_str(RELEASED).expect("valid JSON")
    }

    fn device(id: &str, name: &str) -> AudioDevice {
        AudioDevice {
            id: id.to_owned(),
            name: name.to_owned(),
        }
    }

    #[test]
    fn settings_of_2_0_0_are_read_and_change_only_where_edited() {
        let mut expected = released();
        // What a hand or a later version may have added.
        for section in [
            "general", "displays", "control", "input", "audio", "timings",
        ] {
            expected[section]["added"] = json!({ "to": section });
        }
        expected["added"] = json!([1, null, "two"]);
        expected["input"]["sourceName"] = json!("HDMI 2");
        let saved = Saved::new(&expected.to_string());

        let settings = saved.store.load().expect("readable");
        assert_eq!(saved.store.take_recovery_message(), None);
        assert_eq!(
            settings.displays.target_display_id.as_deref(),
            Some(r"\\?\display#invented-tv")
        );
        assert_eq!(settings.displays.pinned_refresh_rate, Some(120));
        assert_eq!(settings.displays.known_modes.len(), 2);
        assert_eq!(settings.audio.priority[1].name, "Kopfhörer & Desk");
        assert_eq!(settings.input.tcl_hdmi_number, 3);
        assert!(!settings.general.show_notifications);

        saved
            .store
            .update(|settings| settings.general.start_minimized_to_tray = false)
            .expect("saved");
        expected["general"]["startMinimizedToTray"] = json!(false);
        assert_eq!(saved.json(), expected);
        assert_eq!(saved.names(), ["settings.json"]);
    }

    #[test]
    fn without_a_file_there_are_defaults_and_a_first_edit_makes_one() {
        let folder = tempfile::tempdir().expect("a folder");
        let store = SettingsStore::new(&DataFolder::new(folder.path().join("new")));
        let settings = store.load().expect("defaults");
        assert!(settings.displays.calibration_required);
        store
            .update(|settings| settings.control.base_url = "http://ha.invalid:8123".to_owned())
            .expect("saved");
        assert_eq!(
            store.load().expect("readable").control.base_url,
            "http://ha.invalid:8123"
        );
        assert_eq!(store.take_recovery_message(), None);
    }

    #[test]
    fn a_file_that_cannot_be_used_is_kept_aside() {
        let mut wrong_timing = released();
        wrong_timing["timings"]["readyTimeoutSeconds"] = json!(0);
        let mut wrong_type = released();
        wrong_type["displays"]["pinnedWidth"] = json!("wide");
        for contents in [
            "{broken",
            "[]",
            "{}",
            r#"{"schemaVersion":"7"}"#,
            &wrong_timing.to_string(),
            &wrong_type.to_string(),
        ] {
            let saved = Saved::new(contents);
            assert_eq!(saved.store.load().expect("defaults"), Settings::default());
            let names = saved.names();
            let [backup] = names.as_slice() else {
                panic!("{names:?} for {contents}");
            };
            assert!(backup.starts_with("settings.json.corrupt-"), "{backup}");
            assert_eq!(
                fs::read_to_string(saved.folder.path().join(backup)).expect("the backup"),
                contents
            );
            assert_eq!(
                saved.store.take_recovery_message(),
                Some(format!("Invalid settings were moved to {backup}."))
            );
            assert_eq!(saved.store.take_recovery_message(), None);
        }
    }

    #[test]
    fn settings_of_another_version_are_refused_with_the_reason() {
        for (version, reason) in [
            (
                6,
                "Settings were created by an older SteamStation version. ",
            ),
            (8, "Settings were created by a newer SteamStation version. "),
        ] {
            let mut contents = released();
            contents["schemaVersion"] = json!(version);
            let saved = Saved::new(&contents.to_string());
            saved.store.load().expect("defaults");
            let message = saved.store.take_recovery_message().expect("a message");
            assert!(message.starts_with(reason), "{message}");
            assert!(message.contains(&saved.names()[0]), "{message}");
        }
    }

    #[test]
    fn a_file_2_0_0_takes_is_never_moved_aside() {
        let addresses = [
            "http://192.168.1.300",
            "http://1.2.3.4.5:8123",
            "https://ha.123",
            "http://[fe80::1%25eth0]:8123",
        ];
        for address in addresses {
            let mut contents = released();
            contents["control"]["baseUrl"] = json!(address);
            let saved = Saved::new(&contents.to_string());
            let settings = saved.store.load().expect("readable");
            assert_eq!(saved.store.take_recovery_message(), None, "{address}");
            assert_eq!(settings.control.address(), None);

            saved
                .store
                .update(|settings| settings.general.show_notifications = true)
                .expect("another setting can be changed");
            contents["general"]["showNotifications"] = json!(true);
            assert_eq!(saved.json(), contents);
        }

        let mut loose = released();
        loose["displays"]["pinnedWidth"] = json!("3840");
        loose["displays"]["knownModes"] = json!(null);
        loose["control"]["baseUrl"] = json!(null);
        loose["input"]["tclMenuKeyDelaySeconds"] = json!("0.25");
        loose["audio"] =
            json!({ "priority": null, "known": [{ "id": "a" }, { "id": "b", "name": null }] });
        loose["timings"]["steamExitConfirmations"] = json!("4");
        let saved = Saved::new(&loose.to_string());
        let settings = saved.store.load().expect("readable");
        assert_eq!(saved.store.take_recovery_message(), None);
        assert_eq!(settings.displays.pinned_width, Some(3840));
        assert_eq!(settings.input.tcl_menu_key_delay_seconds, 0.25);
        assert_eq!(settings.audio.known, [device("a", ""), device("b", "")]);
        loose["audio"] = json!(null);
        let saved = Saved::new(&loose.to_string());
        saved.store.load().expect("readable");
        assert_eq!(saved.store.take_recovery_message(), None);
    }

    #[test]
    fn only_addresses_2_0_0_takes_are_saved() {
        for address in [
            "",
            "http://homeassistant.local:8123",
            "https://home_assistant/below/?x=1",
            "HTTP://192.168.1.10:8123/",
            "http://[fe80::1]:8123",
            "http://ha",
        ] {
            let saved = Saved::new(RELEASED);
            saved
                .store
                .update(|it| it.control.base_url = address.to_owned())
                .expect(address);
        }
        for address in [
            "homeassistant.local",
            "https://user:password@ha.invalid",
            "http:/homeassistant.local:8123",
            "http:homeassistant.local:8123",
            "http:///ha.local",
            "http://ha..local",
            "http://192.168.1,10:8123",
            "http://ha.local;8123",
            "http://ha*.local",
            r"http://ha.local\api",
            "http://ha.local:99999",
            "http://192.168.1.300",
            "http://[1:2]",
            "ftp://ha.local",
        ] {
            let saved = Saved::new(RELEASED);
            let error = saved
                .store
                .update(|it| it.control.base_url = address.to_owned())
                .expect_err(address);
            assert_eq!(
                error.to_string(),
                "The Home Assistant address must start with http:// or https://."
            );
            assert_eq!(saved.json(), released());

            let mut export = released();
            export["control"]["baseUrl"] = json!(address);
            let export = Saved::new(&export.to_string());
            read_export(&export.file).expect_err(address);
        }
    }

    #[test]
    fn what_only_2_0_0_reads_is_imported_only_if_it_can() {
        for (section, name, value) in [
            ("timings", "steamMonitorPollMilliseconds", json!(5)),
            ("timings", "steamExitConfirmations", json!(21)),
            ("timings", "steamStartupTimeoutSeconds", json!(0)),
            ("timings", "hdmiNegotiationSeconds", json!(601)),
            ("timings", "targetSettleSeconds", json!(null)),
            ("input", "sourceName", json!(2)),
            ("control", "providerId", json!(false)),
            ("displays", "desktopDisplayId", json!([])),
        ] {
            let mut contents = released();
            contents[section][name] = value;
            let saved = Saved::new(&contents.to_string());
            read_export(&saved.file).expect_err(name);
        }
    }

    #[test]
    fn invalid_edits_are_refused_and_leave_the_file() {
        type Edit = fn(&mut Settings);
        let edits: [(Edit, &str); 4] = [
            (
                |it| it.displays.pinned_width = None,
                "Pinned display resolution must include both width and height.",
            ),
            (
                |it| it.displays.pinned_refresh_rate = Some(10),
                "Pinned refresh rate is invalid.",
            ),
            (
                |it| it.input.tcl_menu_key_delay_seconds = f64::NAN,
                "TCL key delay must be between 0 and 10 seconds.",
            ),
            (
                |it| it.timings.power_off_retry_seconds = 0,
                "Timeout and retry timings must be greater than zero.",
            ),
        ];
        for (edit, message) in edits {
            let saved = Saved::new(RELEASED);
            let error = saved.store.update(edit).expect_err("refused");
            assert_eq!(error.to_string(), message);
            assert_eq!(saved.json(), released());
        }
    }

    #[test]
    fn what_was_seen_is_remembered_and_nothing_new_writes_nothing() {
        let saved = Saved::new(RELEASED);
        let tv = "{0.0.0.00000000}.{INVENTED-TV}";
        let mode = DisplayQuality {
            width: 2560,
            height: 1440,
            refresh_rate: 144,
            hdr: false,
        };
        let observe = |settings: &mut Settings| {
            settings
                .audio
                .observe(&[device(tv, "TV"), device("new", "New")]);
            settings.displays.observe(&[mode], false);
        };
        let settings = saved.store.update(observe).expect("saved");
        let known: Vec<&str> = settings
            .audio
            .known
            .iter()
            .map(|it| it.name.as_str())
            .collect();
        assert_eq!(known, ["TV", "Kopfhörer & Desk", "New"]);
        assert_eq!(settings.audio.priority.len(), 2);
        assert_eq!(settings.displays.known_modes, [mode]);
        assert!(!settings.displays.known_hdr_supported);

        // A write would replace the file and with it this time.
        fs::File::options()
            .write(true)
            .open(&saved.file)
            .and_then(|file| file.set_modified(UNIX_EPOCH))
            .expect("a time");
        saved
            .store
            .update(|settings| {
                observe(settings);
                // A screen that could not be read says nothing.
                settings.displays.observe(&[], true);
            })
            .expect("unchanged");
        let written = fs::metadata(&saved.file).and_then(|it| it.modified());
        assert_eq!(written.expect("a time"), UNIX_EPOCH);
        assert_eq!(saved.store.load().expect("readable"), settings);
    }

    #[test]
    fn an_export_comes_back_except_for_what_this_pc_has_to_confirm() {
        let saved = Saved::new(RELEASED);
        let settings = saved
            .store
            .update(|settings| {
                settings.general.monitor_steam_automatically = true;
                settings.control.connection_verified = true;
                settings.control.power_verified = true;
                settings.input.selection_verified = true;
                settings.audio.pending_restore_device_id = Some("before".to_owned());
            })
            .expect("saved");
        let export = saved.folder.path().join("export.json");
        fs::write(&export, saved.store.export().expect("exported")).expect("the file");

        let imported = read_export(&export).expect("readable");
        assert!(!imported.general.monitor_steam_automatically);
        assert!(imported.displays.calibration_required);
        assert!(!imported.control.connection_verified);
        assert!(!imported.control.power_verified);
        assert!(!imported.input.selection_verified);
        assert_eq!(imported.audio.pending_restore_device_id, None);
        assert_eq!(imported.audio.priority, settings.audio.priority);
        assert_eq!(
            imported.displays.target_display_id,
            settings.displays.target_display_id
        );
        assert_eq!(imported.input.tcl_hdmi_number, 3);
    }

    #[test]
    fn only_settings_of_this_version_can_be_imported() {
        let mut older = released();
        older["schemaVersion"] = json!(6);
        for (contents, message) in [
            ("[]", "The selected snapshot must contain a JSON object."),
            (
                r#"{"HaUrl":"http://ha.invalid"}"#,
                "Settings schema version is invalid.",
            ),
            (
                &older.to_string(),
                "Settings were created by an older SteamStation version.",
            ),
        ] {
            let saved = Saved::new(contents);
            let error = read_export(&saved.file).expect_err("refused");
            assert_eq!(error.to_string(), message);
            assert_eq!(saved.names(), ["settings.json"]);
        }
        let marked = Saved::new(&format!("\u{feff}{RELEASED}"));
        read_export(&marked.file).expect("saved by an editor");
    }
}
