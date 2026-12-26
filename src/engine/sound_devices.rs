//! The lists of sound devices the settings keep, and what Settings shows of
//! them.

use crate::protocol::SoundDevice;
use serde::{Deserialize, Serialize};

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct AudioDevice {
    pub id: String,
    pub name: String,
}

/// Windows spells the same id in different cases.
#[must_use]
pub fn same_id(left: &str, right: &str) -> bool {
    left.eq_ignore_ascii_case(right)
}

fn contains(list: &[AudioDevice], id: &str) -> bool {
    list.iter().any(|device| same_id(&device.id, id))
}

/// One device, and all it is saved as.
struct Row<'a> {
    saved: Vec<&'a AudioDevice>,
    /// The output it is now, if it is connected.
    output: Option<&'a AudioDevice>,
}

impl Row<'_> {
    fn has(&self, id: &str) -> bool {
        self.saved.iter().any(|device| same_id(&device.id, id))
    }

    fn shown(&self, connected: Option<bool>) -> SoundDevice {
        SoundDevice {
            id: self.saved[0].id.clone(),
            name: self.output.unwrap_or(self.saved[0]).name.clone(),
            connected,
        }
    }
}

/// The devices that `saved` stands for, in order. Windows gives one device
/// several ids, uses now this one and now that, and tells no more of it than
/// the name. So a saved id that is not connected stands for a connected output
/// of its name, before all one that no other saved id stands for.
fn rows<'a>(saved: &'a [AudioDevice], connected: &'a [AudioDevice]) -> Vec<Row<'a>> {
    let mut rows: Vec<Row<'a>> = Vec::new();
    for device in saved {
        let is_free = |output: &&AudioDevice| {
            output.name == device.name
                && !contains(saved, &output.id)
                && !rows.iter().any(|row| row.output == Some(*output))
        };
        let itself = connected.iter().find(|it| same_id(&it.id, &device.id));
        let output = itself.or_else(|| connected.iter().find(is_free));
        let row = rows.iter_mut().find(|row| {
            row.output.is_some() && row.output == output
                || row.saved[0].name == device.name && (row.output.is_none() || output.is_none())
        });
        match row {
            Some(row) => {
                row.saved.push(device);
                row.output = row.output.or(output);
            }
            None => rows.push(Row {
                saved: vec![device],
                output,
            }),
        }
    }
    rows
}

/// The connected output that the first possible one of `wanted` stands for.
#[must_use]
pub fn choose<'a>(
    wanted: &'a [AudioDevice],
    connected: &'a [AudioDevice],
) -> Option<&'a AudioDevice> {
    rows(wanted, connected).iter().find_map(|row| row.output)
}

/// The devices of `priority`. `connected` is `None` when it could not be read.
#[must_use]
pub fn in_use(priority: &[AudioDevice], connected: Option<&[AudioDevice]>) -> Vec<SoundDevice> {
    rows(priority, connected.unwrap_or_default())
        .iter()
        .map(|row| row.shown(connected.map(|_| row.output.is_some())))
        .collect()
}

/// The devices that can still be added to `priority`: the connected ones, then
/// known ones that are not. `connected` is `None` when it could not be read.
#[must_use]
pub fn choices(
    connected: Option<&[AudioDevice]>,
    known: &[AudioDevice],
    priority: &[AudioDevice],
) -> Vec<SoundDevice> {
    let present = connected.unwrap_or_default();
    let used = rows(priority, present);
    let free: Vec<AudioDevice> = present
        .iter()
        .filter(|output| !used.iter().any(|row| row.output == Some(*output)))
        .chain(known.iter().filter(|device| {
            let named = |other: &AudioDevice| other.name == device.name;
            !contains(present, &device.id)
                && !present.iter().any(named)
                && !priority.iter().any(named)
        }))
        .cloned()
        .collect();
    in_use(&free, connected)
}

/// Adds `device` at the end unless the list has it.
pub fn append(list: &mut Vec<AudioDevice>, device: AudioDevice) {
    if !contains(list, &device.id) {
        list.push(device);
    }
}

/// Removes a device of the list, with all it is saved as.
pub fn remove(list: &mut Vec<AudioDevice>, connected: &[AudioDevice], id: &str) {
    let mut rows = rows(list, connected);
    rows.retain(|row| !row.has(id));
    *list = together(&rows);
}

/// Swaps a device with the one `by` places further, if there is one.
pub fn move_by(list: &mut Vec<AudioDevice>, connected: &[AudioDevice], id: &str, by: i32) {
    let mut rows = rows(list, connected);
    let from = rows.iter().position(|row| row.has(id));
    let to = from.and_then(|from| from.checked_add_signed(by.try_into().ok()?));
    if let (Some(from), Some(to)) = (from, to)
        && to < rows.len()
    {
        rows.swap(from, to);
        *list = together(&rows);
    }
}

fn together(rows: &[Row<'_>]) -> Vec<AudioDevice> {
    let saved = rows.iter().flat_map(|row| &row.saved);
    saved.map(|device| (*device).clone()).collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    fn device(id: &str, name: &str) -> AudioDevice {
        AudioDevice {
            id: id.to_owned(),
            name: name.to_owned(),
        }
    }

    fn list(ids: &[&str]) -> Vec<AudioDevice> {
        ids.iter().map(|id| device(id, id)).collect()
    }

    fn named(shown: &[SoundDevice]) -> Vec<(&str, Option<bool>)> {
        shown
            .iter()
            .map(|device| (device.name.as_str(), device.connected))
            .collect()
    }

    #[test]
    fn choices_are_connected_devices_then_known_ones_without_those_in_use() {
        let connected = [device("a", "Alpha"), device("B", "Beta now")];
        let known = [device("b", "Beta before"), device("c", "Gamma")];
        assert_eq!(
            named(&choices(Some(&connected), &known, &list(&["A"]))),
            [("Beta now", Some(true)), ("Gamma", Some(false))]
        );
    }

    #[test]
    fn nothing_is_claimed_about_connections_that_could_not_be_read() {
        assert_eq!(named(&choices(None, &list(&["a"]), &[])), [("a", None)]);
        assert_eq!(named(&in_use(&list(&["a"]), None)), [("a", None)]);
        assert_eq!(
            named(&in_use(&list(&["a", "b"]), Some(&list(&["A"])))),
            [("A", Some(true)), ("b", Some(false))]
        );
    }

    #[test]
    fn the_first_connected_device_of_the_priority_list_is_chosen() {
        let priority = list(&["a", "b", "c"]);
        let chosen = |ids: &[&str]| choose(&priority, &list(ids)).map(|it| it.id.clone());
        assert_eq!(chosen(&["C", "x", "B"]).as_deref(), Some("B"));
        assert_eq!(chosen(&["x"]), None);
        assert_eq!(choose(&[], &priority), None);
    }

    #[test]
    fn a_device_moves_only_within_the_list() {
        let moved = |id: &str, by| {
            let mut devices = list(&["a", "b", "c"]);
            move_by(&mut devices, &[], id, by);
            devices.into_iter().map(|it| it.id).collect::<String>()
        };
        assert_eq!(moved("B", -1), "bac");
        assert_eq!(moved("b", 1), "acb");
        assert_eq!(moved("a", -1), "abc");
        assert_eq!(moved("c", 1), "abc");
        assert_eq!(moved("missing", 1), "abc");
    }

    #[test]
    fn a_device_is_listed_once_whatever_the_case_of_its_id() {
        let mut devices = list(&["a"]);
        append(&mut devices, device("A", "Other"));
        assert_eq!(devices, list(&["a"]));
        append(&mut devices, device("b", "b"));
        remove(&mut devices, &[], "A");
        assert_eq!(devices, list(&["b"]));
    }

    #[test]
    fn an_id_that_is_not_connected_stands_for_another_of_its_name() {
        let ids = |ids: &[&str]| -> Vec<AudioDevice> {
            ids.iter().map(|id| device(id, &id[..1])).collect()
        };
        for (saved, connected, expected) in [
            // One device under several ids is where the first of them is.
            (&["t1", "m1", "t2"][..], &["t2"][..], &["t2", ""][..]),
            (&["t1", "m1", "t2"], &["t3", "m2"], &["t3", "m2"]),
            (&["t1", "t2"], &[], &[""]),
            // Two at once are two, and the same id comes first.
            (&["t1", "t2"], &["t2", "t1"], &["t1", "t2"]),
            (&["t1", "t2"], &["t2", "t3"], &["t3", "t2"]),
            (&["t1", "t2"], &["t3", "t4"], &["t3", "t4"]),
            (&["t1"], &["t2", "t1"], &["t1"]),
        ] {
            let (saved, present) = (ids(saved), ids(connected));
            let rows = rows(&saved, &present);
            let outputs = rows.iter().map(|row| row.output.map_or("", |it| &it.id));
            assert_eq!(
                outputs.collect::<Vec<_>>(),
                expected,
                "{saved:?} {connected:?}"
            );
        }
    }
}
