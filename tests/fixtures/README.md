# Synthetic acceptance fixtures

Every fixture in this directory is invented and safe to publish. Reserved
example endpoints, synthetic display IDs, and synthetic entity IDs prevent the
test suite from acquiring a dependency on the incubation machine.

`prototype/schema-key-inventory.json` is the authoritative inventory of the
working prototype's current example and observed legacy key sets. The other two
prototype JSON documents represent a redacted import source and its typed target
shape; they are not files to load into PowerShell.

Transition fixtures encode behavioral oracles. In particular, unavailable is
not settled-off, and TCL HDMI 3 uses five right presses because the formula is
`3 + (3 - 1)`.

`2.0.0-settings.json` and `2.0.0-transitions.json` were written by the engine
code of version 2.0.0, with invented values. The app must keep reading them.
