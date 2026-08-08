# Architecture

SteamStation is one unelevated per-user Windows process. A WinUI 3 shell owns
activation, the notification-area icon, settings, and composition. The Core
assembly owns provider contracts, policies, and the serialized coordinator; it
must never reference WinUI, Windows integration, Steam, Home Assistant, Google
TV, or TCL assemblies. Integrations depend inward on Core contracts.

The application is x64-first and targets Windows 11 build 26100 or later on
.NET 10. Package identity is `org.steamstation.app`; private development
packages use `CN=SteamStation Development`. Release publishing must replace
that publisher with the trusted signing identity without changing product or
user-data names. Certificate trust is always an explicit user action.

External operations are cancellable, time-bounded, and journaled without
secrets. Only one transition executes at a time. Desktop restoration is ordered
before network-dependent shutdown. Startup reconciliation observes state and
never blindly changes displays or device power.

The source tree is portable: no build import, project reference, script,
fixture, or runtime path may escape this directory. Generated output and user
data are outside the source tree.

## Dependency direction

```text
SteamStation.App -> Core + provider implementations
provider implementations -> SteamStation.Core
SteamStation.Core -> .NET only
tests -> the component under test
```

MSIX is the only release installer. The framework-dependent x64 bundle declares
the startup task and Windows App SDK dependency. SteamStation ships exactly one executable and never invokes prototype PowerShell. The app provides Return to desktop; standard Windows `Win+P` is documented for recovery when the app is unavailable.
