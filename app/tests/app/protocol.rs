//! The engine reads and writes the same two files in its own tests.

use serde_json::Value;
use steamstation::protocol::{Command, State};

#[test]
fn the_state_has_the_shape_of_the_shared_fixture() {
    let fixture = include_str!("../../../tests/fixtures/engine/state.json");
    let state: State = serde_json::from_str(fixture).expect("a readable state");
    let expected: Value = serde_json::from_str(fixture).expect("valid JSON");
    assert_eq!(serde_json::to_value(&state).expect("writable"), expected);
}

/// That the file holds every command is the engine's test to make.
#[test]
fn every_command_is_written_as_in_the_shared_fixture() {
    for line in include_str!("../../../tests/fixtures/engine/commands.jsonl").lines() {
        let command: Command = serde_json::from_str(line).expect("a known command");
        let expected: Value = serde_json::from_str(line).expect("valid JSON");
        assert_eq!(serde_json::to_value(&command).expect("writable"), expected);
    }
}
