//! The lists of sound devices the settings keep, and what Settings shows of
//! them.

use super::settings::or_default;
use crate::protocol::SoundDevice;
use serde::{Deserialize, Serialize};

#[derive(Clone, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(default)]
pub struct AudioDevice {
    #[serde(deserialize_with = "or_default")]
    pub id: String,
    #[serde(deserialize_with = "or_default")]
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

/// The first device of `priority` that is connected.
#[must_use]
pub fn choose<'a>(
    priority: &'a [AudioDevice],
    connected: &[AudioDevice],
) -> Option<&'a AudioDevice> {
    priority
        .iter()
        .find(|device| contains(connected, &device.id))
}

fn shown(device: &AudioDevice, connected: Option<bool>) -> SoundDevice {
    SoundDevice {
        id: device.id.clone(),
        name: device.name.clone(),
        connected,
    }
}

/// The devices that can still be added to `priority`: the connected ones, then
/// known ones that are not. `connected` is `None` when it could not be read.
#[must_use]
pub fn choices(
    connected: Option<&[AudioDevice]>,
    known: &[AudioDevice],
    priority: &[AudioDevice],
) -> Vec<SoundDevice> {
    let mut choices: Vec<SoundDevice> = Vec::new();
    let present = connected.unwrap_or_default().iter().map(|it| (it, true));
    for (device, present) in present.chain(known.iter().map(|it| (it, false))) {
        if !contains(priority, &device.id) && !choices.iter().any(|it| same_id(&it.id, &device.id))
        {
            choices.push(shown(device, connected.map(|_| present)));
        }
    }
    choices
}

/// `list` with whether each device is connected.
#[must_use]
pub fn annotate(list: &[AudioDevice], connected: Option<&[AudioDevice]>) -> Vec<SoundDevice> {
    list.iter()
        .map(|device| {
            shown(
                device,
                connected.map(|present| contains(present, &device.id)),
            )
        })
        .collect()
}

/// Adds `device` at the end unless the list has it.
pub fn append(list: &mut Vec<AudioDevice>, device: AudioDevice) {
    if !contains(list, &device.id) {
        list.push(device);
    }
}

pub fn remove(list: &mut Vec<AudioDevice>, id: &str) {
    list.retain(|device| !same_id(&device.id, id));
}

/// Swaps a device with the one `by` places further, if there is one.
pub fn move_by(list: &mut [AudioDevice], id: &str, by: i32) {
    let from = list.iter().position(|device| same_id(&device.id, id));
    let to = from.and_then(|from| from.checked_add_signed(by.try_into().ok()?));
    if let (Some(from), Some(to)) = (from, to)
        && to < list.len()
    {
        list.swap(from, to);
    }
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
        assert_eq!(named(&annotate(&list(&["a"]), None)), [("a", None)]);
        assert_eq!(
            named(&annotate(&list(&["a", "b"]), Some(&list(&["A"])))),
            [("a", Some(true)), ("b", Some(false))]
        );
    }

    #[test]
    fn the_first_connected_device_of_the_priority_list_is_chosen() {
        let priority = list(&["a", "b", "c"]);
        let chosen = |connected: &[&str]| choose(&priority, &list(connected)).map(|it| &*it.id);
        assert_eq!(chosen(&["C", "x", "B"]), Some("b"));
        assert_eq!(chosen(&["x"]), None);
        assert_eq!(choose(&[], &priority), None);
    }

    #[test]
    fn a_device_moves_only_within_the_list() {
        let moved = |id: &str, by| {
            let mut devices = list(&["a", "b", "c"]);
            move_by(&mut devices, id, by);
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
        remove(&mut devices, "A");
        assert_eq!(devices, list(&["b"]));
    }
}
