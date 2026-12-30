#!/usr/bin/env bash
set -euo pipefail
export HOME=$(mktemp -d)
export DOUGONG_UI_PLUGINS="$HOME/plugins"
python3 scripts/rc/agent-probe.py build /opt/dougong-desktop/engine "$DOUGONG_UI_PLUGINS"
openbox >/dev/null 2>&1 &
app=/opt/dougong-desktop/DougongDesktop.AwA.Desktop
"$app" >"$HOME/app.log" 2>&1 &
pid=$!
trap 'cat "$HOME/app.log"; kill "$pid" 2>/dev/null || true' EXIT
for n in {1..60}; do
  kill -0 "$pid"
  window=$(xdotool search --onlyvisible --name 'Dougong Desktop' | head -1 || true)
  if [[ -n $window && -f "$HOME/.dougong-desktop/endpoint.json" ]]; then
    port=$(jq -r .port "$HOME/.dougong-desktop/endpoint.json")
    engine=$(jq -r .pid "$HOME/.dougong-desktop/endpoint.json")
    if [[ $(readlink "/proc/$engine/exe") == /opt/dougong-desktop/engine/DougongDesktop.AgentHost ]] &&
        lsof -nP -a -p "$pid" -iTCP:"$port" -sTCP:ESTABLISHED; then break; fi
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
