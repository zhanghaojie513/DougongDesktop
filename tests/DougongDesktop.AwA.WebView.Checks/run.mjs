import { createServer } from 'node:http'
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
// A loopback-only page deliberately leaves its response open until the native Stop call.
let slowStarted = false
let slowStopped = false
const browser = createServer((req, res) => {
  res.setHeader('Cache-Control', 'no-store')
  if (req.url === '/slow') {
    slowStarted = true
    res.on('close', () => { slowStopped = true })
    return
  }
  if (req.url === '/redirect') {
    if (!slowStopped) return res.end('Stop did not close the slow page')
    res.writeHead(302, { Location: '/ready' })
    return res.end()
  }
  res.setHeader('Content-Type', 'text/html; charset=utf-8')
  res.end('<title>' + (req.url === '/ready' ? 'Dock Ready' : 'Dock Next') + '</title><main>正文渲染测试 ABC 123</main>')
})
browser.listen(0, '127.0.0.1')
await once(browser, 'listening')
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
  app = spawn(executable, [host, 'http://127.0.0.1:' + browser.address().port], { stdio: 'inherit' })
  const [code] = await once(app, 'exit')
  if (!code && (!slowStarted || !slowStopped)) throw new Error('Slow page did not start and close')
  process.exitCode = code ?? 1
} finally {
  browser.close()
  browser.closeAllConnections()
  clearTimeout(timeout)
  server.kill()
}
