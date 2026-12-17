#!/usr/bin/env bash
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
project="$root/src/DougongDesktop.AwA.Desktop"
contents="$project/bin/awaui-macos/Dougong AwAUI.app/Contents"

dotnet publish "$project" -c Release --self-contained false -o "$contents/MacOS"
cp "$project/Packaging/Info.plist" "$contents/Info.plist"
exec "$contents/MacOS/DougongDesktop.AwA.Desktop" "$@"
