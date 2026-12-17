"""Read-only verification of the opt-in acceptance directories, never the main profile."""
from collections import Counter
from hashlib import sha256
import json
from pathlib import Path
import sys


def digest(data):
    return sha256(data).hexdigest().upper()


def verify(base):
    total, follow, commands = Counter(), Counter(), Counter()
    requests = calls = missing = 0
    for batch, count in enumerate([5,4,2,3],1):
        d=base/f'daily-{batch:02d}'
        profile = d/'.dougong-desktop'
        root = profile/'auto-harness'
        assert not (profile/'provider-config.json').is_symlink()
        state = json.loads((root/'status.json').read_text())
        assert state['state']=='stopped' and state['daily']['enabled'] and not state['daily']['replay']
        rows = [json.loads(x) for x in (d/'index.jsonl').read_text().splitlines()]
        assert count==len(rows)==len({r['id'] for r in rows})==state['turns']==len(list(root.glob('observations/*.json')))
        grades = Counter()
        for i,entry in enumerate(rows):
            assert entry['i']==i
            raw = (root/'observations'/(entry['id']+'.json')).read_bytes()
            assert raw==(root/'backups'/(entry['id']+'.'+digest(raw)+'.json')).read_bytes()
            row = json.loads(raw)
            assert row['id']==entry['id'] and row['sessionId']==digest(entry['sid'].encode())
            assert row['enumerationCompleted'] and not row['cancelled']
            assert entry['sid'].encode() not in raw
            feedback=row['daily']
            assert set(feedback) == {'check','verdict','followUp','toolCalls','toolFailures','retries',
                                     'truncations','usageComplete','writes','commandSuccesses','commandFailures'}
            grades[feedback['verdict']]+=1
            if feedback['followUp']!='none':
                assert i>0 and rows[i-1]['sid']==entry['sid']
                follow[feedback['followUp']]+=1
            calls+=feedback['toolCalls']
            requests+=len(row['modelRequests'])
            missing+=not feedback['usageComplete']
            commands.update({k:feedback[k] for k in ('writes','commandSuccesses','commandFailures')})
            if feedback['verdict']=='verified':
                events=[json.loads(l) for l in (profile/'sessions'/(entry['sid']+'.jsonl')).read_text().splitlines() if l.startswith('{')]
                turn=sum(x['sid']==entry['sid'] for x in rows[:i])
                intervals=[n for n,e in enumerate(events) if e['Kind']=='UserInput']+[len(events)]
                current=events[intervals[turn]:intervals[turn+1]]
                reply=[e['Payload']['text'] for e in current if e['Kind']=='ModelResponse'][-1].strip()
                expected={('daily-01',0):(d/'work/LICENSE').read_text().splitlines()[0],
                          ('daily-01',1):json.loads((d/'work/global.json').read_text())['sdk']['version']}
                if d.name=='daily-02': expected[(d.name,2)]=(d/'work/VERSION').read_text().strip()
                assert expected[(d.name,i)]==reply
        assert grades==state['daily']['verdicts'] and not list(root.glob('**/journal.json'))
        print(d.name,dict(grades))
        total.update(grades)
    assert total
    print('PASS',sum(total.values()),dict(total),dict(follow),dict(commands),'requests',requests,'tools',calls,'missing totals',missing)


if __name__=='__main__':
    if not __debug__:
        raise RuntimeError('Assertions required')
    verify(Path(sys.argv[1]))
