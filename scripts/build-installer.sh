#!/bin/sh
# Builds artifacts/installer/SteamStation-Setup.exe from release builds of the
# tray app and the engine. Needs cargo-about.
set -eu
cd "$(dirname "$0")/.."

version=$(sed -n 's/^version = "\(.*\)"$/\1/p' app/Cargo.toml | head -n 1)
engine=$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' src/SteamStation.Engine/SteamStation.Engine.csproj)
if [ "$version" != "$engine" ]; then
    echo "the app is version $version but the engine is $engine" >&2
    exit 1
fi

payload=artifacts/payload
rm -rf "$payload"
cargo build --release --locked --manifest-path app/Cargo.toml
dotnet publish src/SteamStation.Engine -c Release -o "$payload"
cp app/target/release/SteamStation.exe "$payload/"
sh scripts/third-party-notices.sh "$payload/THIRD-PARTY-NOTICES.txt"

dotnet restore installer/InstallerTools.csproj
packages=$(dotnet nuget locals global-packages --list | sed 's/^global-packages: //')
compiler=$(find "$packages/tools.innosetup" -name ISCC.exe | sort | tail -n 1)
# The options start with a dash because Git's shell would take a slash for a path.
"$compiler" -Qp "-DVersion=$version" installer/SteamStation.iss
echo "artifacts/installer/SteamStation-Setup.exe is version $version"
