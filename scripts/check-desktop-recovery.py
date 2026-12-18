"""Verify reconnect and at-most-once submission in a disposable AgentHost profile."""
import http.server
import json
import os
from pathlib import Path
import runpy
import signal
import subprocess
import tempfile
import threading

base = Path(__file__).resolve().parents[1]
helper = runpy.run_path(str(base/'scripts/check-agenthost-harness.py'))
wait = helper['wait']
host = helper['host'].with_suffix('')
project = base/'tests/DougongDesktop.Recovery.Checks'
# Build both ends with the same SDK selection, even after switching local feeds.
for target in (base/'src/DougongDesktop.AgentHost', project):
    subprocess.run(['dotnet','build',target,'-c','Release','-p:NuGetAudit=false'],check=True)


class Model(helper['Model']):
    def do_POST(self):
        self.server.calls += 1
        super().do_POST()


with tempfile.TemporaryDirectory() as tmp, http.server.ThreadingHTTPServer(('127.0.0.1',0), Model) as server:
    home = Path(tmp).resolve()
    (home/'isolated-test').touch()
    (home/"work").mkdir()
    server.calls = 0
    threading.Thread(target=server.serve_forever,daemon=True).start()
    env = dict(os.environ,HOME=str(home),DOTNET_CLI_HOME=str(home),DOUGONG_SESSION_DIR=str(home/'sessions'),
               DOUGONG_PROVIDER_BASE=f'http://127.0.0.1:{server.server_port}/v1',
               DOUGONG_PROVIDER_MODEL='fixture', DOUGONG_PROVIDER_PROTOCOL='openai',
               DOUGONG_PROVIDER_KEY='fixture', DOUGONG_HARNESS_CAPTURE='1', DOUGONG_CHAT_QUALITY='1')
    def read(f):
        return json.loads(f.read_text()) if f.exists() else {}
    endpoint = home/'.dougong-desktop/endpoint.json'
    status = home/'auto-harness/status.json'
    client = subprocess.Popen(['dotnet',project/'bin/Release/net11.0/DougongDesktop.Recovery.Checks.dll',host,home],
                              env=env,cwd=home,start_new_session=True)
    try:
        wait(lambda: read(status).get('turns') == 1)
        pid = read(endpoint)['pid']
        if os.getpgid(pid) != client.pid:
            raise RuntimeError('not a test child')
        os.kill(pid,signal.SIGKILL)
        result = client.wait(timeout=45)
        assert result == 0, f"Recovery client exited with {result}"
        wait(lambda: read(status).get('turns') == 2)
        assert read(endpoint)['pid'] != pid and server.calls == 2
        daily = read(status)['daily']
        assert daily['enabled'], 'Expected daily feedback on public SDK'
        assert daily['verdicts']=={'verified':1,'unknown':1} and daily['followUps']=={'correction':1}
        assert not any(b'PRIVATE_RESPONSE' in f.read_bytes() for f in (home/'auto-harness').rglob('*.json'))
        print('PASS: fresh launch, crash, session recovery, no replay, redaction, daily feedback')
    finally:
        try:
            os.killpg(client.pid,signal.SIGINT)
        except ProcessLookupError:
            pass
        client.wait(timeout=10)
        server.shutdown()
