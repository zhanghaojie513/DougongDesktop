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
  execFileSync('dotnet', ['publish', join('tests', name), '-c', 'Release', '--self-contained', 'false', '-o', out],
    { cwd, stdio: 'inherit' })
  execFileSync(process.execPath, [join('tests', name, 'run.mjs'), root, executable],
    { cwd, stdio: 'inherit', env: { ...process.env, WEBVIEW2_USER_DATA_FOLDER: join(root, 'profile') } })
} finally {
  rmSync(root, { recursive: true, force: true, maxRetries: 8, retryDelay: 250 })
}
