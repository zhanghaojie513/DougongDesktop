#!/usr/bin/env bash
# Run in a logged-in desktop session. Only the isolated test instance is closed.
set -euo pipefail
cd "$(dirname "$0")/../.."
test "$(uname -s)" = Darwin
tmp=$(mktemp -d)
tmp=$(cd -P "$tmp" && pwd)
app="$tmp/Applications/Dougong Desktop.app"
ui="$app/Contents/MacOS/DougongDesktop.AwA.Desktop"
engine="$app/Contents/MacOS/engine/DougongDesktop.AgentHost"
endpoint="$tmp/home/.dougong-desktop/endpoint.json"
mkdir -p "$tmp"/{mount,Applications,home}
cleanup() {
    if [[ -n ${pid:-} && $(ps -p "$pid" -o comm= || true) == "$ui" ]]; then kill "$pid" || true; fi
    if [[ -e $endpoint ]]; then
        host=$(plutil -extract pid raw "$endpoint" || true)
        if [[ $host =~ ^[0-9]+$ && $(ps -p "$host" -o comm= || true) == "$engine" ]]; then kill "$host" || true; fi
    fi
    if mount | grep -Fq " on $tmp/mount "; then hdiutil detach "$tmp/mount" || return; fi
    rm -rf "$tmp"
}
trap cleanup EXIT
hdiutil attach -readonly -nobrowse -mountpoint "$tmp/mount" artifacts/rc5/*.dmg
ditto "$tmp/mount/Dougong Desktop.app" "$app"
hdiutil detach "$tmp/mount"
codesign --verify --deep --strict "$app"
cat >"$tmp/window.swift" <<'SWIFT'
import AppKit
let pid = Int32(CommandLine.arguments[1])!
let windows = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as! [[String:Any]]
for window in windows where window["kCGWindowOwnerPID"] as? Int32 == pid {
    if let b = window["kCGWindowBounds"] as? [String:Double], b["Width"]! > 600, b["Height"]! > 400 {
        if CommandLine.arguments.count > 2, let id = window["kCGWindowNumber"] as? Int {
            let capture = Process()
            capture.executableURL = URL(fileURLWithPath: "/usr/sbin/screencapture")
            capture.arguments = ["-x", "-o", "-l", String(id), CommandLine.arguments[2]]
            try capture.run()
            capture.waitUntilExit()
            if capture.terminationStatus != 0 { exit(3) }
        }
        print("PASS native window", b)
        exit(NSRunningApplication(processIdentifier: pid)?.terminate() == true ? 0 : 2)
    }
}
exit(1)
SWIFT
swiftc "$tmp/window.swift" -o "$tmp/window"
probe="$PWD/scripts/rc/agent-probe.py"
python3 "$probe" build "$(dirname "$engine")" "$tmp/plugins"
if [[ -n ${DOUGONG_RC_SCREENSHOTS:-} ]]; then
    mkdir -p "$DOUGONG_RC_SCREENSHOTS"
    shots=$(cd "$DOUGONG_RC_SCREENSHOTS" && pwd)
fi
cd "$tmp"
for run in 1 2; do
    env -i DOUGONG_UI_PLUGINS="$tmp/plugins" HOME="$tmp/home" USER="$USER" TMPDIR="$TMPDIR" PATH=/usr/bin:/bin:/usr/sbin:/sbin LANG=en_US.UTF-8 "$ui" >"ui-$run.log" 2>&1 &
    pid=$!
    for n in {1..45}; do
        kill -0 "$pid" || { cat "ui-$run.log"; exit 1; }
        if [[ -s $endpoint ]] && grep -q '已连接 127.0.0.1:' "ui-$run.log"; then break; fi
        sleep 1
    done
    sleep 2
    host=$(plutil -extract pid raw "$endpoint")
    port=$(plutil -extract port raw "$endpoint")
    [[ $(ps -p "$host" -o comm=) == "$engine" ]]
    lsof -nP -a -p "$pid" -iTCP:"$port" -sTCP:ESTABLISHED
    "$tmp/window" "$pid" ${shots:+"$shots/macos-$run.png"}
    for n in {1..15}; do kill -0 "$pid" 2>/dev/null || break; sleep 1; done
    if kill -0 "$pid" 2>/dev/null; then echo 'Window did not close'; exit 1; fi
    wait "$pid"
    pid=
    python3 "$probe" verify "$endpoint" "$tmp/plugins" || { cat ui-*.log; ls "$tmp/plugins"; exit 1; }
    echo "PASS launch $run, installed IPC and close"
done
