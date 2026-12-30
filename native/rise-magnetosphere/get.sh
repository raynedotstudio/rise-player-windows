#!/bin/sh
# Puts the original Magnetosphere in target/magnetosphere, for use on this computer only: builds
# rise-magnetosphere, and takes Apple's VisualizerService out of the iTunes 12.6.5 installer, which it
# downloads from Apple (some 300 MB) unless it is given the installer's path.
# Needs Rust. Linux also needs curl, 7z and bsdtar (libarchive-tools); macOS on Arm needs Rosetta.
# Do not pass the folder on, as Apple's file is in it.
set -eu

source='https://secure-appldnld.apple.com/itunes12/091-87821-20180912-69177170-B085-11E8-B6AB-C1D03409AD2A/iTunes12.6.5.dmg'
installer_digest='7404f9b766075f45f8441cd0657f51ac227249cf205281212618dffa371c50f0'
component_digest='e720694615a4d684c19bb424e7f8ad8ce07254333e72b8dc37104dc6deb918e0'
component='./Applications/iTunes.app/Contents/XPCServices/VisualizerService.xpc/Contents/MacOS/VisualizerService'
installer=${1:-}
case $installer in
    '' | /*) ;;
    *) installer=$PWD/$installer ;;
esac

stop() {
    echo "$1" >&2
    exit 1
}

has_digest() {
    [ -f "$1" ] || return 1
    if command -v sha256sum >/dev/null; then sum=$(sha256sum <"$1"); else sum=$(shasum -a 256 <"$1"); fi
    [ "${sum%% *}" = "$2" ]
}

system=$(uname -s)
case $system in
    Linux) target=x86_64-unknown-linux-gnu ;;
    Darwin) target=x86_64-apple-darwin ;;
    *) stop 'This is for Linux and macOS. Windows has get.ps1.' ;;
esac

cd "$(dirname "$0")/.."
output=${CARGO_TARGET_DIR:-target}
folder=$PWD/target/magnetosphere
mkdir -p "$folder"
cargo build --release --target "$target" -p rise-magnetosphere
cp "$output/$target/release/rise-magnetosphere" "$folder/"

if ! has_digest "$folder/VisualizerService" "$component_digest"; then
    work=$(mktemp -d)
    clean() {
        if [ -d "$work/disk" ]; then hdiutil detach -quiet "$work/disk" || true; fi
        rm -rf "$work"
    }
    trap clean EXIT
    trap 'exit 1' HUP INT TERM
    if [ -z "$installer" ]; then
        installer=$work/iTunes.dmg
        curl --fail --location --retry 2 --output "$installer" "$source"
    fi
    has_digest "$installer" "$installer_digest" || stop 'This is not the iTunes 12.6.5 installer for Mac.'
    # Nothing of the installer is run.
    if [ "$system" = Darwin ]; then
        mkdir "$work/disk"
        hdiutil attach -quiet -readonly -nobrowse -mountpoint "$work/disk" "$installer"
        tar -xOf "$work/disk/Install iTunes.pkg" iTunesX.pkg/Payload | tar -xOf - "$component" >"$work/VisualizerService"
    else
        # It cannot read all of the disk, which it complains of, but it can read this.
        { 7z e -so -bd "$installer" 'iTunes/Install iTunes.pkg' 2>/dev/null || true; } |
            bsdtar -xOf - iTunesX.pkg/Payload | bsdtar -xOf - "$component" >"$work/VisualizerService"
    fi
    has_digest "$work/VisualizerService" "$component_digest" || stop 'The visualiser could not be taken out of the installer.'
    mv "$work/VisualizerService" "$folder/VisualizerService"
fi
echo "Magnetosphere is in $folder. The preset to choose is VisualizerService in there."
