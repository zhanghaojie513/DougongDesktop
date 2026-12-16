import { spawn } from 'node:child_process'
import { once } from 'node:events'
import { mkdirSync, writeFileSync, copyFileSync } from 'node:fs'
import { join } from 'node:path'
import { createInterface } from 'node:readline'

const [root, executable] = process.argv.slice(2)
const packageDir = join(root, 'fixture')
const patchPath = join(packageDir, 'cordis.patch.yml')
mkdirSync(join(packageDir, 'lib'), { recursive: true })
writeFileSync(join(packageDir, 'package.json'), JSON.stringify({
  name: 'webview-check', version: '1.0.0', dsh: { client: true, bundle: { patch: './cordis.patch.yml' } }
}))
writeFileSync(patchPath, '[]\n')
copyFileSync(new URL('client.js', import.meta.url), join(packageDir, 'lib', 'client.js'))
const server = spawn(process.execPath, ['src/DougongDesktop.AgentHost/dsh-sidecar/index.mjs'], {
  stdio: ['pipe', 'pipe', 'inherit']
})
let app
const timeout = setTimeout(() => {
  console.error('DSH WebView check timed out')
  app?.kill('SIGKILL')
  server.kill('SIGKILL')
}, 45000)
try {
  const lines = createInterface({ input: server.stdout })
  server.stdin.write(JSON.stringify({ id: 'load', method: 'host/reload', params: {
    profileDir: root, workspace: root, sessionsDir: join(root, 'sessions'),
    bundles: [{ name: 'webview-check', packageDir, patchPath }]
  } }) + '\n')
  let host
  for await (const line of lines) {
    const reply = JSON.parse(line)
    if (reply.id !== 'load') continue
    if (reply.error) throw new Error(reply.error)
    host = reply.result.clientHostUrl
    break
  }
  if (!host) throw new Error('No Sidecar web host')
  app = spawn(executable, [host], { stdio: 'inherit' })
  const [code] = await once(app, 'exit')
  process.exitCode = code ?? 1
} finally {
  clearTimeout(timeout)
  server.kill()
}
