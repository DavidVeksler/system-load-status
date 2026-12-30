#!/bin/bash
set -euo pipefail

root=$(cd "$(dirname "$0")/.." && pwd)
source_dir="$root/src/SystemLoadMac"
destination=${1:-"$root/publish/System Load.app"}
if [[ $destination != *.app || -L $destination ]]; then
    echo 'The destination must be a path ending in .app.' >&2
    exit 64
fi
mkdir -p "$(dirname "$destination")"
destination="$(cd "$(dirname "$destination")" && pwd)/$(basename "$destination")"
stage=$(mktemp -d "$(dirname "$destination")/.system-load.XXXXXXXX")
trap 'rm -rf "$stage"' EXIT
app="$stage/System Load.app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
cp "$source_dir/Info.plist" "$app/Contents/Info.plist"
cp "$source_dir/SystemLoad.icns" "$app/Contents/Resources/"

xcrun swiftc -target arm64-apple-macosx14.0 -swift-version 6 -O -parse-as-library \
    -import-objc-header "$source_dir/DarwinBridge.h" "$source_dir"/*.swift \
    -o "$app/Contents/MacOS/System Load"
codesign --force --sign - "$app"
codesign --verify --strict "$app"

/usr/bin/ditto "$app" "$destination"
codesign --verify --strict "$destination"
echo "$destination"
