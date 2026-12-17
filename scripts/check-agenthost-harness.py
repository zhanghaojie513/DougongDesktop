"""Exercise the built AgentHost over desktop IPC in a temporary home."""
from contextlib import contextmanager
import http.server
import json
import os
from pathlib import Path
import signal
import socket
import subprocess
import tempfile
import threading
import time

host = Path(__file__).resolve().parents[1]/'src/DougongDesktop.AgentHost/bin/Release/net11.0/DougongDesktop.AgentHost.dll'


class Model(http.server.BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_POST(self):
        self.rfile.read(int(self.headers['Content-Length']))
        self.send_response(200)
        self.send_header('Content-Type', 'text/event-stream')
        self.end_headers()
        for row in [
            dict(choices=[dict(index=0, delta=dict(content='PRIVATE_RESPONSE'), finish_reason=None)]),
            dict(choices=[dict(index=0, delta={}, finish_reason='stop')],
                 usage=dict(prompt_tokens=30, completion_tokens=4, total_tokens=34))
        ]:
            self.wfile.write(('data: '+json.dumps(row)+'\n\n').encode())
        self.wfile.write(b'data: [DONE]\n\n')


def wait(read):
    for _ in range(200):
        value = read()
        if value:
            return value
        time.sleep(.05)
    raise AssertionError('AgentHost timeout')


@contextmanager
def launch(home, server, enabled=True):
    env = dict(os.environ, HOME=str(home), DOTNET_CLI_HOME=str(home), DOUGONG_SESSION_DIR=str(home/'sessions'),
               DOUGONG_PROVIDER_BASE=f'http://127.0.0.1:{server.server_port}/v1',
               DOUGONG_PROVIDER_MODEL='fixture', DOUGONG_PROVIDER_PROTOCOL='openai',
               DOUGONG_PROVIDER_KEY='PRIVATE_KEY', DOUGONG_HARNESS_CAPTURE=str(int(enabled)))
    endpoint = home/'.dougong-desktop/endpoint.json'
    process = subprocess.Popen(['dotnet', host, '--workspace', home], cwd=home, env=env, stderr=subprocess.DEVNULL)
    try:
        info = wait(lambda: json.loads(endpoint.read_text()) if endpoint.exists() else None)
        assert info['pid'] == process.pid
        yield info['port']
    finally:
        process.send_signal(signal.SIGINT)
        try:
            process.wait(timeout=10)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait()
            raise


def turn(home, port, prompt="PRIVATE_PROMPT"):
    with socket.create_connection(('127.0.0.1', port), timeout=20) as conn, conn.makefile('rb') as reader:
        def exchange(command, expected):
            conn.sendall((json.dumps(command)+'\n').encode())
            for line in reader:
                event = json.loads(line)
                if event['method'] == expected:
                    return event
                if event['method'] == 'error':
                    raise AssertionError(event)
            raise AssertionError('Disconnected')
        session = exchange(dict(method='session/create', requestId='create', workspace=str(home)),
                           'session/opened')['snapshot']['id']
        result = exchange(dict(method='turn/start', requestId='turn', sessionId=session, input=prompt),
                          'turn/completed')
        assert result['status'].lower() == 'completed', result
        return session


def test(home, server):
    root = home/'auto-harness'
    status = root/'status.json'
    with launch(home, server) as port:
        session = turn(home, port)
        wait(lambda: status.exists() and json.loads(status.read_text())['turns'] == 1)
        row = next((root/'observations').glob('*.json'))
        data = row.read_bytes()
        requests = json.loads(data)['modelRequests']
        assert requests and requests[0]['outputTokens'] == 4, requests
        assert b'PRIVATE_' not in data and session.encode() not in data
        turn(home,port,"只输出 JSON 对象，字段为 PRIVATE_PROMPT")
        report = wait(lambda: next(root.glob("quality/*/format/*.json"),None))
        assert not json.loads(report.read_text())["valid"]
        assert b"PRIVATE_" not in report.read_bytes()
        backup = next((root/'backups').glob(row.stem+'.*.json'))
        assert backup.read_bytes() == data
    assert json.loads(status.read_text())['state'] == 'stopped'
    row.unlink()
    with launch(home, server):
        wait(lambda: row.exists() and json.loads(status.read_text())['recovered'] == 1)
        assert row.read_bytes() == data
    backup.write_bytes(b'{}')
    with launch(home, server):
        wait(lambda: json.loads(status.read_text())['damaged'] > 0)
        assert row.read_bytes() == data
    old = status.read_bytes()
    with launch(home, server, False) as port:
        turn(home, port)
    assert status.read_bytes() == old
    print('PASS AgentHost IPC, usage, content exclusion, shutdown, recovery, damaged backup and opt-out')


if __name__ == '__main__':
    if not __debug__:
        raise RuntimeError('Assertions required')
    with tempfile.TemporaryDirectory() as tmp, http.server.ThreadingHTTPServer(('127.0.0.1', 0), Model) as server:
        threading.Thread(target=server.serve_forever, daemon=True).start()
        try:
            test(Path(tmp), server)
        finally:
            server.shutdown()
