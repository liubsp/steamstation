#!/bin/sh
# Builds artifacts/installer/SteamStation-<version>-windows-x64-setup.exe from a
# release build. Needs cargo-about, and downloads the Inno Setup compiler.
set -eu
cd "$(dirname "$0")/.."

version=$(sed -n 's/^version = "\(.*\)"$/\1/p' Cargo.toml | head -n 1)

# Keeps the build machine's paths out of the app: source paths become relative to
# the checkout, Cargo's home and rustup's home.
home=$(cygpath -w ~)
sep=$(printf '\037')
flags="--remap-path-prefix=$(cygpath -w "$PWD")=SteamStation"
flags="$flags$sep--remap-path-prefix=${CARGO_HOME:-$home\\.cargo}=cargo"
flags="$flags$sep--remap-path-prefix=${RUSTUP_HOME:-$home\\.rustup}=rustup"
flags="$flags$sep-Clink-arg=/PDBALTPATH:%_PDB%"
export CARGO_ENCODED_RUSTFLAGS="$flags"

payload=artifacts/payload
rm -rf "$payload" artifacts/installer
mkdir -p "$payload"
cargo build --release --locked
cp target/release/SteamStation.exe "$payload/"
if grep -aoF -m 5 -e "$(cygpath -w "$PWD")" -e "$home" "$payload/SteamStation.exe"; then
    echo "the app holds paths of the build machine" >&2
    exit 1
fi
sh scripts/third-party-notices.sh "$payload/THIRD-PARTY-NOTICES.txt"

inno=artifacts/inno-setup-7.0.2
if [ ! -e "$inno.nupkg" ]; then
    curl -fsSL --retry 3 --remove-on-error -o "$inno.nupkg" \
        https://api.nuget.org/v3-flatcontainer/tools.innosetup/7.0.2/tools.innosetup.7.0.2.nupkg
fi
echo "d8c26fb531aef57848df16badd0b015bb3babe12d3c2c4fcb7334e429928f7ae  $inno.nupkg" | sha256sum -c -
rm -rf "$inno"
mkdir "$inno"
# Windows' own tar reads zip files, and Git's shell may come without unzip.
"$(cygpath -S)/tar.exe" -xf "$inno.nupkg" -C "$inno"
# The options start with a dash because Git's shell would take a slash for a path.
"$inno/tools/ISCC.exe" -Qp "-DVersion=$version" installer/SteamStation.iss
ls artifacts/installer
