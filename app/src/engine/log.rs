//! The log for diagnostics: one JSON object per line, in a few files that
//! replace each other.

use super::{redact::redact, storage::DataFolder};
use jiff::Timestamp;
use serde::Serialize;
use std::{
    fmt::Display,
    fs::{self, OpenOptions},
    io::{self, Write},
    path::PathBuf,
    sync::{Mutex, PoisonError},
    time::{Duration, SystemTime},
};

const MAX_BYTES: u64 = 1_048_576;
const MAX_FILES: usize = 5;
const MAX_AGE: Duration = Duration::from_secs(7 * 24 * 60 * 60);

pub struct Log {
    folder: PathBuf,
    writing: Mutex<()>,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct Line<'a> {
    timestamp: Timestamp,
    level: &'a str,
    event_name: &'a str,
    detail: String,
}

impl Log {
    #[must_use]
    pub fn new(folder: &DataFolder) -> Self {
        Self {
            folder: folder.logs(),
            writing: Mutex::default(),
        }
    }

    pub fn info(&self, event: &str, detail: &str) {
        self.write("Information", event, detail);
    }

    pub fn error(&self, event: &str, error: &dyn Display) {
        self.write("Error", event, &error.to_string());
    }

    fn write(&self, level: &str, event_name: &str, detail: &str) {
        let line = Line {
            timestamp: Timestamp::now(),
            level,
            event_name,
            detail: redact(detail),
        };
        let _writing = self.writing.lock().unwrap_or_else(PoisonError::into_inner);
        // The TV has to be switched even where nothing can be logged.
        let _ = self.append(&line);
    }

    fn append(&self, line: &Line) -> io::Result<()> {
        fs::create_dir_all(&self.folder)?;
        let current = self.folder.join("app.jsonl");
        if fs::metadata(&current).is_ok_and(|file| file.len() >= MAX_BYTES) {
            let name = format!("app-{}.jsonl", line.timestamp.strftime("%Y%m%d-%H%M%S%3f"));
            fs::rename(&current, self.folder.join(name))?;
        }
        let mut text = serde_json::to_vec(line)?;
        text.push(b'\n');
        OpenOptions::new()
            .create(true)
            .append(true)
            .open(&current)?
            .write_all(&text)?;
        self.prune()
    }

    fn prune(&self) -> io::Result<()> {
        let mut files = Vec::new();
        for entry in fs::read_dir(&self.folder)? {
            let entry = entry?;
            let name = entry.file_name();
            let name = name.to_string_lossy();
            if name.starts_with("app") && name.ends_with(".jsonl") {
                files.push((entry.metadata()?.modified()?, entry.path()));
            }
        }
        files.sort_unstable_by(|left, right| right.cmp(left));
        let oldest = SystemTime::now() - MAX_AGE;
        for (index, (modified, path)) in files.iter().enumerate() {
            if index >= MAX_FILES || *modified < oldest {
                fs::remove_file(path)?;
            }
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::Value;
    use std::{fs::File, path::Path};

    fn names(folder: &Path) -> Vec<String> {
        let mut names: Vec<String> = fs::read_dir(folder)
            .expect("the folder")
            .map(|entry| entry.expect("an entry").file_name().into_string().unwrap())
            .collect();
        names.sort();
        names
    }

    #[test]
    fn each_event_is_a_line_without_secrets() {
        let folder = tempfile::tempdir().expect("a folder");
        let data = DataFolder::new(folder.path());
        let log = Log::new(&data);
        log.info("Connected", "with Bearer abc123");
        log.error("Failed", &"no \"answer\"");

        let text = fs::read_to_string(data.logs().join("app.jsonl")).expect("the log");
        let lines: Vec<Value> = text
            .lines()
            .map(|line| serde_json::from_str(line).expect("a JSON line"))
            .collect();
        assert_eq!(lines.len(), 2);
        assert_eq!(lines[0]["level"], "Information");
        assert_eq!(lines[0]["eventName"], "Connected");
        assert_eq!(lines[0]["detail"], "with Bearer [REDACTED]");
        assert_eq!(lines[1]["level"], "Error");
        assert_eq!(lines[1]["detail"], "no \"answer\"");
        assert!(lines[1]["timestamp"].is_string());
    }

    #[test]
    fn a_full_file_is_kept_beside_a_new_one_and_old_files_go() {
        let folder = tempfile::tempdir().expect("a folder");
        let data = DataFolder::new(folder.path());
        let logs = data.logs();
        fs::create_dir_all(&logs).expect("the folder");
        let hours_ago = |hours: u64| SystemTime::now() - Duration::from_secs(hours * 60 * 60);
        for (name, hours) in [
            ("app-1.jsonl", 1),
            ("app-2.jsonl", 2),
            ("app-3.jsonl", 3),
            ("app-4.jsonl", 4),
            ("other.jsonl", 1000),
        ] {
            let file = File::create(logs.join(name)).expect("a file");
            file.set_modified(hours_ago(hours)).expect("a time");
        }
        fs::write(logs.join("app.jsonl"), vec![b' '; 1_048_576]).expect("a full log");

        Log::new(&data).info("Next", "");

        let kept = names(&logs);
        assert_eq!(kept.len(), 6, "{kept:?}");
        assert!(!kept.contains(&"app-4.jsonl".to_owned()));
        assert!(kept.contains(&"other.jsonl".to_owned()));
        let current = fs::read_to_string(logs.join("app.jsonl")).expect("the log");
        assert_eq!(current.lines().count(), 1);

        let aged = File::options()
            .write(true)
            .open(logs.join("app-1.jsonl"))
            .expect("a file");
        aged.set_modified(hours_ago(8 * 24)).expect("a time");
        drop(aged);
        Log::new(&data).info("Later", "");
        assert!(!names(&logs).contains(&"app-1.jsonl".to_owned()));
    }
}
