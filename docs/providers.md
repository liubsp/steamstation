# Version 1 providers

Only implemented and compatible providers appear in setup.

| Role | Shipped choices |
|---|---|
| Trigger | Steam Big Picture window detection |
| Display | Native Windows calibrated two-display switching |
| Transport | Home Assistant REST API |
| Power/state | Discovered Home Assistant `remote` and/or `media_player` |
| Input | Unchanged, HA source, HA script, generic Android TV keys, TCL Google TV navigation |
| Pointer | Unchanged, active-display bottom-right |

Provider descriptors have stable IDs, schema versions, capabilities, typed
configuration, validation, and optional tests. The coordinator consumes
capabilities and never branches on brands or Home Assistant entity domains.
TCL and Google TV behavior remains in their respective provider projects.

The TCL provider's acceptance oracle is `HOME`, wait, `F3`, wait for the
overlay, then `3 + (HDMI number - 1)` right presses, followed by center/OK.
Those three initial presses cross the Google TV Home entries before HDMI 1;
each later HDMI socket adds one press. All delays are configurable.

Settled power-off accepts only `off` or `standby` continuously for the stability
window. `unavailable`, `unknown`, an empty state, or a request failure is not
evidence that the TV is off. A return to an active state resets stability and
allows only bounded retries.
