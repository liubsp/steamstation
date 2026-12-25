#!/bin/sh
# Installs, starts, updates and uninstalls SteamStation with the installer named
# by the first argument, silently and for the user who runs it. With the
# installer of an earlier version as the second argument, the update starts from
# that version. Meant for a machine without the app, such as a CI runner's; runs
# in Git's sh, which shows the registry under /proc.
set -eu

setup=$1
previous=${2:-$1}
folder=$(cygpath "$LOCALAPPDATA")/Programs/SteamStation
shortcut=$(cygpath "$APPDATA")/Microsoft/Windows/"Start Menu"/Programs/SteamStation.lnk
entry="/proc/registry/HKEY_CURRENT_USER/Software/Microsoft/Windows/CurrentVersion/Uninstall/{85CA7064-38DC-4E85-B818-E68565631F9E}_is1"
# Keeps sh from taking /VERYSILENT for a path.
export MSYS_NO_PATHCONV=1

fail() {
    echo "$1" >&2
    exit 1
}

runs() {
    tasklist /NH /FI "IMAGENAME eq $1" | grep -qF "$1"
}

# Waits up to 30 seconds for the command to succeed, or fails with the message.
await() {
    message=$1
    shift
    tries=0
    until "$@"; do
        tries=$((tries + 1))
        [ "$tries" -le 30 ] || fail "$message"
        sleep 1
    done
}

gone() {
    [ ! -e "$folder" ] && [ ! -e "$entry" ]
}

gone || fail "SteamStation is installed on this machine"

"$previous" /VERYSILENT /SUPPRESSMSGBOXES
for file in SteamStation.exe THIRD-PARTY-NOTICES.txt; do
    [ -s "$folder/$file" ] || fail "$file isn't installed"
done
[ -e "$shortcut" ] || fail "there is no Start menu entry"
[ -e "$entry/DisplayVersion" ] || fail "SteamStation isn't among the installed apps"

"$folder/SteamStation.exe" --tray &
await "the app doesn't start" runs SteamStation.exe
sleep 5
runs SteamStation.exe || fail "the app doesn't stay open"

echo old >"$folder/THIRD-PARTY-NOTICES.txt"
"$setup" /VERYSILENT /SUPPRESSMSGBOXES
[ "$(cat "$folder/THIRD-PARTY-NOTICES.txt")" != old ] || fail "the update left an old file"
[ ! -e "$folder/SteamStation.Engine.exe" ] || fail "the update left a program of 2.0.0"
! runs SteamStation.Engine.exe || fail "a program of 2.0.0 still runs after the update"
[ -e "$shortcut" ] || fail "the update removed the Start menu entry"
await "the update doesn't start the app again" runs SteamStation.exe

"$folder/unins000.exe" /VERYSILENT /SUPPRESSMSGBOXES
await "the uninstaller leaves something behind" gone
[ ! -e "$shortcut" ] || fail "the Start menu entry is still there"
! runs SteamStation.exe || fail "the app still runs after uninstalling"
echo "installed, started, updated and uninstalled"
