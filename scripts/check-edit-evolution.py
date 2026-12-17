"""Offline desktop routing test, built with stage-daily-sdk.sh."""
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
    env.update(DOUGONG_PROJECT_MANIFEST='', DOUGONG_PROJECT_TRANSFER='')
    if mode in ('projects','both'):
        probe = dict(Module='left.js',Input=1,Expected=2)
        project = dict(Id='test-case',Requirement='Compute values',
                       Files={'left.js':'function left(x){return x}', 'right.js':'function right(x){return x}'},
                       Examples=[probe],Tests=[dict(probe,Input=2),dict(probe,Module='right.js')])
        manifest.write_text(json.dumps([project]))
        env['DOUGONG_PROJECT_MANIFEST']=str(manifest)
        if mode=='projects':
            env['DOUGONG_EDIT_MANIFEST']=''
    with patch.dict(os.environ, env), launch(home, server) as port:
        turn(home,port,'开发验收：'+('Unknown.cs' if mode == 'on' else 'Example.cs'))
        root = home/'auto-harness'
        status = root/'status.json'
        wait(lambda: status.exists() and json.loads(status.read_text())['turns'] == 1)
        data = json.loads(status.read_text())
        assert data['daily']['editReplay'] == (mode in ('on','projects'))
        assert ('code-edit' in data['promotionScope']) == (mode == 'on')
        assert ('code-project' in data['promotionScope']) == (mode == 'projects')
        assert Model.requests == 0 and not list(root.glob('service/*/feedback/*.json'))


if __name__ == '__main__':
    if not __debug__:
        raise RuntimeError('Assertions required')
    with http.server.ThreadingHTTPServer(('127.0.0.1',0), Model) as server:
        threading.Thread(target=server.serve_forever,daemon=True).start()
        try:
            for mode in ['off','invalid','on','both','projects']:
                with tempfile.TemporaryDirectory() as tmp:
                    test(Path(tmp),server,mode)
        finally:
            server.shutdown()
    print('PASS disabled, invalid and unknown edit requests stayed local')
