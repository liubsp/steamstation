# SteamStation 1.0 release candidate

- Tray-first, single-instance Windows 11 application with automatic Steam Big Picture detection.
- Guided two-screen calibration, granular quality preservation, exact desktop mode/HDR restoration, and standard Win+P recovery guidance.
- Home Assistant power, source, and script providers; generic Google/Android TV remote keys; and explicitly named TCL Google TV input navigation.
- Serialized reversible transitions restore the desktop before bounded, verified TV shutdown.
- DPAPI-protected token storage, redacted rolling diagnostics, safe snapshot migration, sign-in startup control, and one-executable MSIX packaging.
- CI emits an explicitly unsigned package plus separate symbols; the signed-release script validates the fresh package, signer, executable count, and SHA-256.

Automated, package lifecycle, packaged-shell, and display restoration evidence is recorded in `implementation-progress.md`. The remaining real-service/hardware cutover observations are explicit and unchecked in `acceptance-checklist.md`; this document does not present them as passes.

This is an unofficial open-source utility and is not affiliated with Valve, Microsoft, Google, TCL, or Home Assistant.