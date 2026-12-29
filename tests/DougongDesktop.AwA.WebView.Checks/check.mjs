import { execFileSync } from 'node:child_process'
import { mkdtempSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'

const cwd = fileURLToPath(new URL('../../', import.meta.url))
const name = 'DougongDesktop.AwA.WebView.Checks'
const root = mkdtempSync(join(tmpdir(), 'dougong-webview-'))
const out = join(root, 'app')
const executable = join(out, name + (process.platform === 'win32' ? '.exe' : ''))
try {
  const publish = process.env.DOUGONG_AOT_CHECK === '1'
    ? ['-p:PublishAot=true', '--self-contained', 'true']
    : ['--self-contained', 'false']
  execFileSync('dotnet', ['publish', join('tests', name), '-c', 'Release', ...publish, '-o', out],
    { cwd, stdio: 'inherit' })
  execFileSync(process.execPath, [join('tests', name, 'run.mjs'), root, executable],
    { cwd, stdio: 'inherit', env: { ...process.env, WEBVIEW2_USER_DATA_FOLDER: join(root, 'profile') } })
} finally {
  // WebView2 can finish writing its profile after the probe exits. Re-enumerate
  // the entire tree on each retry so newly created files are also removed.
  for (let attempt = 0; ; attempt++) {
    try {
      rmSync(root, { recursive: true, force: true })
      break
    } catch (error) {
      if (attempt >= 30 || !['EBUSY', 'EPERM', 'ENOTEMPTY', 'EACCES'].includes(error.code)) throw error
      await new Promise(resolve => setTimeout(resolve, 500))
    }
  }
}
