# Migration from the PowerShell prototype

Migration is an explicit, one-time import of a user-selected snapshot. The app
never locates, executes, edits, deletes, or depends on the prototype itself.
Secrets are not imported from fixture data; the user replaces the Home
Assistant token through the protected setup flow.

The current prototype schema and an older accepted schema are represented by
redacted synthetic fixtures in `tests/fixtures/prototype/`. Import maps display
roles to a pending calibration, transport settings to versioned Home Assistant
configuration, provider choices to stable IDs, and timing/quality values to
typed policies. Unknown keys are preserved for diagnostic export but are never
silently activated.

The importer must show a redacted preview and require confirmation. It does not
write until validation succeeds, does not modify its input, and imports display
topology labels only as hints: stable monitor identities must be calibrated in
SteamStation. Existing prototype automation stays disabled during app tests so
two coordinators cannot race. SteamStation never invokes prototype commands. The running app provides Return to desktop; standard Windows `Win+P` is the documented recovery when the app is unavailable.

Behavioral fixtures intentionally contain synthetic hosts, entity IDs, display
identities, and paths. They describe schema and ordering, not a real machine.
