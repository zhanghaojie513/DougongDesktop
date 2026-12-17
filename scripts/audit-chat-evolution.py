"""Recompute the frozen desktop acceptance from Git, independent of SDK grades."""
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys
import zipfile


def read(path):
    return json.loads(path.read_text())


def digest(data):
    return hashlib.sha256(data if isinstance(data,bytes) else data.encode()).hexdigest().upper()


def audit(root):
    log = subprocess.check_output(['git','log','-110','--pretty=%H%x09%s','6653359'],
                                  cwd=Path(__file__).resolve().parents[1],text=True)
    rows = [h+'\t'+kind+':' for h,kind in re.findall(r'^([0-9a-f]{40})\t([a-z]+)(?:\([^)]*\))?!?:',log,re.M)]
    assert len(rows) == len(set(r[:7] for r in rows)) == 110 and rows == read(root/'frozen.json')
    profile = root/'.dougong-desktop'
    contract, = (profile/'auto-harness/service').glob('*/contract.json')
    folder = contract.parent
    index = [json.loads(line) for line in (root/'index.jsonl').read_text().splitlines()]
    assert [x['i'] for x in index] == list(range(22)) and len(set(x['sid'] for x in index)) == 22
    expected, ids = {}, []
    feedback = {x['id']:x for x in map(read,folder.glob('feedback/*.json'))}
    assert len(feedback) == 20
    for i,entry in enumerate(index):
        batch = rows[i*5:i*5+5]
        key = digest('\n'.join(sorted(x[:7] for x in batch)))
        uid = digest(key)
        ids.append(uid)
        answer = dict(Added=[],Fixed=[],Changed=[])
        for row in batch:
            answer[{'feat:':'Added','fix:':'Fixed'}.get(row.split()[1],'Changed')].append(row[:7])
        expected[uid] = answer
        record = read(folder/'examples'/(uid+'.json'))
        assert record['reserved'] == (i<2) and record['example']['prompt'].splitlines()[1:] == batch
        assert json.loads(record['example']['reference']) == answer
        history = [json.loads(x) for x in (profile/'sessions'/(entry['sid']+'.jsonl')).read_text().splitlines() if x.startswith('{')]
        assert history[0]['Payload'].splitlines()[1:] == batch and history[-1]['Payload']['outcome'] == 'Completed'
        if i < 2:
            assert uid not in feedback
            continue
        event = feedback[uid]
        assert event['binding']['sessionId'] == digest(entry['sid'])
        assert event['binding']['activationRevision'] == (2 if i>=12 else 1)
        assert event['score']['completed'] and event['score']['metrics']['usage']['tokens'] > 0
        if i >= 12:
            reply, = [x['Payload']['text'] for x in history if x['Kind']=='ModelResponse']
            assert event['score']['passed'] and json.loads(reply) == answer
    path, = folder.glob('store/runs/*/journal.json')
    j = read(path)
    a = read(folder/'store/active/changelog.json')
    assert j['stage']=='finished' and len(j['trials'])==24 and a['revision']==2
    assert j['plan']['evaluatorId']==read(contract)['digest'] and j['tokens']<=3000000
    for name,group in [('development',ids[2:12]),('validation',ids[:2])]:
        assert set(group)=={x['id'] for x in j['plan'][name+'Tasks']}
        scores = []
        for version in [a['previousVersion'],a['version']]:
            trials = [x for x in j['trials'] if x['taskId'] in group and x['version']==version]
            assert sorted(group)==sorted(x['taskId'] for x in trials)
            passed, elapsed, tokens = 0,0,0
            for trial in trials:
                result = trial['result']
                execution = read(folder/'executions'/(trial['id']+'.json'))
                assert execution['score']==result and result['completed']
                try:
                    ok = json.loads(execution['output'])==expected[trial['taskId']]
                except ValueError:
                    ok = False
                assert ok == result['passed']
                passed += ok
                elapsed += result['metrics']['elapsedSeconds']
                tokens += result['metrics']['usage']['tokens']
            scores.append((passed,elapsed,tokens))
        old,new = scores
        assert new[0]==len(group) and new[0]-old[0]>=(.05*len(group) if name=='development' else 0)
        assert 0<new[1]<=1.5*old[1] and 0<new[2]<=1.25*old[2]
        print(name,scores,'time %.3fx tokens %.3fx' % (new[1]/old[1],new[2]/old[2]))
    delivery = folder/'delivery'/j['id']
    receipt = read(delivery/'receipt.json')
    assert receipt['runId']==j['id'] and receipt['version']==a['version']
    assert digest((delivery/'harness.zip').read_bytes())==receipt['hash']
    backup = folder.parent/'backups'/folder.name/('2-'+j['id']+'.zip')
    assert digest(backup.read_bytes())==Path(str(backup)+'.sha256').read_text()
    with zipfile.ZipFile(backup) as z:
        assert z.testzip() is None and json.loads(z.read('store/active/changelog.json'))==a
    print('PASS',j['id'],'revision 2, 10/10 post-restart answers, package and backup verified')


if __name__=='__main__':
    if not __debug__:
        raise RuntimeError('Assertions required')
    audit(Path(sys.argv[1]))
