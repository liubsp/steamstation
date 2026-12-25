#!/bin/sh
# Writes the third-party notices of the program to the file named by the first
# argument: the license texts of the packages in it and their NOTICE files, which
# Apache-2.0 requires to be passed on. Needs cargo-about.
set -eu

out=$1
root=$(dirname "$0")/..
crates=$(mktemp)
trap 'rm -f "$crates"' EXIT

manifest=$root/app/Cargo.toml
cargo about generate --locked --fail -m "$manifest" -c "$root/app/about.toml" -o "$out" "$root/installer/notices.hbs"
cargo about generate --locked -m "$manifest" -c "$root/app/about.toml" -o "$crates" "$root/installer/crates.hbs"

tab=$(printf '\t')
tr '\\' / <"$crates" | while IFS=$tab read -r crate manifest; do
    for notice in "${manifest%/*}"/NOTICE*; do
        [ -f "$notice" ] || continue
        printf '\n================================================================================\n'
        printf '%s: %s\n\n' "$crate" "${notice##*/}"
        cat "$notice"
    done
done >>"$out"
