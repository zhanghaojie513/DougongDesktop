"""Verify a local chat quality backup and independently recompute promotion gates."""
import argparse
from decimal import Decimal
import hashlib
import tempfile
import shutil
import json
from pathlib import Path


def read(path):
    return json.loads(path.read_bytes(), parse_float=Decimal)


def audit(directory):
    manifest = read(directory/'manifest.json')
    assert __debug__
    assert manifest['hashes'] and set(manifest['hashes']) == {
        p.relative_to(directory).as_posix() for p in directory.rglob('*.json') if p != directory/'manifest.json'}
    assert not any(p.is_symlink() for p in directory.rglob('*'))
    for name, digest in manifest['hashes'].items():
        path = (directory/name).resolve()
        assert directory.resolve() in path.parents
        assert hashlib.sha256(path.read_bytes()).hexdigest().upper() == digest
    active = manifest['active']
    name = active['version']['name']
    assert name in ('chat-statistics','chat-word-count')
    assert read(directory/'store/active'/(name+'.json')) == active
    findings = []
    for file in sorted(directory.glob('store/runs/*/journal.json')):
        run = read(file)
        if run['stage'] != 'finished' or run['result']['outcome'] != 1:
            continue
        result = run['result']
        plan = run['plan']
        gates = plan['gates']
        assert (gates['minimumDevelopmentQualityGain'],gates['maximumDurationRatio'],gates['maximumTokenRatio']) == (
            Decimal('.05'),Decimal('1.5'),Decimal('1.25'))
        assert len(run['trials']) == result['taskExecutions'] == plan['maximumTaskExecutions'] == 24
        assert plan['maximumRounds'] == plan['repeats'] == 1
        assert result['knownTokens'] == run['tokens'] <= plan['maximumCampaignTokens'] == 3000000
        dev = {t['id'] for t in plan['developmentTasks']}
        hold = {t['id'] for t in plan['validationTasks']}
        assert not dev & hold and len(dev)==10 and len(hold)==2 and hold==set(plan['validationEvidenceIds'])
        for group in ('original','candidate'):
            version = result[group]
            path = directory/'store/versions'/name/version['contentHash']/'bundle.json'
            assert hashlib.sha256(path.read_bytes()).hexdigest().upper() == version['contentHash']
        arms = {'original':{},'candidate':{}}
        tokens = 0
        for trial in run['trials']:
            arm = 'original' if trial['version']==result['original'] else 'candidate'
            assert trial['version']==result[arm] and trial['taskId'] not in arms[arm]
            row = trial['result']
            assert row['completed'] and row['evidenceId']==trial['id']
            assert row['passed']==all(c['passed'] for c in row['checks'])
            assert row['metrics']['quality']==int(row['passed'])
            assert row['metrics']['elapsedSeconds']<=420
            amount = row['metrics']['usage']['tokens']
            proof = row['executionEvidence']
            assert not proof['truncated'] and proof['requests']>0
            assert proof['requests']==len(proof['bills'])<=12 and sum(proof['bills'])==amount
            tokens += amount
            arms[arm][trial['taskId']] = row
        assert tokens==run['tokens']
        old,new = arms['original'],arms['candidate']
        assert old.keys()==new.keys()==(dev|hold)
        groups = {}
        for split,ids,gain in [('development',dev,Decimal('.05')),('holdout',hold,0)]:
            def summary(arm):
                return dict(passed=sum(arm[i]['passed'] for i in ids),
                            tokens=sum(arm[i]['metrics']['usage']['tokens'] for i in ids),
                            seconds=sum(arm[i]['metrics']['elapsedSeconds'] for i in ids))
            a,b = summary(old),summary(new)
            assert b['passed']-a['passed']>=gain*len(ids)
            assert b['tokens']<=a['tokens']*Decimal('1.25') and b['seconds']<=a['seconds']*Decimal('1.5')
            for i in ids:
                def checks(x):
                    return {c['name'] for c in x[i]['checks'] if c['passed']}
                assert checks(old)<=checks(new)
            groups[split]=dict(original=a,candidate=b)
        if active['reason']=='Chat quality '+run['id']:
            assert active['version']==result['candidate'] and active['previousVersion']==result['original']
        findings.append(dict(run=run['id'],groups=groups))
    if manifest['reason']=='promoted':
        assert any(active['reason']=='Chat quality '+r['run'] for r in findings)
    if manifest['reason']=='rollback':
        record=read(directory/'decisions'/('rollback-'+str(active['revision']-1)+'.json'))
        assert record['restored']==active and active['version']==record['current']['previousVersion']
        assert len(record['window'])==10 and record['window'].count(False)>=3
    return dict(reason=manifest['reason'],revision=active['revision'],verifiedRuns=findings)


def restore(directory, target):
    """Restore an offline copy only. Never replace a running profile."""
    if not __debug__:
        raise RuntimeError('Assertions required')
    if target.exists() or target.is_symlink():
        raise FileExistsError(target)
    audit(directory)
    target.parent.mkdir(parents=True,exist_ok=True)
    with tempfile.TemporaryDirectory(dir=target.parent) as temp:
        stage=Path(temp)/'restored'
        shutil.copytree(directory,stage,symlinks=True)
        result=audit(stage)
        (stage/'manifest.json').unlink()
        stage.rename(target)
    return result


if __name__=='__main__':
    if not __debug__:
        raise RuntimeError('Assertions required')
    parser=argparse.ArgumentParser()
    parser.add_argument('directory',type=Path)
    parser.add_argument('--restore-to',type=Path)
    args=parser.parse_args()
    result=restore(args.directory,args.restore_to) if args.restore_to else audit(args.directory)
    print(json.dumps(result,default=str,indent=2))
