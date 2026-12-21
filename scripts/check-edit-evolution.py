"""Offline desktop routing test, using the published SDK."""
import hashlib
import http.server
import json
import os
from pathlib import Path
import runpy
import tempfile
import threading
from unittest.mock import patch

helpers = runpy.run_path(str(Path(__file__).with_name('check-agenthost-harness.py')))
launch, turn, wait = [helpers[name] for name in ('launch','turn','wait')]


class Model(helpers['Model']):
    requests = 0

    def do_POST(self):
        Model.requests += 1
        super().do_POST()


def test(home, server, mode):
    manifest = home/'manifest.json'
    case = dict(File='Example.cs', Line=1, Instruction='Rename x to y.', Source='int x;',
                ReviewLine='int y;', ExpectedSha256=hashlib.sha256(b'int y;').hexdigest())
    manifest.write_text(json.dumps([case]) if mode != 'invalid' else '[]')
    env = dict(DOUGONG_EDIT_MANIFEST='' if mode == 'off' else str(manifest),
               DOUGONG_CHAT_QUALITY='1')
    env.update(DOUGONG_PROJECT_AUTHOR='', DOUGONG_PROJECT_REQUIRE_OPEN='', DOUGONG_PROJECT_REPAIR='',
               DOUGONG_PROJECT_RECEIPTS='', DOUGONG_PROJECT_REQUIRE_GRAPH='', DOUGONG_PROJECT_RECOVERY_HISTORY='', DOUGONG_PROJECT_WITNESSES='', DOUGONG_PROJECT_TOOL_HISTORY='', DOUGONG_PROJECT_MANIFEST='', DOUGONG_PROJECT_TRANSFER='', DOUGONG_PROJECT_HISTORY='',
               DOUGONG_PROJECT_SYNTHESIS='1' if mode=='synthesis' else '')
    if mode in ('author','invalid-author','disabled-author'):
        manifest.write_text(json.dumps([dict(Id='first',Requirement='Add one.',
            Examples=[dict(Module='plus.js',Input=1,Expected=2)])]))
        env['DOUGONG_PROJECT_AUTHOR']=str(manifest)
        if mode!='invalid-author':env['DOUGONG_EDIT_MANIFEST']=''
        if mode=='disabled-author':env['DOUGONG_CHAT_QUALITY']='0'
    if mode in ('projects','both','synthesis','invalid-tools','invalid-links','invalid-graph','invalid-recovery','invalid-pin','invalid-open'):
        probe = dict(Module='left.js',Input=1,Expected=2)
        project = dict(Id='test-case',Requirement='Compute values',
                       Files={'left.js':'function left(x){return x}', 'right.js':'function right(x){return x}'},
                       Examples=[probe],Tests=[dict(probe,Input=2),dict(probe,Module='right.js')])
        if mode=='synthesis':
            history=home/'history.json'
            history.write_text('[]')
            env['DOUGONG_PROJECT_HISTORY']=str(history)
            project['Files']['left.js']='function left(a){return a.reduce((s,v)=>s+v,0)}'
            project['Examples']=[dict(Module='left.js',Input=x[:i],Expected=sum(x[:i]))
                                 for x in [[6,-3,11,-2,1,-19,5],[3,2,-5,-24,33,0,-4]] for i in range(1,8)]
        manifest.write_text(json.dumps([project]))
        env['DOUGONG_PROJECT_MANIFEST']=str(manifest)
        if mode=='invalid-graph':
            env['DOUGONG_PROJECT_REQUIRE_GRAPH']='1'
        if mode=='invalid-pin':
            env['DOUGONG_INDEPENDENT_SHA256']='0'*64
        if mode=='invalid-open':
            env['DOUGONG_PROJECT_REQUIRE_OPEN']='1'
        if mode=='invalid-recovery':
            recovery=home/'recovery.json'
            recovery.write_text('[]')
            env['DOUGONG_PROJECT_RECOVERY_HISTORY']=str(recovery)
        if mode=='invalid-links':
            links=home/'links.json'
            links.write_text('[]')
            env['DOUGONG_PROJECT_WITNESSES']=str(links)
        if mode=='invalid-tools':
            traces=home/'tools.json'
            traces.write_text('[]')
            env['DOUGONG_PROJECT_TOOL_HISTORY']=str(traces)
        if mode in ('projects','synthesis','invalid-tools','invalid-links','invalid-graph','invalid-recovery','invalid-pin','invalid-open'):
            env['DOUGONG_EDIT_MANIFEST']=''
    with patch.dict(os.environ, env), launch(home, server) as port:
        label='Unknown.cs' if mode=='on' else 'Example.cs'
        if 'author' in mode:label='@author/'+('unknown' if mode=='author' else 'first')
        turn(home,port,'开发验收：'+label)
        root = home/'auto-harness'
        status = root/'status.json'
        wait(lambda: status.exists() and json.loads(status.read_text())['turns'] == 1)
        data = json.loads(status.read_text())
        assert data['daily']['editReplay'] == (mode in ('on','projects','synthesis','author'))
        assert ('author-verifier' in data['promotionScope']) == (mode=='author')
        assert ('code-edit' in data['promotionScope']) == (mode == 'on')
        assert ('code-project' in data['promotionScope']) == (mode in ('projects','synthesis'))
        assert Model.requests == 0 and not list(root.glob('service/*/feedback/*.json'))


if __name__ == '__main__':
    if not __debug__:
        raise RuntimeError('Assertions required')
    with http.server.ThreadingHTTPServer(('127.0.0.1',0), Model) as server:
        threading.Thread(target=server.serve_forever,daemon=True).start()
        try:
            for mode in ['author','invalid-author','disabled-author','off','invalid','on','both','projects','synthesis','invalid-tools','invalid-links','invalid-graph','invalid-recovery','invalid-pin','invalid-open']:
                with tempfile.TemporaryDirectory() as tmp:
                    test(Path(tmp),server,mode)
        finally:
            server.shutdown()
    print('PASS disabled, invalid and unknown edit requests stayed local')
