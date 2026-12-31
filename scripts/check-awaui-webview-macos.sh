#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
test "$(uname -s)" = Darwin || { echo 'Requires macOS and WKWebView' >&2; exit 2; }
tmp="$(mktemp -d "${TMPDIR:-/tmp}/dougong-webview.XXXXXXXX")"
trap 'rm -rf "$tmp"' EXIT
contents="$tmp/WebView Checks.app/Contents"
name="DougongDesktop.AwA.WebView.Checks"
publish=(--self-contained false)
if [[ ${DOUGONG_AOT_CHECK:-0} == 1 ]]; then publish=(-p:PublishAot=true --self-contained true); fi
dotnet publish "tests/$name" -c Release "${publish[@]}" -o "$contents/MacOS"
sed -e "s/DougongDesktop.AwA.Desktop/$name/g" -e 's/com.dougong.desktop.awaui/com.dougong.desktop.webviewchecks/' \
    src/DougongDesktop.AwA.Desktop/Packaging/Info.plist >"$contents/Info.plist"
node "tests/$name/run.mjs" "$tmp" "$contents/MacOS/$name"
