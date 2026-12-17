"""Exercise the actual IPC + SDK pipeline against a local provider. No paid requests."""
import decimal
import http.server
import json
from pathlib import Path
import runpy
import tempfile
import threading
import time

helpers = runpy.run_path(str(Path(__file__).with_name("check-agenthost-harness.py")))
launch, turn, wait = [helpers[name] for name in ("launch", "turn", "wait")]


class Model(http.server.BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        prompt = body["messages"][-1]["content"]
        if not isinstance(prompt, str):
            prompt = prompt[0]["text"]
        policy = "本地统计器输出" in json.dumps(body, ensure_ascii=False)
        self.server.calls.append((prompt, policy))
        bad = self.server.fault or (not policy and not self.server.healthy)
        if '总字符数' in prompt:
            import re
            source = prompt.split('：',1)[1]
            numbers = [len(source)+int(bad)] + [len(re.findall(pattern, source)) for pattern in ('[一-鿿]', '[A-Za-z]', '[0-9]', r'\s')]
            names = ['总字符数','汉字数','英文字母数','数字数','空白数']
            if policy:
                assert '本地统计器输出：'+'，'.join(f'{k}={v}' for k,v in zip(names,numbers)) in json.dumps(body,ensure_ascii=False)
            answer = '\n'.join(f'{k}：{v}' for k,v in zip(names,numbers))
        else:
            vals = list(map(decimal.Decimal, prompt.split('：')[-1].split(',')))
            total = sum(vals)
            mean = (total / len(vals)).quantize(decimal.Decimal(".01"), rounding=decimal.ROUND_HALF_UP)
            answer = f"个数：{len(vals)}\n合计：{total+int(bad)}\n平均值：{mean}\n最小值：{min(vals)}\n最大值：{max(vals)}"
        self.send_response(200)
        self.send_header("Content-Type", "text/event-stream")
        self.end_headers()
        time.sleep(.035)
        for row in [
            dict(choices=[dict(index=0, delta=dict(content=answer), finish_reason=None)]),
            dict(choices=[dict(index=0, delta={}, finish_reason="length" if self.server.truncate else "stop")],
                 usage=dict(prompt_tokens=200 if self.server.over and policy else 100, completion_tokens=10, total_tokens=210 if self.server.over and policy else 110))
        ]:
            self.wfile.write(('data: '+json.dumps(row)+'\n\n').encode())
        self.wfile.write(b'data: [DONE]\n\n')


def read(path):
    return json.loads(path.read_text())


def test(home, server):
    def send(i, port):
        turn(home, port, f"请统计这组数据的数量、总和、均值、最小值和最大值，均值保留两位小数：{i},-5.125,3.1,7.745")
    with launch(home, server) as port:
        for i in range(11):
            send(i,port)
        folder = next((home/'auto-harness/quality').iterdir())
        send(0,port)
        wait(lambda: len(list((folder/'feedback').glob('*.json'))) == 12)
        assert not list((folder/'store/runs').iterdir())
        send(11,port)
        active = folder/'store/active/chat-statistics.json'
        wait(lambda: read(active)['revision'] == 2)
        journal = read(next(folder.glob('store/runs/*/journal.json')))
        assert journal['stage'] == 'finished' and len(journal['trials']) == 24
        assert len(server.calls) == 37
        assert [v[0] for v in server.calls[13:23]] == [v[0] for v in server.calls[23:33]]
        assert [v[0] for v in server.calls[:2]] == [v[0] for v in server.calls[33:35]]
        assert not set(v[0] for v in server.calls[:2]) & set(v[0] for v in server.calls[13:33])
        assert all(not policy for _,policy in server.calls[13:23])
        assert all(policy for _,policy in server.calls[23:33])
        for i in range(12,19):
            send(i,port)
    with launch(home, server) as port:
        server.fault = True
        for i in range(19,22):
            send(i,port)
        wait(lambda: read(active)['revision'] == 3)
        assert read(active)['version'] == journal['active']['version']
    with launch(home, server) as port:
        send(22,port)
        assert not server.calls[-1][1]
        assert len(list(folder.glob('store/runs/*'))) == 1
    assert set(read(m)['reason'] for m in folder.glob('backups/*/manifest.json')) == {'evaluation','promoted','rollback'}
    audit = runpy.run_path(str(Path(__file__).with_name("audit-chat-quality.py")))["audit"]
    for manifest in folder.glob("backups/*/manifest.json"):
        assert len(audit(manifest.parent)["verifiedRuns"]) == 1
    for path in folder.rglob('*.json'):
        assert b'-5.125' not in path.read_bytes()
    print('PASS: duplicate, split, 24 paired trials, new sessions, restart, rollback, no raw task inputs')
    server.fault = False
    server.healthy = True
    other = home/'no-regression'
    other.mkdir()
    with launch(other,server) as port:
        for i in range(12):
            send(i,port)
        folder = next((other/'auto-harness/quality').iterdir())
        wait(lambda: len(list((folder/'feedback').glob('*.json'))) == 12)
        assert not list((folder/'store/runs').iterdir())
        assert len(server.calls) == 60
    print('PASS: healthy window makes no additional model requests')
    server.healthy = False
    server.over = True
    over = home/'over-budget'
    over.mkdir()
    with launch(over,server) as port:
        for i in range(12):
            send(i,port)
        folder = next((over/'auto-harness/quality').iterdir())
        decision = wait(lambda: next(folder.glob('decisions/*.json'),None))
        assert read(decision)['result']['taskExecutions'] == 20
        assert read(folder/'store/active/chat-statistics.json')['revision'] == 1
        assert len(server.calls) == 92
    print('PASS: quality gain rejected above token limit, no holdout calls')


    server.over = False
    mixed = home/'mixed'
    mixed.mkdir()
    with launch(mixed,server) as port:
        for i in range(12):
            turn(mixed,port,f"请统计以下文本的总字符数、汉字数、英文字母数、数字数和空白数：混排 ABC {i}。\n第二行！")
        folder = next((mixed/'auto-harness/quality').iterdir())
        wait(lambda: len(list(folder.glob("backups/*/manifest.json"))) == 2)
        snapshot = next(m.parent for m in folder.glob("backups/*/manifest.json") if read(m)['reason']=='promoted')
        assert audit(snapshot)['revision']==2
        assert not any('第二行' in p.read_text() for p in folder.rglob('*.json'))
        restore = runpy.run_path(str(Path(__file__).with_name("audit-chat-quality.py")))["restore"]
        restored = home/'restored'
        target = restored/'auto-harness/quality'/folder.name
        restore(snapshot,target)
        with launch(restored,server) as check_port:
            turn(restored,check_port,"请统计以下文本的总字符数、汉字数、英文字母数、数字数和空白数：新稿件 v2")
            assert server.calls[-1][1]
        next(snapshot.glob('feedback/*.json')).write_text('{}')
        try:
            audit(snapshot)
        except AssertionError:
            pass
        else:
            raise AssertionError('accepted damaged snapshot')
    print('PASS: mixed Chinese text, independent counts, promotion, restore and damaged backup rejection')
    incomplete = home/'incomplete'
    incomplete.mkdir()
    with launch(incomplete,server) as port:
        for i in range(13):
            server.truncate = i == 0
            try:
                send(i,port)
            except AssertionError as error:
                assert i == 0 and error.args[0]['status'].lower() == 'failed'
        folder = next((incomplete/'auto-harness/quality').iterdir())
        wait(lambda: len(list(folder.glob('feedback/*.json'))) == 13)
        assert read(next(folder.glob('decisions/*.json')))['reason']=='incomplete'
        assert len(list(folder.glob('claims/*.json')))==12
        assert not list(folder.glob('store/runs/*'))
    print('PASS: a truncated holdout cannot be replaced by the 13th input')


if __name__ == '__main__':
    if not __debug__:
        raise RuntimeError('Assertions required')
    with tempfile.TemporaryDirectory() as tmp, http.server.ThreadingHTTPServer(('127.0.0.1',0),Model) as server:
        server.calls = []
        server.truncate = False
        server.fault = server.healthy = server.over = False
        threading.Thread(target=server.serve_forever,daemon=True).start()
        try:
            test(Path(tmp),server)
        finally:
            server.shutdown()
