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
        raw = self.rfile.read(int(self.headers['Content-Length']))
        body = json.loads(raw.decode('utf-8')) if raw else {}
        msgs = body.get('messages', [])
        self.server.last_messages = msgs
        # The host can append workspace reminders after the user's request.
        last_tool = max((i for i, m in enumerate(msgs) if m.get('role') == 'tool'), default=-1)
        ptc = any(m.get('role') == 'user' and 'CHECK_PTC_' in str(m) for m in msgs[last_tool+1:])
        results = [m for m in msgs if m.get('role') == 'tool']
        retry = any('CHECK_READ_RETRY' in json.dumps(m) for m in msgs)
        want_tool_fail = any('TRIGGER_TOOL_FAILURE' in json.dumps(m) for m in msgs)
        self.send_response(200)
        self.send_header('Content-Type', 'text/event-stream')
        self.end_headers()
        write = any('CHECK_WRITE_ROUTE' in json.dumps(m) for m in msgs)
        ask = any('CHECK_QUESTION_ROUTE' in json.dumps(m) for m in msgs)
        if ptc or (retry and len(results) < 2) or ((want_tool_fail or write or ask) and not results):
            name, args = 'read_file', {'path': 'does-not-exist-harness-probe.txt'}
            if ptc:
                name = 'ptc_execute'
                args = {'code': "return await Promise.all([tools.read_file({path:'a.txt'}),tools.read_file({path:'b.txt'})]);"}
            elif retry:
                args = {'path': 'retry.txt'}
            elif write:
                name, args = 'write_file', {'path': 'route.txt', 'content': 'approved'}
            elif ask:
                name, args = 'ask_user_question', {'questions': [{'question': 'Choose', 'options': [{'label': 'A'}, {'label': 'B'}]}]}
            rows = [
                dict(choices=[dict(index=0, delta=dict(tool_calls=[dict(
                    index=0, id=f'call_harness_probe_{len(msgs)}', type='function',
                    function=dict(name=name, arguments=json.dumps(args)))]),
                    finish_reason=None)]),
                dict(choices=[dict(index=0, delta={}, finish_reason='tool_calls')],
                     usage=dict(prompt_tokens=30, completion_tokens=8, total_tokens=38))
            ]
        else:
            rows = [
                dict(choices=[dict(index=0, delta=dict(content='PRIVATE_RESPONSE'), finish_reason=None)]),
                dict(choices=[dict(index=0, delta={}, finish_reason='stop')],
                     usage=dict(prompt_tokens=30, completion_tokens=4, total_tokens=34))
            ]
        for row in rows:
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
def launch(home, server, enabled=True, policy=None):
    env = dict(os.environ, HOME=str(home), DOTNET_CLI_HOME=str(home), DOUGONG_SESSION_DIR=str(home/'sessions'),
               DOUGONG_PROVIDER_BASE=f'http://127.0.0.1:{server.server_port}/v1',
               DOUGONG_PROVIDER_MODEL='fixture', DOUGONG_PROVIDER_PROTOCOL='openai',
               DOUGONG_PROVIDER_KEY='PRIVATE_KEY', DOUGONG_HARNESS_CAPTURE=str(int(enabled)))
    if policy:
        env['DOUGONG_APPROVAL_POLICY'] = policy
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


def turn(home, port, prompt="PRIVATE_PROMPT", reopen=None):
    with socket.create_connection(('127.0.0.1', port), timeout=20) as conn, conn.makefile('rb') as reader:
        turn_id = None
        received = set()
        parallel = []
        statuses = []
        def exchange(command, expected):
            nonlocal turn_id
            conn.sendall((json.dumps(command)+'\n').encode())
            for line in reader:
                event = json.loads(line)
                if event['method'] == 'item/updated' and 'toolName' in event['item']:
                    item = event['item']
                    status = item['status'].lower()
                    if status in ('rejected', 'failed', 'succeeded'):
                        statuses.append(status)
                    if prompt == 'CHECK_READ_RETRY' and status == 'failed':
                        (home/'retry.txt').write_text('retry succeeded')
                if event['method'] == 'turn/started':
                    turn_id = event['turnId']
                if event['method'] in ('approval/requested', 'question/requested'):
                    request = event['request']
                    assert turn_id and (request['sessionId'], request['turnId']) == (session, turn_id), event['method']
                    received.add(event['method'])
                if event['method'] == 'question/requested':
                    req_id = request['requestId']
                    cancel = prompt == 'CHECK_QUESTION_ROUTE_CANCEL'
                    answers = [] if cancel else [dict(questionId=request['questions'][0]['id'], selectedOptions=['B'])]
                    reply = dict(method='question/respond', requestId='answer-' + req_id,
                                 response=dict(requestId=req_id, answers=answers, cancelled=cancel))
                    conn.sendall((json.dumps(reply)+'\n').encode())
                    continue
                if event['method'] == 'approval/requested':
                    req_id = event['request']['requestId']
                    if prompt == 'CHECK_PTC' and request['toolName'] == 'read_file':
                        parallel.append(req_id)
                        # Holding the first decision proves both calls really overlap.
                        if len(parallel) % 2:
                            continue
                        first = parallel[-2]
                        answer = dict(method='approval/respond', requestId='apr-' + first,
                                      response=dict(requestId=first, decision='AllowOnce'))
                        conn.sendall((json.dumps(answer)+'\n').encode())
                    decision = 'Deny' if prompt == 'CHECK_WRITE_ROUTE_DENY' else 'AllowOnce'
                    reply = dict(method='approval/respond', requestId='apr-' + req_id,
                                 response=dict(requestId=req_id, decision=decision, reason='harness probe'))
                    conn.sendall((json.dumps(reply)+'\n').encode())
                    continue
                if event['method'] == expected:
                    return event
                if event['method'] == 'error':
                    raise AssertionError(event)
            raise AssertionError('Disconnected')
        def run(text):
            nonlocal turn_id
            turn_id = None
            event = exchange(dict(method='turn/start', requestId=text, sessionId=session, input=text),
                             'turn/completed')
            assert event['status'].lower() == 'completed', event

        if reopen:
            session = reopen
            exchange(dict(method='session/open', sessionId=session, requestId='open'), 'session/opened')
        else:
            session = exchange(dict(method='session/create', requestId='create', workspace=str(home)),
                               'session/opened')['snapshot']['id']
        if prompt == 'CHECK_PTC':
            for index in (1, 2):
                run(f'CHECK_PTC_{index}')
                assert len(set(parallel)) == index * 2, parallel
            return session
        if prompt == 'CHECK_COMPACT':
            for text in ('FIRST_MESSAGE', 'MIDDLE_REMOVED', 'KEEP_LAST', 'LAST_MESSAGE'):
                run(text)
            result = exchange(dict(method='session/compact', requestId='compact', sessionId=session),
                              'session/compacted')
            assert result.get('applied') and result.get('summary'), result
            return session
        run(prompt)
        if prompt == 'CHECK_WRITE_ROUTE_DENY':
            assert 'approval/requested' in received and not (home/'route.txt').exists()
        if prompt == 'CHECK_WRITE_ROUTE':
            assert 'approval/requested' in received and (home/'route.txt').read_text() == 'approved'
        if prompt == 'CHECK_READ_RETRY':
            assert statuses == ['failed', 'succeeded'], statuses
        if prompt.startswith('CHECK_WRITE_ROUTE'):
            assert statuses == (['rejected'] if prompt.endswith('_DENY') else ['succeeded']), statuses
        if prompt.startswith('CHECK_QUESTION_ROUTE'):
            assert 'question/requested' in received
        if prompt == 'CHECK_LIVE_HANDOFF':
            check_live_handoff(exchange, home, session)
        return session


def check_live_handoff(exchange, home, session):
    # Keep the original store leased throughout preparation, verification and resume.
    def handoff(operation, expected='handoff/result', **fields):
        result = exchange(dict(method='handoff/command', workspace=str(home), operation=operation,
                               requestId='check-' + operation, **fields), expected)
        assert not result.get('error'), result.get('error')
        return result

    draft = handoff('prepare', sourceSessionId=session)['selected']
    content = draft['content']
    assert content['sourceSessionId'] == session and 'CHECK_LIVE_HANDOFF' in content['goal']
    content.update(completionCriteria=['verify continuity'], remainingWork=['continue'],
                   nextStep='confirm continuity')
    committed = handoff('commit', handoffId=draft['handoffId'], revision=draft['revision'],
                        content=content)['selected']
    ref = dict(handoffId=committed['handoffId'], revision=committed['revision'])
    report = handoff('inspect', **ref)['inspection']
    assert not any('原会话来源已不可复核' in w for w in report['warnings'])
    opened = handoff('resume', 'session/opened', reviewToken=report['reviewToken'],
                     acceptDifferences=True, **ref)
    assert opened['snapshot']['id'] != session and opened['handoffInput']


def send_feedback(port, session_id, item_id, rating, reason):
    with socket.create_connection(('127.0.0.1', port), timeout=20) as conn:
        cmd = dict(method='feedback/submit', requestId='fb-'+session_id,
                   sessionId=session_id, itemId=item_id, rating=rating, reason=reason)
        conn.sendall((json.dumps(cmd)+'\n').encode())
        time.sleep(.2)


def ipc_call(port, command, expected):
    with socket.create_connection(('127.0.0.1', port), timeout=20) as conn, conn.makefile('rb') as reader:
        conn.sendall((json.dumps(command)+'\n').encode())
        for line in reader:
            event = json.loads(line)
            if event['method'] == expected:
                return event
            if event['method'] == 'error':
                raise AssertionError(event)
        raise AssertionError('Disconnected')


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
        session2 = turn(home,port,"只输出 JSON 对象，字段为 PRIVATE_PROMPT，联系 alice@example.com，密钥 sk-secret12345678")
        report = wait(lambda: next(root.glob("quality/*/format/*.json"),None))
        assert not json.loads(report.read_text())["valid"]
        assert b"PRIVATE_" not in report.read_bytes()
        # 1) Environment-routed negative feedback clusters must NOT be spuriously dispatched to Application/Sdk handlers.
        send_feedback(port, session, 'session:' + session, 'down', '[service-stability] 响应慢')
        send_feedback(port, session2, 'session:' + session2, 'down', '[service-stability] 连接抖动')
        wait(lambda: status.exists() and json.loads(status.read_text()).get('intake', {}).get('clusters', 0) >= 1)
        st = json.loads(status.read_text())
        assert st['intake']['workItems'] >= 2 and st['intake']['clusters'] >= 1 and st['intake']['dispatched'] == 0, st['intake']
        assert st['intake']['activationGate'] == 'host-approval-required', st['intake']
        assert b'PRIVATE_' not in status.read_bytes() and b'sk-secret12345678' not in status.read_bytes()
        aggregate = json.loads((root/'intake'/'aggregate.json').read_text())
        assert aggregate['sessions'] >= 2 and aggregate['clusters'][0]['sessions'] >= 2, aggregate
        # 2) Committed tool failures across two sessions route to Application/Sdk -> AutoHarnessOrchestrator
        # claims the cluster durably, stages a redacted work order (activated=false), and deduplicates on rerun.
        session3 = turn(home, port, "TRIGGER_TOOL_FAILURE 检查文件，联系 alice@example.com，密钥 sk-secret12345678")
        session4 = turn(home, port, "TRIGGER_TOOL_FAILURE 再次读取文件，联系 bob@example.com，密钥 sk-secret87654321")
        send_feedback(port, session3, 'session:' + session3, 'down', '[task-result] 读取失败')
        send_feedback(port, session4, 'session:' + session4, 'down', '[task-result] 同样读取失败')
        wait(lambda: status.exists() and json.loads(status.read_text()).get('intake', {}).get('dispatched', 0) >= 1)
        st = json.loads(status.read_text())
        assert st['intake']['dispatched'] >= 1, st['intake']
        assert b'PRIVATE_' not in status.read_bytes() and b'sk-secret12345678' not in status.read_bytes()
        orch = json.loads((root/'intake'/'orchestration.json').read_text())
        assert orch['activationGate'] == 'host-approval-required' and orch['extensionContract'] == 'agent-plugin.v1', orch
        assert len(orch['dispatched']) >= 1 and orch['dispatched'][0]['activated'] is False, orch
        assert orch['dispatched'][0]['stage'] == 'StagedForReview', orch['dispatched'][0]
        staged_path = Path(orch['dispatched'][0]['deliveryLocation'])
        assert staged_path.exists(), staged_path
        staged_raw = staged_path.read_text()
        assert '[redacted]' in staged_raw and 'sk-secret12345678' not in staged_raw and 'sk-secret87654321' not in staged_raw and 'alice@example.com' not in staged_raw and 'bob@example.com' not in staged_raw, staged_raw
        cluster_id = orch['dispatched'][0]['clusterId']
        assert (root/'clusters'/cluster_id/'claim.json').exists() and (root/'clusters'/cluster_id/'result.json').exists()
        # Trigger a second intake pass via an unrelated Environment-routed session and verify
        # durable per-cluster claim deduplication for the existing tool-failure cluster (no re-dispatch).
        send_feedback(port, session, 'session:' + session, 'down', '[service-stability] 再次慢')
        wait(lambda: json.loads((root/'intake'/'orchestration.json').read_text())['dispatched'][0]['stage'] == 'AlreadyProcessed')
        assert json.loads((root/'intake'/'orchestration.json').read_text())['dispatched'][0]['clusterId'] == cluster_id
        drafts_raw = (root/'intake'/'draft-tasks.json').read_text()
        assert '[redacted]' in drafts_raw and 'sk-secret12345678' not in drafts_raw and 'alice@example.com' not in drafts_raw, drafts_raw
        # 3) Desktop review & activation gate IPC (harness/overview & harness/review).
        ov = ipc_call(port, dict(method='harness/overview', requestId='hv-1'), 'harness/overview-result')
        assert ov['activationGate'] == 'host-approval-required' and ov['extensionContract'] == 'agent-plugin.v1', ov
        assert any(w['clusterId'] == cluster_id and w['status'] == 'StagedForReview' for w in ov['workOrders']), ov['workOrders']
        # Fail-closed activation when reason is blank or candidate evaluation is missing.
        denied_blank = ipc_call(port, dict(method='harness/review', requestId='hv-2', action='approve-activate',
                                           targetId='demo-bundle', versionHash='deadbeef', reason='   '),
                                'harness/overview-result')
        assert denied_blank.get('error') and '理由' in denied_blank['error'], denied_blank
        denied_missing = ipc_call(port, dict(method='harness/review', requestId='hv-3', action='approve-activate',
                                             targetId='demo-bundle', versionHash='deadbeef', reason='operator approved'),
                                  'harness/overview-result')
        assert denied_missing.get('error') and '候选记录' in denied_missing['error'], denied_missing
        # Explicit campaign launch recording: rejects non-git directory, records valid git repo without running paid models silently.
        camp_bad = ipc_call(port, dict(method='harness/review', requestId='hv-4a', action='launch-campaign',
                                       targetId=cluster_id, campaignKind='agentic-patch',
                                       reason='explicitly stage isolated repair', repositoryPath=str(home)),
                            'harness/overview-result')
        assert camp_bad.get('error') and 'Git' in camp_bad['error'], camp_bad
        repo_dir = home/'sample-repo'
        (repo_dir/'.git').mkdir(parents=True)
        camp = ipc_call(port, dict(method='harness/review', requestId='hv-4', action='launch-campaign',
                                   targetId=cluster_id, campaignKind='agentic-patch',
                                   reason='explicitly stage isolated repair', repositoryPath=str(repo_dir)),
                        'harness/overview-result')
        assert not camp.get('error') and len(camp['campaigns']) >= 1 and camp['campaigns'][0]['kind'] == 'agentic-patch', camp
        # Reject staged work order requires non-empty reason and persists redacted reason.
        rej_blank = ipc_call(port, dict(method='harness/review', requestId='hv-5', action='reject-work-order',
                                        targetId=cluster_id, reason=''), 'harness/overview-result')
        assert rej_blank.get('error'), rej_blank
        rej_ok = ipc_call(port, dict(method='harness/review', requestId='hv-6', action='reject-work-order',
                                     targetId=cluster_id, reason='duplicate issue sk-secret12345678'),
                          'harness/overview-result')
        assert not rej_ok.get('error'), rej_ok
        wo = next(w for w in rej_ok['workOrders'] if w['clusterId'] == cluster_id)
        assert wo['status'] == 'Rejected' and 'sk-secret12345678' not in (wo.get('reviewNote') or ''), wo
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
    print('PASS AgentHost IPC, usage, content exclusion, 0.3.0-alpha.4 orchestrator/claim-dedup/redaction, shutdown, recovery, damaged backup and opt-out')


if __name__ == '__main__':
    if not __debug__:
        raise RuntimeError('Assertions required')
    with tempfile.TemporaryDirectory() as tmp, http.server.ThreadingHTTPServer(('127.0.0.1', 0), Model) as server:
        threading.Thread(target=server.serve_forever, daemon=True).start()
        try:
            test(Path(tmp), server)
            with tempfile.TemporaryDirectory() as isolated:
                root = Path(isolated)
                with launch(root, server, False, policy='AskAlways') as port:
                    turn(root, port, 'CHECK_WRITE_ROUTE_DENY')
                    turn(root, port, 'CHECK_WRITE_ROUTE')
                    turn(root, port, 'CHECK_QUESTION_ROUTE')
                    turn(root, port, 'CHECK_QUESTION_ROUTE_CANCEL')
                    turn(root, port, 'CHECK_READ_RETRY')
                    turn(root, port, 'CHECK_LIVE_HANDOFF')
                    session = turn(root, port, 'CHECK_COMPACT')
                with launch(root, server, False) as port:
                    turn(root, port, 'AFTER_RESTART', reopen=session)
                    history = json.dumps(server.last_messages, ensure_ascii=False)
                    assert '已压缩' in history and 'LAST_MESSAGE' in history and 'MIDDLE_REMOVED' not in history
                    turn(root, port, 'CHECK_COMPACT', reopen=session)
                with launch(root, server, False) as port:
                    turn(root, port, 'AFTER_SECOND_RESTART', reopen=session)
                    history = json.dumps(server.last_messages, ensure_ascii=False)
                    assert history.count('已压缩') == 1 and 'MIDDLE_REMOVED' not in history
                snapshot, = root.rglob(session + '.compact.json')
                snapshot.write_text('{broken')
                with launch(root, server, False) as port:
                    turn(root, port, 'AFTER_CORRUPTION', reopen=session)
                    assert 'MIDDLE_REMOVED' in str(server.last_messages)
                print('PASS repeated manual compaction, restart and damaged snapshot fallback')
                (root/'.dougong-desktop/agent-presets.json').write_text(json.dumps({'activePresetId':'builtin-ptc'}))
                for name in ('a.txt', 'b.txt'):
                    (root/name).write_text(name)
                with launch(root, server, False, policy='AskAlways') as port:
                    turn(root, port, 'CHECK_PTC')
                print('PASS two turns of parallel PTC approval routing')
                print('PASS desktop approval, question routing, read retry and live handoff')
        finally:
            server.shutdown()
