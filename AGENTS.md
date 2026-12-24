# Repository rules

## Scope

SteamStation switches a Windows 11 gaming PC between its desktop screens and a TV running Steam Big Picture. `app/` is the tray app and Settings in Rust; `src/` is the engine in C#, which does the switching. The two talk only through the protocol in `src/SteamStation.Engine/Protocol.cs` and `app/src/protocol.rs`; change both sides and the fixtures in `tests/fixtures/engine/` together.

Windows only: no code or structure for other platforms.

## Verification

Run the focused test for each change. Before a push, run what CI runs (`.github/workflows/build.yml`).

Changes to the Home Assistant, TCL or display code need a test on a real TV, which tests here can't replace. Say so when one is due.

## Privacy

Do not commit Home Assistant addresses, tokens, entity names, display identifiers or diagnostics of a real setup. Fixtures and screenshots use invented data.

## Licensing and sources

The project is MIT licensed.

Code, dependencies, and assets may use MIT, MIT-0, Apache-2.0, BSD-2-Clause, BSD-3-Clause, ISC, Zlib, Unicode-3.0, CC0-1.0, and OFL-1.1. Do not add dependencies, copied code, or assets under other or unknown terms without first updating this policy and checking compatibility with the project license.

Sources may use ordinary publisher or author copyright, CC BY, CC0, or public-domain terms. Sources under share-alike, non-commercial, no-derivatives, or copyleft terms may be used for ideas only, with nothing copied. Skip sources whose terms restrict using learned facts or ideas in software products.

Real product names and trademarks (Steam, Home Assistant, Google TV, TCL) may appear when needed to identify what SteamStation works with. Do not imply endorsement.
