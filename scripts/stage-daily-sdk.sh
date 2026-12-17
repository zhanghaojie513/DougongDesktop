#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
sdk="${DOUGONG_SDK_PATH:-../dougong}"
feed="$PWD/artifacts/daily-feed"
version="0.2.0-alpha.8-local.$(date -u +%Y%m%d%H%M%S)"
mkdir -p "$feed"
for project in Agent HostProtocol Kernel Hosting Ai Evolution; do
  dotnet pack "$sdk/src/Dougong.$project" -c Release -p:Version="$version" -o "$feed"
done
printf '%s\n' "$version" > "$feed/version.tmp"
mv "$feed/version.tmp" "$feed/version.txt"
dotnet build DougongDesktop.slnx -c Release -m:1 --disable-build-servers
