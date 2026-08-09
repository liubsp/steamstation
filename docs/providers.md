# Supported integrations

The settings UI exposes only integrations verified for this product flow.

| Role | Supported implementation |
| --- | --- |
| Steam trigger | Visible Steam Big Picture window detection |
| Display control | Native Windows `SetDisplayConfig` topology control |
| Power, readiness, and input | One Home Assistant discovered `remote.*` entity used by Google TV (TCL) |
| Input selection | TCL Google TV remote-key HDMI sequence |
| Pointer | Native Windows pointer placement |

Home Assistant entity IDs are discovered from the configured instance and selected by the user; names such as `remote.living_room_tv` are never hard-coded. The access token is a Home Assistant Long-Lived Access Token stored with current-user DPAPI.

No generic Google TV, media-player source selection, ADB, or no-op input choice is advertised. Additional strategies should appear only after implementation and device verification.