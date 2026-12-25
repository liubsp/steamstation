//! How the last switch in each direction went, kept over a restart.

use super::{
    redact::redact,
    storage::{self, DataFolder},
};
use crate::protocol::Mode;
use jiff::Timestamp;
use serde::{Deserialize, Serialize};
use std::{io, path::PathBuf};
use windows::core::GUID;

/// The switch in flight and the last finished one per direction, so that a
/// failed Play mode stays visible after a later return to the desktop.
#[derive(Clone, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct Journal {
    /// Also a switch that never finished, because the PC or the app stopped.
    pub in_flight: Option<Entry>,
    #[serde(rename = "target")]
    play: Option<Entry>,
    desktop: Option<Entry>,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Entry {
    operation_id: String,
    #[serde(rename = "intent", with = "Intent")]
    pub mode: Mode,
    pub stage: Stage,
    pub updated_at: Timestamp,
    completed: bool,
    pub redacted_detail: Option<String>,
    /// The sentence shown for a failure.
    pub failure_summary: Option<String>,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub enum Stage {
    Starting,
    Completed,
    Failed,
}

/// How the file names the modes.
#[derive(Serialize, Deserialize)]
#[serde(remote = "Mode")]
enum Intent {
    Desktop,
    #[serde(rename = "Target")]
    Play,
}

impl Journal {
    /// The last finished switch to `mode`.
    #[must_use]
    pub fn last(&self, mode: Mode) -> Option<&Entry> {
        match mode {
            Mode::Play => self.play.as_ref(),
            Mode::Desktop => self.desktop.as_ref(),
        }
    }
}

pub struct JournalStore {
    file: PathBuf,
}

impl JournalStore {
    #[must_use]
    pub fn new(folder: &DataFolder) -> Self {
        Self {
            file: folder.journal(),
        }
    }

    pub fn load(&self) -> io::Result<Journal> {
        match storage::read(&self.file)? {
            Some(json) => Ok(serde_json::from_slice(&json)?),
            None => Ok(Journal::default()),
        }
    }

    /// Notes that a switch starts. Pass the entry to [`Self::finish`], or drop
    /// it when a newer switch takes over.
    pub fn begin(&self, mode: Mode) -> io::Result<Entry> {
        let entry = Entry {
            operation_id: format!("{:?}", GUID::new()?).to_lowercase(),
            mode,
            stage: Stage::Starting,
            updated_at: Timestamp::now(),
            completed: false,
            redacted_detail: None,
            failure_summary: None,
        };
        let mut journal = self.load_or_new()?;
        journal.in_flight = Some(entry.clone());
        self.save(&journal)?;
        Ok(entry)
    }

    /// Notes how a switch ended: `detail` for diagnostics, and for a failure
    /// the sentence shown for it.
    pub fn finish(&self, started: Entry, detail: &str, failure: Option<&str>) -> io::Result<()> {
        let mut journal = self.load_or_new()?;
        journal
            .in_flight
            .take_if(|running| running.operation_id == started.operation_id);
        let last = match started.mode {
            Mode::Play => &mut journal.play,
            Mode::Desktop => &mut journal.desktop,
        };
        *last = Some(Entry {
            stage: if failure.is_none() {
                Stage::Completed
            } else {
                Stage::Failed
            },
            updated_at: Timestamp::now(),
            completed: true,
            redacted_detail: Some(redact(detail)),
            failure_summary: failure.map(str::to_owned),
            ..started
        });
        self.save(&journal)
    }

    /// A journal that can't be understood is no reason not to switch.
    fn load_or_new(&self) -> io::Result<Journal> {
        self.load().or_else(|error| match error.kind() {
            io::ErrorKind::InvalidData | io::ErrorKind::UnexpectedEof => Ok(Journal::default()),
            _ => Err(error),
        })
    }

    fn save(&self, journal: &Journal) -> io::Result<()> {
        storage::replace(&self.file, &serde_json::to_vec_pretty(journal)?)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::fs;
    use tempfile::TempDir;

    fn store() -> (TempDir, DataFolder, JournalStore) {
        let folder = tempfile::tempdir().expect("a folder");
        let data = DataFolder::new(folder.path());
        let store = JournalStore::new(&data);
        (folder, data, store)
    }

    #[test]
    fn a_failed_play_mode_stays_after_a_later_return_to_the_desktop() {
        let (_folder, data, store) = store();
        let play = store.begin(Mode::Play).expect("noted");
        store
            .finish(play, "Bearer abc123 refused", Some("Play mode failed."))
            .expect("noted");
        let desktop = store.begin(Mode::Desktop).expect("noted");
        let journal = store.load().expect("readable");
        assert_eq!(journal.in_flight.as_ref(), Some(&desktop));
        assert_eq!(journal.last(Mode::Desktop), None);
        store.finish(desktop, "Done.", None).expect("noted");

        let journal = store.load().expect("readable");
        assert_eq!(journal.in_flight, None);
        let play = journal.last(Mode::Play).expect("an entry");
        assert_eq!(play.stage, Stage::Failed);
        assert_eq!(play.failure_summary.as_deref(), Some("Play mode failed."));
        assert_eq!(
            play.redacted_detail.as_deref(),
            Some("Bearer [REDACTED] refused")
        );
        let desktop = journal.last(Mode::Desktop).expect("an entry");
        assert_eq!(desktop.stage, Stage::Completed);
        assert_eq!(desktop.failure_summary, None);
        let file = fs::read_to_string(data.journal()).expect("the file");
        assert!(!file.contains("abc123"));
    }

    #[test]
    fn a_switch_that_ends_late_leaves_the_newer_one_in_flight() {
        let (_folder, _data, store) = store();
        let play = store.begin(Mode::Play).expect("noted");
        let desktop = store.begin(Mode::Desktop).expect("noted");
        store
            .finish(play, "Given up.", Some("Failed."))
            .expect("noted");
        let journal = store.load().expect("readable");
        assert_eq!(journal.in_flight, Some(desktop));
    }

    #[test]
    fn the_journal_of_2_0_0_is_read() {
        let (_folder, data, store) = store();
        let released = include_bytes!("../../../tests/fixtures/2.0.0-transitions.json");
        storage::replace(&data.journal(), released).expect("written");
        let journal = store.load().expect("readable");
        let play = journal.last(Mode::Play).expect("an entry");
        let desktop = journal.last(Mode::Desktop).expect("an entry");
        let running = journal.in_flight.as_ref().expect("an entry");
        assert_eq!(
            (play.stage, desktop.stage),
            (Stage::Failed, Stage::Completed)
        );
        assert_eq!(running.mode, Mode::Play);
        assert!(play.updated_at < desktop.updated_at && desktop.updated_at < running.updated_at);
    }

    #[test]
    fn an_unreadable_journal_does_not_keep_the_next_switch_from_being_noted() {
        for contents in ["", "{", r#"{"target":{"stage":"Unheard"}}"#] {
            let (_folder, data, store) = store();
            storage::replace(&data.journal(), contents.as_bytes()).expect("written");
            store.load().expect_err("unreadable");
            let play = store.begin(Mode::Play).expect("noted");
            assert_eq!(store.load().expect("readable").in_flight, Some(play));
        }
    }
}
