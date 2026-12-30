#!/usr/bin/env bash
set -euo pipefail
export HOME=$(mktemp -d)
export DOUGONG_UI_PLUGINS="$HOME/plugins"
python3 scripts/rc/agent-probe.py build /opt/dougong-desktop/engine "$DOUGONG_UI_PLUGINS"
# Avoid racing the X11 window manager while it reparents existing clients.
openbox >"$HOME/openbox.log" 2>&1 &
wm=$!
for n in {1..100}; do
  if xdotool get_desktop >/dev/null 2>&1; then break; fi
  kill -0 "$wm" || { cat "$HOME/openbox.log"; exit 1; }
  sleep 0.1
done
xdotool get_desktop >/dev/null || { cat "$HOME/openbox.log"; exit 1; }
app=/opt/dougong-desktop/DougongDesktop.AwA.Desktop
"$app" >"$HOME/app.log" 2>&1 &
pid=$!
trap 'cat "$HOME/app.log"; kill "$pid" 2>/dev/null || true' EXIT
window=
engine=
port=
for n in {1..60}; do
  kill -0 "$pid"
  window=$(xdotool search --onlyvisible --name 'Dougong Desktop' 2>/dev/null | head -1 || true)
  if [[ -s "$HOME/.dougong-desktop/endpoint.json" ]]; then
    port=$(jq -r .port "$HOME/.dougong-desktop/endpoint.json")
    engine=$(jq -r .pid "$HOME/.dougong-desktop/endpoint.json")
    if [[ -n $window && $(readlink "/proc/$engine/exe") == /opt/dougong-desktop/engine/DougongDesktop.AgentHost ]] &&
        lsof -nP -a -p "$pid" -iTCP:"$port" -sTCP:ESTABLISHED; then break; fi
  fi
  if (( n % 10 == 0 )); then
    echo "Waiting for window=${window:-missing}, UI=$pid, engine=${engine:-missing}, port=${port:-missing}"
    xdotool search --onlyvisible --name '.*' getwindowname '%@' || true
    if [[ -n $engine ]]; then readlink "/proc/$engine/exe" || true; fi
    lsof -nP -a -p "$pid" -iTCP || true
  fi
  sleep 1
done
[[ -n $window && $(readlink "/proc/$engine/exe") == /opt/dougong-desktop/engine/DougongDesktop.AgentHost ]]
lsof -nP -a -p "$pid" -iTCP:"$port" -sTCP:ESTABLISHED
xdotool windowactivate --sync "$window" windowsize "$window" 1100 750
sleep 1
capture() {
  if [[ -n ${DOUGONG_RC_SCREENSHOTS:-} ]]; then
    mkdir -p "$DOUGONG_RC_SCREENSHOTS"
    import -window "$window" "$DOUGONG_RC_SCREENSHOTS/linux-$1.png"
  fi
}
capture home
xdotool key ctrl+k
sleep 1
capture palette
xdotool key Escape
sleep 1
xdotool key alt+F4
wait "$pid"
python3 scripts/rc/agent-probe.py verify "$HOME/.dougong-desktop/endpoint.json" "$DOUGONG_UI_PLUGINS"
echo "PASS installed workspace, bundled AgentHost IPC and close"
