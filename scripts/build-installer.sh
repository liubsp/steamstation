#!/bin/sh
# Builds artifacts/installer/SteamStation-<version>-windows-x64-setup.exe from
# release builds of the tray app and the engine. Needs cargo-about.
set -eu
cd "$(dirname "$0")/.."

version=$(sed -n 's/^version = "\(.*\)"$/\1/p' app/Cargo.toml | head -n 1)
engine=$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' src/SteamStation.Engine/SteamStation.Engine.csproj)
if [ "$version" != "$engine" ]; then
    echo "the app is version $version but the engine is $engine" >&2
    exit 1
fi

# Keeps the build machine's paths out of the app: source paths become relative to
# the checkout, Cargo's home and rustup's home. Directory.Build.props does it for
# the engine.
home=$(cygpath -w ~)
sep=$(printf '\037')
flags="--remap-path-prefix=$(cygpath -w "$PWD")=SteamStation"
flags="$flags$sep--remap-path-prefix=${CARGO_HOME:-$home\\.cargo}=cargo"
flags="$flags$sep--remap-path-prefix=${RUSTUP_HOME:-$home\\.rustup}=rustup"
flags="$flags$sep-Clink-arg=/PDBALTPATH:%_PDB%"
export CARGO_ENCODED_RUSTFLAGS="$flags"

payload=artifacts/payload
rm -rf "$payload" artifacts/installer
cargo build --release --locked --manifest-path app/Cargo.toml
dotnet publish src/SteamStation.Engine -c Release -o "$payload"
cp app/target/release/SteamStation.exe "$payload/"
if grep -aoF -m 5 -e "$(cygpath -w "$PWD")" -e "$home" "$payload/SteamStation.exe"; then
    echo "the app holds paths of the build machine" >&2
    exit 1
fi
sh scripts/third-party-notices.sh "$payload/THIRD-PARTY-NOTICES.txt"

dotnet restore installer/InstallerTools.csproj
packages=$(dotnet nuget locals global-packages --list | sed 's/^global-packages: //')
compiler=$(find "$packages/tools.innosetup" -name ISCC.exe | sort | tail -n 1)
# The options start with a dash because Git's shell would take a slash for a path.
"$compiler" -Qp "-DVersion=$version" installer/SteamStation.iss
ls artifacts/installer
