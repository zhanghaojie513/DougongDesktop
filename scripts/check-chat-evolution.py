"""Offline IPC regression for the desktop HarnessService. No provider credentials needed."""
import hashlib
import http.server
import json
from pathlib import Path
import runpy
import tempfile
import threading
import time
import zipfile

helpers = runpy.run_path(str(Path(__file__).with_name('check-agenthost-harness.py')))
launch, turn, wait = [helpers[name] for name in ('launch', 'turn', 'wait')]
prompt = '请按项目的 Keep a Changelog 约定将以下 Git 提交归入 Added、Fixed、Changed 三组。返回 JSON 对象，每组仅列短提交号，按原顺序，不遗漏，不附说明。'


class Model(http.server.BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
        wire = json.dumps(body, ensure_ascii=False)
        self.server.calls.append(wire)
        answer = 'ack'
        if 'Compile the business goal' in wire:
            answer = json.dumps(dict(comparison='json', requireJson=True, requiredFields=['Added','Fixed','Changed']))
        elif 'Diagnose the recurring cause' in wire:
            self.server.optimizer = wire
            text = body['messages'][-1]['content']
            request = json.loads(text if isinstance(text,str) else text[0]['text'])['request']
            answer = json.dumps(dict(diagnosis='Missing groups', hypothesis='Group by type before delivery',
                evidenceIds=[request['observations'][0]['evidenceId']],
                workflow=dict(grouping=dict(keyLength=7, categories=dict(feat='Added',fix='Fixed'), defaultGroup='Changed'))))
        self.send_response(200)
        self.send_header('Content-Type', 'text/event-stream')
        self.end_headers()
        time.sleep(.06)
        for row in [
            dict(choices=[dict(index=0, delta=dict(content=answer), finish_reason=None)]),
            dict(choices=[dict(index=0, delta={}, finish_reason='length' if self.server.fault else 'stop')],
                 usage=dict(prompt_tokens=100, completion_tokens=10, total_tokens=110))
        ]:
            self.wfile.write(('data: '+json.dumps(row)+'\n\n').encode())
        self.wfile.write(b'data: [DONE]\n\n')


def read(path):
    return json.loads(path.read_text())


def sha(i):
    return hashlib.sha1(str(i).encode()).hexdigest()


def test(home, server):
    def send(i, partial=False):
        return turn(home, port, ('预留验收：' if i < 2 else '参与进化：') + prompt +
                    f'\n{sha(0 if partial else 2*i)} feat(PRIVATE_SCOPE): PRIVATE_SUBJECT\n{sha(2*i+1)} fix: x')

    root = home/'auto-harness/service'
    with launch(home,server,enabled=False) as port:
        send(0)
        assert not server.calls
    with launch(home,server) as port:
        send(0)
        assert len(server.calls) == 1
        send(3, True)
        assert len(server.calls) == 1
        for i in range(1,12):
            send(i)
        wait(lambda: list(root.glob('backups/*/2-*.zip.sha256')))
        folder = next(root.glob('*/contract.json')).parent
        active = folder/'store/active/changelog.json'
        journal = read(next(folder.glob('store/runs/*/journal.json')))
        assert read(active)['revision'] == 2 and len(journal['trials']) == 24
        assert len(server.calls) == 36 and all(sha(i) not in server.optimizer for i in range(4))
        assert 'PRIVATE_' not in ''.join(server.calls)
        wait(lambda: read(home/'auto-harness/status.json')['requests'] == 11)
    with launch(home,server) as port:
        for i in range(12,19):
            send(i)
        server.fault = True
        for i in range(19,22):
            send(i)
        wait(lambda: list(root.glob('backups/*/3-*.zip.sha256')))
        assert read(active)['revision'] == 3 and read(active)['version'] == journal['active']['version']
    server.fault = False
    archive = next(root.glob('backups/*/2-*.zip'))
    assert hashlib.sha256(archive.read_bytes()).hexdigest().upper() == Path(str(archive)+'.sha256').read_text()
    home = home/'restored'
    target = home/'auto-harness/service'/folder.name
    with zipfile.ZipFile(archive) as z:
        z.extractall(target)
    with launch(home,server) as port:
        sid = send(22)
        assert read(target/'store/active/changelog.json')['revision'] == 2
        assert len(list(target.glob('feedback/*.json'))) == 11
        assert sha(44)[:7] in (home/'sessions'/(sid+'.jsonl')).read_text().splitlines()[2]
    print('PASS: opt-out, overlap, redaction, billing, paired trials, activation, restart, truncation rollback, restored chat')


if __name__ == '__main__':
    with tempfile.TemporaryDirectory() as home, http.server.ThreadingHTTPServer(('127.0.0.1',0),Model) as server:
        server.calls, server.fault = [], False
        threading.Thread(target=server.serve_forever,daemon=True).start()
        test(Path(home),server)
