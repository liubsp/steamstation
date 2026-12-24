#!/bin/sh
# Writes the third-party notices of the programs to the file named by the first
# argument: the license texts of the Rust packages, their NOTICE files, which
# Apache-2.0 requires to be passed on, and those of the .NET runtime, which the
# engine contains. Needs cargo-about and a restored engine project.
set -eu

out=$1
root=$(dirname "$0")/..
crates=$(mktemp)
trap 'rm -f "$crates"' EXIT

manifest=$root/app/Cargo.toml
cargo about generate --locked --fail -m "$manifest" -c "$root/app/about.toml" -o "$out" "$root/installer/notices.hbs"
cargo about generate --locked -m "$manifest" -c "$root/app/about.toml" -o "$crates" "$root/installer/crates.hbs"

add() {
    {
        printf '\n================================================================================\n'
        printf '%s: %s\n\n' "$1" "$(basename "$2")"
        cat "$2"
    } >>"$out"
}

tab=$(printf '\t')
while IFS=$tab read -r crate manifest; do
    folder=$(dirname "$(printf '%s' "$manifest" | tr '\\' /)")
    for notice in "$folder"/NOTICE*; do
        [ ! -f "$notice" ] || add "$crate" "$notice"
    done
done <"$crates"

packages=$(dotnet nuget locals global-packages --list | sed 's/^global-packages: //' | tr '\\' /)
version=$(dotnet msbuild "$root/src/SteamStation.Engine" -getProperty:BundledNETCoreAppPackageVersion)
runtime=$packages/microsoft.netcore.app.runtime.win-x64/$version
add ".NET runtime $version" "$runtime/LICENSE.TXT"
add ".NET runtime $version" "$runtime/THIRD-PARTY-NOTICES.TXT"
