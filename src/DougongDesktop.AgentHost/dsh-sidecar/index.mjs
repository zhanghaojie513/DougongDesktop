#!/usr/bin/env node
/**
 * Dougong Desktop — DSH Cordis Plugin Sidecar Host (L2)
 *
 * Runs installed DSH bundles in an isolated Node 20+ subprocess and bridges their
 * Cordis 4 Host contributions:
 *   - Core Cordis Context: ctx.get, ctx.inject, ctx.provide, ctx.on/emit, ctx.effect, ctx.plugin, ctx.fiber, ctx.logger
 *   - Tooling & Agent: ctx.tools, ctx.skills, ctx.systemPrompt (register + section/getSectionOrder), ctx.commands
 *   - Session & Projection: ctx.sessionProjections (full SessionProjectionRegistry), ctx.sessions,
 *     ctx.sessionPersistence, ctx.sessionQuery, ctx.sessionProjectionCache
 *   - HTTP & Storage: ctx.connection (connection.fetch.register + route/invoke RPC), ctx.storageDomain
 *   - Environment: ctx.workingDirectory, ctx.workspaceRegistry, ctx.dshHomePath, ctx.profileContext,
 *     ctx.fs, ctx.shell, ctx.subprocess, ctx.settings, ctx.appReady, ctx.appExit
 *
 * Zero external runtime dependencies: parses cordis.patch.yml cleanly and supports
 * function plugins (export function apply), object plugins (export default { apply }),
 * and class Service plugins while honestly classifying pure Web-DOM UI / missing-service rows.
 */

import fs from 'node:fs'
import http from 'node:http'
import path from 'node:path'
import readline from 'node:readline'
import { execFile } from 'node:child_process'
import { createRequire } from 'node:module'
import { fileURLToPath, pathToFileURL } from 'node:url'

const __sidecarDir = path.dirname(fileURLToPath(import.meta.url))
const __clientHostDir = path.join(__sidecarDir, 'client-host')
let httpServer = null
let httpBaseUrl = ''
let cachedVendorBundle = null

const WEB_UI_SERVICES = new Set([
  'slots', 'uiConversation', 'uiSession', 'uiWorkspace', 'uiResponsive',
  'sidebarRight', 'sidebarRightTabs', 'configForms', 'commandUi', 'remote',
  'remoteAccess', 'resources', 'locale',
])

const SUPPORTED_SERVICES = new Set([
  'tools', 'skills', 'systemPrompt', 'commands', 'workingDirectory', 'fs', 'shell', 'logger',
  'sessionProjections', 'sessions', 'sessionPersistence', 'sessionQuery', 'sessionProjectionCache',
  'connection', 'webServer', 'storageDomain', 'dshHomePath', 'profileContext', 'workspaceRegistry',
  'subprocess', 'settings', 'appReady', 'appExit',
])

const SYSTEM_PROMPT_SECTION_ORDERS = {
  HARNESS_IDENTITY: 100,
  BASE_INSTRUCTIONS: 150,
  TOOL_GUIDANCE: 200,
  ENVIRONMENT: 300,
  WORKSPACE: 350,
  SKILLS: 400,
  MEMORY: 500,
  USER_INSTRUCTIONS: 700,
  DEPLOYMENT_PERSONA_SUFFIX: 900,
}

/** Active state for currently loaded bundles */
let state = createEmptyState()
let reverseReqSeq = 0
const pendingReverse = new Map()
const inflightCalls = new Map()

function createEmptyState() {
  return {
    profileDir: '',
    sessionsDir: '',
    workspace: process.cwd(),
    disposers: [],
    eventListeners: new Map(),   // event -> Set<fn>
    services: new Map(),         // serviceName -> value
    deferredInjects: [],         // { deps, cb, ctx, invoked }
    tools: new Map(),            // name -> { name, description, inputSchema, execute, render, bundle }
    skillProviders: [],          // { bundle, provider }
    skillCatalog: [],            // { name, description, provider, bundle, userInvocable, modelInvocable, candidate, providerObj }
    promptProviders: [],         // { bundle, name, order, fn }
    commands: new Map(),         // name -> { name, description, execute, bundle }
    projections: new Map(),      // key -> { def, bundle, cells: Map<sessionId, cell> }
    routes: new Map(),           // path -> { path, methods, fetch, bundle }
    webRoutes: [],               // { kind: 'prefix'|'exact', path, handler(req,res), bundle }
    bundleDirs: new Map(),       // bundleName -> packageDir
    sessionsCache: new Map(),    // sessionId -> { mtimeMs, session }
    projectionCacheMem: new Map(),
    bundles: [],                 // report per bundle
  }
}

function sendFrame(obj) {
  process.stdout.write(JSON.stringify(obj) + '\n')
}

function sendLog(level, plugin, message) {
  sendFrame({ event: 'host/log', level, plugin, message: String(message ?? '') })
}

function callHostReverse(method, params, timeoutMs = 60000) {
  return new Promise((resolve, reject) => {
    const id = `rev-${++reverseReqSeq}`
    const timer = setTimeout(() => {
      pendingReverse.delete(id)
      reject(new Error(`Host reverse RPC '${method}' timed out after ${timeoutMs}ms`))
    }, timeoutMs)
    pendingReverse.set(id, { resolve, reject, timer })
    sendFrame({ id, reverse: true, method, params })
  })
}

function readJsonClean(filePath) {
  const raw = fs.readFileSync(filePath, 'utf8').replace(/^\uFEFF/, '')
  return JSON.parse(raw)
}

function toDisposer(val) {
  if (typeof val === 'function') return val
  if (val && typeof val[Symbol.dispose] === 'function') return () => val[Symbol.dispose]()
  if (val && typeof val.dispose === 'function') return () => val.dispose()
  return () => {}
}

/**
 * Lightweight parser for DSH cordis.patch.yml files:
 * extracts rows under `- insert:` / `config:` blocks with id, name, disabled, and flat config values.
 */
function parseCordisPatchYaml(yamlText) {
  const rows = []
  const lines = yamlText.split(/\r?\n/)
  let cur = null
  let inConfig = false
  let configIndent = -1

  function flush() {
    if (cur && cur.id && cur.name && cur.name !== 'cordis:group') {
      rows.push(cur)
    }
    cur = null
    inConfig = false
    configIndent = -1
  }

  for (const raw of lines) {
    const trimmed = raw.trim()
    if (!trimmed || trimmed.startsWith('#')) continue
    const indent = raw.search(/\S/)

    if (inConfig && indent <= configIndent && !trimmed.startsWith('-')) {
      inConfig = false
    }

    const idMatch = trimmed.match(/^(?:-\s+)?id:\s*['"]?([^'"]+)['"]?$/)
    if (idMatch) {
      flush()
      cur = { id: idMatch[1].trim(), name: '', disabled: false, config: {} }
      continue
    }

    if (!cur) continue

    const nameMatch = trimmed.match(/^(?:-\s+)?name:\s*['"]?([^'"]+)['"]?$/)
    if (nameMatch && !inConfig) {
      cur.name = nameMatch[1].trim()
      continue
    }

    const disMatch = trimmed.match(/^disabled:\s*(true|false)$/i)
    if (disMatch && !inConfig) {
      cur.disabled = disMatch[1].toLowerCase() === 'true'
      continue
    }

    if (trimmed === 'config:') {
      inConfig = true
      configIndent = indent
      continue
    }

    if (inConfig && !trimmed.startsWith('-')) {
      const kv = trimmed.match(/^([A-Za-z0-9_.-]+):\s*(.*)$/)
      if (kv) {
        const key = kv[1]
        const rawVal = kv[2].trim()
        cur.config[key] = parseYamlScalar(rawVal)
      }
    }
  }
  flush()
  return rows
}

function parseYamlScalar(raw) {
  if (!raw) return ''
  if ((raw.startsWith('"') && raw.endsWith('"')) || (raw.startsWith("'") && raw.endsWith("'")))
    return raw.slice(1, -1)
  if (raw === 'true') return true
  if (raw === 'false') return false
  if (raw === 'null') return null
  if (/^-?\d+(\.\d+)?$/.test(raw)) return Number(raw)
  return raw
}

/** Normalize DSH defineTool parameters object into standard JSON Schema. */
function normalizeToolSchema(def) {
  if (def.inputSchema && typeof def.inputSchema === 'object') return def.inputSchema
  if (def.parameters && typeof def.parameters === 'object') {
    if (def.parameters.type === 'object' && def.parameters.properties) return def.parameters
    const properties = {}
    const required = []
    for (const [k, v] of Object.entries(def.parameters)) {
      if (!v || typeof v !== 'object') continue
      const copy = { ...v }
      if (copy.required === true) {
        required.push(k)
        delete copy.required
      }
      if (!copy.type) copy.type = 'string'
      properties[k] = copy
    }
    const schema = { type: 'object', properties }
    if (required.length > 0) schema.required = required
    return schema
  }
  return { type: 'object', properties: {} }
}

/** Extract required inject list from any Cordis plugin export shape. */
function extractInjectList(mod, pluginTarget) {
  const raw = pluginTarget?.inject ?? mod?.inject
  if (!raw) return []
  if (Array.isArray(raw)) return raw.filter(x => typeof x === 'string')
  if (typeof raw === 'object') {
    if (Array.isArray(raw.required)) return raw.required.filter(x => typeof x === 'string')
    return Object.entries(raw)
      .filter(([, v]) => v === true || (v && typeof v === 'object' && v.required !== false))
      .map(([k]) => k)
  }
  return []
}

function normalizeInjectDeps(deps) {
  if (!deps) return []
  if (Array.isArray(deps)) return deps.filter(x => typeof x === 'string')
  if (typeof deps === 'object') {
    if (Array.isArray(deps.required)) return deps.required.filter(x => typeof x === 'string')
    return Object.entries(deps)
      .filter(([, v]) => v === true || (v && typeof v === 'object' && v.required !== false))
      .map(([k]) => k)
  }
  return []
}

/**
 * Load Dougong Desktop persisted JSONL sessions as DSH-compatible Session objects
 * so plugins like dsh-context can fold real session logs on demand.
 */
function loadDougongSession(sessionsDir, sessionId, cache) {
  if (!sessionsDir || !sessionId) return undefined
  const safeId = path.basename(sessionId)
  const filePath = path.join(sessionsDir, `${safeId}.jsonl`)
  if (!fs.existsSync(filePath)) return undefined
  try {
    const stat = fs.statSync(filePath)
    const cached = cache.get(safeId)
    if (cached && cached.mtimeMs === stat.mtimeMs) return cached.session

    const lines = fs.readFileSync(filePath, 'utf8').split(/\r?\n/).filter(Boolean)
    const events = []
    let createdAt = Math.floor(stat.birthtimeMs || stat.mtimeMs)
    let title = safeId
    let cwd = ''

    let seq = 0
    const baseTime = Math.floor(stat.birthtimeMs || stat.mtimeMs)
    for (const line of lines) {
      if (line.startsWith('#')) continue
      let rec
      try { rec = JSON.parse(line) } catch { continue }
      const ts = typeof rec.timestamp === 'number'
        ? rec.timestamp
        : typeof rec.createdAt === 'number'
          ? rec.createdAt
          : baseTime + seq * 1000
      if (seq === 0 && typeof ts === 'number') createdAt = ts
      if (typeof rec.title === 'string' && rec.title) title = rec.title
      if (typeof rec.workspace === 'string' && rec.workspace) cwd = rec.workspace

      // Dougong Desktop native JSONL format: { Sequence, Kind, Payload }
      const kind = rec.Kind || rec.kind
      const payload = rec.Payload ?? rec.payload
      if (kind === 'UserInput') {
        const text = typeof payload === 'string' ? payload : (payload?.text ?? JSON.stringify(payload ?? ''))
        if (title === safeId && text) title = text.replace(/\s+/g, ' ').slice(0, 48)
        events.push({
          seq,
          time: ts,
          type: 'user/message',
          payload: { content: [{ type: 'text', text }] },
        })
        seq++
      } else if (kind === 'ModelResponse') {
        const text = typeof payload === 'string' ? payload : (payload?.text ?? '')
        const reasoning = typeof payload?.reasoning === 'string' ? payload.reasoning : ''
        const calls = Array.isArray(payload?.calls) ? payload.calls : []
        events.push({ seq, time: ts, type: 'step/start', payload: {} })
        seq++
        const contentBlocks = []
        if (reasoning) contentBlocks.push({ type: 'thinking', thinking: reasoning })
        if (text) contentBlocks.push({ type: 'text', text })
        for (const c of calls) {
          contentBlocks.push({
            type: 'tool-call',
            id: c.id || `call-${seq}`,
            name: c.name || 'tool',
            input: c.arguments ?? c.input ?? {},
          })
        }
        events.push({
          seq,
          time: ts + 200,
          type: 'assistant/message',
          payload: { content: contentBlocks, reasoning },
        })
        seq++
        events.push({ seq, time: ts + 400, type: 'step/end', payload: {} })
        seq++
      } else if (kind === 'ToolResult' || kind === 'ToolCompleted') {
        const text = typeof payload === 'string'
          ? payload
          : (payload?.output ?? payload?.result ?? JSON.stringify(payload ?? ''))
        events.push({
          seq,
          time: ts,
          type: 'tool/result',
          payload: {
            callId: payload?.callId || payload?.invocationId || `call-${seq}`,
            name: payload?.toolName || payload?.name || 'tool',
            content: [{ type: 'text', text: String(text) }],
          },
        })
        seq++
      } else if (rec.type === 'message' || rec.role) {
        const role = rec.role || rec.message?.role || 'user'
        const content = rec.content ?? rec.text ?? rec.message?.content ?? ''
        const text = typeof content === 'string' ? content : JSON.stringify(content)
        events.push({
          seq,
          time: ts,
          type: role === 'assistant' ? 'assistant/message' : 'user/message',
          payload: { content: [{ type: 'text', text }] },
        })
        seq++
      } else if (rec.type) {
        events.push({ seq, time: ts, ...rec })
        seq++
      }
    }

    const header = {
      id: safeId,
      createdAt,
      updatedAt: Math.floor(stat.mtimeMs),
      title,
      cwd,
      inheritedEventCount: 0,
    }
    const session = {
      id: safeId,
      header,
      events,
      cursor: events.length - 1,
      length: events.length,
      snapshot: () => ({ header, events }),
      readEvents: (fromSeq = 0) => events.slice(Math.max(0, fromSeq)),
      onEvent: () => () => {},
    }
    cache.set(safeId, { mtimeMs: stat.mtimeMs, session })
    return session
  } catch {
    return undefined
  }
}

function listDougongSessions(sessionsDir, cache) {
  if (!sessionsDir || !fs.existsSync(sessionsDir)) return []
  try {
    const files = fs.readdirSync(sessionsDir).filter(f => f.endsWith('.jsonl'))
    const out = []
    for (const f of files) {
      const id = f.slice(0, -'.jsonl'.length)
      const s = loadDougongSession(sessionsDir, id, cache)
      if (s) out.push(s)
    }
    return out
  } catch {
    return []
  }
}

/**
 * Create shared DSH Cordis kernel services for a runtime generation.
 */
function createKernelServices(runtimeState) {
  const changeListeners = new Set()
  const eventChangeListeners = new Set()
  const sessionObservers = new Map() // sessionId -> Set<fn>

  function resolveSessionObj(sessionOrId) {
    if (!sessionOrId) return undefined
    if (typeof sessionOrId === 'string') {
      return loadDougongSession(runtimeState.sessionsDir, sessionOrId, runtimeState.sessionsCache)
    }
    if (typeof sessionOrId === 'object') return sessionOrId
    return undefined
  }

  function foldUnitForSession(entry, session) {
    const def = entry.def
    const sessionId = session?.id ?? session?.header?.id ?? '__ephemeral__'
    const events = Array.isArray(session?.events) ? session.events : []
    const header = session?.header ?? { id: sessionId, createdAt: Date.now(), cwd: runtimeState.workspace }
    const inherited = typeof header.inheritedEventCount === 'number' ? header.inheritedEventCount : 0

    let cell = entry.cells.get(sessionId)
    if (!cell) {
      cell = { state: def.init(header, inherited), observedSeq: -1 }
      entry.cells.set(sessionId, cell)
    }

    for (let i = cell.observedSeq + 1; i < events.length; i++) {
      try {
        cell.state = def.apply(cell.state, events[i])
      } catch {
        // Keep last valid state on malformed historical event
      }
      cell.observedSeq = i
    }
    return cell
  }

  // 1. sessionProjections — full @deepseek-ai/dsh-session-projection compatible registry
  const sessionProjections = {
    register(definition, meta = {}) {
      if (!definition || typeof definition.key !== 'string' || typeof definition.init !== 'function' || typeof definition.apply !== 'function') {
        throw new Error('sessionProjections.register requires { key, init, apply }')
      }
      const entry = {
        def: definition,
        bundle: meta.bundle || 'unknown',
        cells: new Map(),
      }
      runtimeState.projections.set(definition.key, entry)

      const unregister = () => {
        if (runtimeState.projections.get(definition.key) === entry) {
          runtimeState.projections.delete(definition.key)
        }
      }

      const plainHandle = {
        stateOf(session) {
          const s = resolveSessionObj(session)
          return foldUnitForSession(entry, s).state
        },
        readerFor(session) {
          return () => plainHandle.stateOf(session)
        },
        dispose: async () => {
          unregister()
        },
        [Symbol.dispose]() {
          unregister()
        },
      }
      const resolved = Promise.resolve(plainHandle)
      const handle = {
        ...plainHandle,
        // Cordis/DSH register() returns a handle that is ALSO Promise-like (resolves to non-thenable plainHandle)
        then(onFulfilled, onRejected) {
          return resolved.then(onFulfilled, onRejected)
        },
        catch(onRejected) {
          return resolved.catch(onRejected)
        },
        finally(onFinally) {
          return resolved.finally(onFinally)
        },
      }
      return handle
    },
    stateOf(session, key) {
      const entry = runtimeState.projections.get(key)
      if (!entry) return undefined
      const s = resolveSessionObj(session)
      return foldUnitForSession(entry, s).state
    },
    onChanged(listener) {
      if (typeof listener !== 'function') return () => {}
      changeListeners.add(listener)
      return () => changeListeners.delete(listener)
    },
    onEventChanged(listener) {
      if (typeof listener !== 'function') return () => {}
      eventChangeListeners.add(listener)
      return () => eventChangeListeners.delete(listener)
    },
    summaryKeys() {
      const out = new Set()
      for (const [k, entry] of runtimeState.projections.entries()) {
        if (entry.def.wire && entry.def.wire.summary !== false) out.add(k)
      }
      return out
    },
    snapshot(session, keys) {
      const s = resolveSessionObj(session)
      const selected = keys ? (keys instanceof Set ? keys : new Set(keys)) : undefined
      const values = {}
      let asOfSeq = -1
      for (const [k, entry] of runtimeState.projections.entries()) {
        if (!entry.def.wire) continue
        if (selected && !selected.has(k)) continue
        const cell = foldUnitForSession(entry, s)
        if (cell.observedSeq > asOfSeq) asOfSeq = cell.observedSeq
        try {
          values[k] = entry.def.wire.view(cell.state)
        } catch {}
      }
      return { asOfSeq, values }
    },
    cachedSnapshot(session, keys) {
      return this.snapshot(session, keys)
    },
    checkpoint(session) {
      const s = resolveSessionObj(session)
      const out = {}
      for (const [k, entry] of runtimeState.projections.entries()) {
        const cell = foldUnitForSession(entry, s)
        out[k] = {
          ver: typeof entry.def.stateVersion === 'number' ? entry.def.stateVersion : 0,
          seq: cell.observedSeq,
          val: cell.state,
        }
      }
      return out
    },
    restoreFloor(checkpoint) {
      if (!checkpoint || typeof checkpoint !== 'object') return 0
      let floor
      for (const [k, entry] of runtimeState.projections.entries()) {
        const row = checkpoint[k]
        if (!row || row.ver !== entry.def.stateVersion) return 0
        const nextOffset = (typeof row.seq === 'number' ? row.seq : -1) + 1
        if (floor === undefined || nextOffset < floor) floor = nextOffset
      }
      return floor ?? 0
    },
    viewCheckpoint(checkpoint, keys) {
      const selected = keys ? (keys instanceof Set ? keys : new Set(keys)) : undefined
      const values = {}
      let asOfSeq = -1
      for (const [k, entry] of runtimeState.projections.entries()) {
        if (!entry.def.wire) continue
        if (selected && !selected.has(k)) continue
        const row = checkpoint?.[k]
        if (!row) continue
        if (typeof row.seq === 'number' && row.seq > asOfSeq) asOfSeq = row.seq
        try {
          values[k] = entry.def.wire.view(row.val)
        } catch {}
      }
      return { asOfSeq, values }
    },
    restore(_checkpoint, events, _fromOffset, header, inheritedEventCount = 0) {
      const fakeSession = { id: header?.id || '__restore__', header: { ...header, inheritedEventCount }, events: events || [] }
      return this.snapshot(fakeSession)
    },
    hydrate(session, _checkpoint, events) {
      if (session && Array.isArray(events)) {
        session.events = events
      }
      return this.snapshot(session)
    },
  }

  // 2. sessions / sessionPersistence / sessionQuery / sessionProjectionCache
  const sessions = {
    get: (id) => loadDougongSession(runtimeState.sessionsDir, id, runtimeState.sessionsCache),
    has: (id) => Boolean(loadDougongSession(runtimeState.sessionsDir, id, runtimeState.sessionsCache)),
    list: () => listDougongSessions(runtimeState.sessionsDir, runtimeState.sessionsCache),
    values: () => listDougongSessions(runtimeState.sessionsDir, runtimeState.sessionsCache).values(),
    entries: () => listDougongSessions(runtimeState.sessionsDir, runtimeState.sessionsCache).map(s => [s.id, s]),
    create: (id) => ({
      id: id || `session-${Date.now()}`,
      header: { id: id || `session-${Date.now()}`, createdAt: Date.now(), cwd: runtimeState.workspace },
      events: [],
      cursor: -1,
    }),
  }

  const sessionPersistence = {
    listHeaders: async () => listDougongSessions(runtimeState.sessionsDir, runtimeState.sessionsCache).map(s => s.header),
    list: async () => listDougongSessions(runtimeState.sessionsDir, runtimeState.sessionsCache).map(s => ({ id: s.id, header: s.header })),
    readHeader: async (id) => sessions.get(id)?.header ?? null,
    readEvents: async (id, fromSeq = 0) => sessions.get(id)?.readEvents(fromSeq) ?? [],
    get: async (id) => sessions.get(id) ?? null,
    stat: async (id) => {
      if (!runtimeState.sessionsDir || !id) return null
      const fp = path.join(runtimeState.sessionsDir, `${path.basename(id)}.jsonl`)
      try {
        const st = fs.statSync(fp)
        return { size: st.size, mtimeMs: st.mtimeMs }
      } catch {
        return null
      }
    },
  }

  const sessionQuery = {
    listSessions: async () => listDougongSessions(runtimeState.sessionsDir, runtimeState.sessionsCache).map(s => ({
      id: s.id,
      header: s.header,
      updatedAt: s.header.updatedAt,
    })),
    list: async () => listDougongSessions(runtimeState.sessionsDir, runtimeState.sessionsCache),
    getSession: async (id) => sessions.get(id) ?? null,
    get: async (id) => sessions.get(id) ?? null,
    observeSession(sessionId, listener) {
      if (!sessionObservers.has(sessionId)) sessionObservers.set(sessionId, new Set())
      sessionObservers.get(sessionId).add(listener)
      return () => {
        sessionObservers.get(sessionId)?.delete(listener)
      }
    },
  }

  const sessionProjectionCache = {
    load: async (ids) => {
      const idList = ids ? [...ids] : []
      const map = new Map()
      const rebuild = new Set()
      const identities = new Map()
      for (const id of idList) {
        const cached = runtimeState.projectionCacheMem.get(id)
        if (cached) {
          map.set(id, cached)
          identities.set(id, cached.identity || id)
        } else {
          rebuild.add(id)
        }
      }
      return { sessions: map, rebuild, identities }
    },
    cachedSnapshot(headerOrId, keys) {
      const id = typeof headerOrId === 'string' ? headerOrId : headerOrId?.id
      if (!id) return { asOfSeq: -1, values: {} }
      const s = sessions.get(id)
      return s ? sessionProjections.snapshot(s, keys) : { asOfSeq: -1, values: {} }
    },
    get: (id) => runtimeState.projectionCacheMem.get(id),
    set: (id, value) => runtimeState.projectionCacheMem.set(id, value),
    delete: (id) => runtimeState.projectionCacheMem.delete(id),
  }

  // 3. storageDomain — real lightweight JSON table store under profileDir/storage/
  const storageDomain = {
    get(domain) {
      const safeDomain = String(domain || 'default').replace(/[^A-Za-z0-9_.-]/g, '_')
      const domainDir = path.join(runtimeState.profileDir || process.cwd(), 'storage', safeDomain)
      return {
        table(tableName) {
          const safeTable = String(tableName || 'default').replace(/[^A-Za-z0-9_.-]/g, '_')
          const filePath = path.join(domainDir, `${safeTable}.json`)
          const readAll = () => {
            try {
              if (!fs.existsSync(filePath)) return {}
              return readJsonClean(filePath)
            } catch {
              return {}
            }
          }
          const writeAll = (data) => {
            fs.mkdirSync(domainDir, { recursive: true })
            fs.writeFileSync(filePath, JSON.stringify(data, null, 2), 'utf8')
          }
          return {
            get: (k) => readAll()[k],
            set: async (k, v) => { const d = readAll(); d[k] = v; writeAll(d) },
            delete: async (k) => { const d = readAll(); delete d[k]; writeAll(d) },
            entries: () => Object.entries(readAll()),
            update: async (k, fn) => {
              const d = readAll()
              d[k] = await fn(d[k])
              writeAll(d)
              return d[k]
            },
          }
        },
      }
    },
  }

  // 4. dshHomePath & profileContext & workspaceRegistry & settings & lifecycle
  const homeRoot = runtimeState.profileDir ? path.dirname(runtimeState.profileDir) : process.cwd()
  const dshHomePath = (...segments) => path.join(homeRoot, ...segments)
  const profileContext = {
    profileDir: runtimeState.profileDir,
    homeDir: homeRoot,
    workspace: runtimeState.workspace,
  }
  const workingDirectory = {
    current: () => runtimeState.workspace,
    get: () => runtimeState.workspace,
  }
  const workspaceRegistry = {
    list: () => [{ id: 'default', path: runtimeState.workspace, name: path.basename(runtimeState.workspace) }],
    get: () => ({ id: 'default', path: runtimeState.workspace, name: path.basename(runtimeState.workspace) }),
    current: () => runtimeState.workspace,
  }
  const subprocess = {
    exec: (cmd, args = [], opts = {}) => new Promise((resolve, reject) => {
      execFile(cmd, args, { cwd: opts.cwd || runtimeState.workspace, timeout: opts.timeoutMs || 30000 }, (err, stdout, stderr) => {
        if (err) reject(err)
        else resolve({ stdout, stderr, exitCode: 0 })
      })
    }),
  }
  const settings = {
    get: () => undefined,
    all: () => ({}),
  }
  const appReady = Promise.resolve()
  const appExit = {
    onExit: (fn) => {
      if (typeof fn === 'function') runtimeState.disposers.push(fn)
      return () => {}
    },
  }

  const fsService = {
    readFile: (relPath) => callHostReverse('host/fs-request', { op: 'read', path: relPath, workspace: runtimeState.workspace }),
    writeFile: (relPath, content) => callHostReverse('host/fs-request', { op: 'write', path: relPath, content, workspace: runtimeState.workspace }),
    listDir: (relPath = '') => callHostReverse('host/fs-request', { op: 'list', path: relPath, workspace: runtimeState.workspace }),
  }
  const shellService = {
    exec: (command, options = {}) => callHostReverse('host/shell-request', {
      command,
      cwd: options.cwd || runtimeState.workspace,
      timeoutMs: options.timeoutMs || 30000,
    }),
  }

  runtimeState.services.set('sessionProjections', sessionProjections)
  runtimeState.services.set('sessions', sessions)
  runtimeState.services.set('sessionPersistence', sessionPersistence)
  runtimeState.services.set('sessionQuery', sessionQuery)
  runtimeState.services.set('sessionProjectionCache', sessionProjectionCache)
  runtimeState.services.set('storageDomain', storageDomain)
  runtimeState.services.set('dshHomePath', dshHomePath)
  runtimeState.services.set('profileContext', profileContext)
  runtimeState.services.set('workingDirectory', workingDirectory)
  runtimeState.services.set('workspaceRegistry', workspaceRegistry)
  runtimeState.services.set('subprocess', subprocess)
  runtimeState.services.set('settings', settings)
  runtimeState.services.set('appReady', appReady)
  runtimeState.services.set('appExit', appExit)
  runtimeState.services.set('fs', fsService)
  runtimeState.services.set('shell', shellService)
}

/** Build a Cordis 4 dual-shape logger: callable ctx.logger('scope') AND ctx.logger.info(...) */
function createLogger(defaultTag) {
  const makeChannel = (tag) => ({
    info: (...a) => sendLog('info', tag, a.join(' ')),
    warn: (...a) => sendLog('warn', tag, a.join(' ')),
    error: (...a) => sendLog('error', tag, a.join(' ')),
    debug: (...a) => sendLog('debug', tag, a.join(' ')),
    trace: (...a) => sendLog('debug', tag, a.join(' ')),
  })
  const fn = (scope) => makeChannel(scope || defaultTag)
  Object.assign(fn, makeChannel(defaultTag))
  return fn
}

/** Create a scoped Cordis 4 compatible Context for a single plugin row. */
function createPluginContext(bundleName, rowId, rowStats, runtimeState) {
  const rowDisposers = []
  const track = fn => {
    const d = toDisposer(fn)
    rowDisposers.push(d)
    runtimeState.disposers.push(d)
    return d
  }

  const baseSessionProjections = runtimeState.services.get('sessionProjections')
  const scopedSessionProjections = {
    ...baseSessionProjections,
    register(def) {
      const handle = baseSessionProjections.register(def, { bundle: bundleName })
      rowStats.projections++
      track(() => handle.dispose())
      return handle
    },
  }

  const scopedConnection = {
    requestRejection: () => null,
    fetch: {
      register(routeDef) {
        if (!routeDef || typeof routeDef.path !== 'string' || typeof routeDef.fetch !== 'function') {
          return () => {}
        }
        const entry = {
          path: routeDef.path,
          methods: Array.isArray(routeDef.methods) ? routeDef.methods : ['POST'],
          fetch: routeDef.fetch,
          bundle: bundleName,
        }
        runtimeState.routes.set(routeDef.path, entry)
        rowStats.routes++
        return track(() => {
          if (runtimeState.routes.get(routeDef.path) === entry) {
            runtimeState.routes.delete(routeDef.path)
          }
        })
      },
    },
  }

  const scopedWebServer = {
    register(routeDef, maybeHandler) {
      const def = typeof routeDef === 'string'
        ? { kind: 'prefix', path: routeDef, handler: maybeHandler }
        : routeDef
      if (!def || typeof def.path !== 'string' || typeof def.handler !== 'function') {
        return () => {}
      }
      const normPath = def.path.startsWith('/') ? def.path : '/' + def.path
      const entry = {
        kind: def.kind === 'exact' ? 'exact' : 'prefix',
        path: normPath,
        handler: def.handler,
        bundle: bundleName,
      }
      runtimeState.webRoutes.push(entry)
      rowStats.routes++
      return track(() => {
        const idx = runtimeState.webRoutes.indexOf(entry)
        if (idx >= 0) runtimeState.webRoutes.splice(idx, 1)
      })
    },
  }

  const scopedTools = {
    register(def) {
      if (!def || typeof def.name !== 'string' || typeof def.execute !== 'function') {
        throw new Error('ctx.tools.register requires { name, execute }')
      }
      const entry = {
        name: def.name,
        description: typeof def.description === 'string' ? def.description : def.name,
        inputSchema: normalizeToolSchema(def),
        execute: def.execute,
        render: def.output?.render,
        bundle: bundleName,
      }
      runtimeState.tools.set(def.name, entry)
      rowStats.tools++
      return track(() => {
        if (runtimeState.tools.get(def.name) === entry)
          runtimeState.tools.delete(def.name)
      })
    },
  }

  const scopedSkills = {
    registerProvider(factoryOrProvider) {
      const provider = typeof factoryOrProvider === 'function' ? factoryOrProvider() : factoryOrProvider
      if (provider && typeof provider.list === 'function') {
        const item = { bundle: bundleName, provider }
        runtimeState.skillProviders.push(item)
        rowStats.skillProviders.push(item)
        return track(() => {
          const idx = runtimeState.skillProviders.indexOf(item)
          if (idx >= 0) runtimeState.skillProviders.splice(idx, 1)
        })
      }
      return () => {}
    },
    list: async () => runtimeState.skillCatalog.map(s => ({
      name: s.name,
      description: s.description,
      source: s.provider,
    })),
  }

  const scopedSystemPrompt = {
    register(section) {
      const fn = typeof section === 'function'
        ? section
        : typeof section === 'string'
          ? () => section
          : typeof section?.render === 'function'
            ? section.render
            : typeof section?.assemble === 'function'
              ? section.assemble
              : typeof section?.text === 'function'
                ? section.text
                : typeof section?.text === 'string'
                  ? () => section.text
                  : null
      if (!fn) return () => {}
      const item = {
        bundle: bundleName,
        name: section?.name || `${bundleName}:prompt`,
        order: typeof section?.order === 'number' ? section.order : 500,
        fn,
      }
      runtimeState.promptProviders.push(item)
      rowStats.promptSections++
      return track(() => {
        const idx = runtimeState.promptProviders.indexOf(item)
        if (idx >= 0) runtimeState.promptProviders.splice(idx, 1)
      })
    },
    section(def) {
      return this.register(def)
    },
    getSectionOrder(anchorName) {
      return SYSTEM_PROMPT_SECTION_ORDERS[anchorName] ?? 500
    },
  }

  const scopedCommands = {
    register(def) {
      if (!def || typeof def.name !== 'string') return () => {}
      const entry = {
        name: def.name,
        description: def.description || '',
        execute: def.execute || def.handler || (async () => ''),
        bundle: bundleName,
      }
      runtimeState.commands.set(def.name, entry)
      rowStats.commands++
      return track(() => {
        if (runtimeState.commands.get(def.name) === entry)
          runtimeState.commands.delete(def.name)
      })
    },
  }

  // Register row-scoped core services on shared lookup when first created
  const rowOverrides = {
    sessionProjections: scopedSessionProjections,
    connection: scopedConnection,
    webServer: scopedWebServer,
    tools: scopedTools,
    skills: scopedSkills,
    systemPrompt: scopedSystemPrompt,
    commands: scopedCommands,
    logger: createLogger(`${bundleName}:${rowId}`),
  }
  if (!runtimeState.services.has('tools')) runtimeState.services.set('tools', scopedTools)
  if (!runtimeState.services.has('skills')) runtimeState.services.set('skills', scopedSkills)
  if (!runtimeState.services.has('systemPrompt')) runtimeState.services.set('systemPrompt', scopedSystemPrompt)
  if (!runtimeState.services.has('commands')) runtimeState.services.set('commands', scopedCommands)
  if (!runtimeState.services.has('connection')) runtimeState.services.set('connection', scopedConnection)
  if (!runtimeState.services.has('webServer')) runtimeState.services.set('webServer', scopedWebServer)

  function emitEvent(event, ...args) {
    const set = runtimeState.eventListeners.get(event)
    if (!set) return
    for (const listener of [...set]) {
      try { listener(...args) } catch {}
    }
  }

  function flushDeferredInjects() {
    for (const item of runtimeState.deferredInjects) {
      if (item.invoked) continue
      if (item.deps.every(d => item.ctx.get(d) !== undefined)) {
        item.invoked = true
        try {
          const cleanup = item.cb(item.ctx)
          if (cleanup) track(cleanup)
        } catch (err) {
          sendLog('warn', `${bundleName}:${rowId}`, `deferred inject failed: ${err?.message || err}`)
        }
      }
    }
  }

  const baseCtx = {
    fiber: { name: `${bundleName}:${rowId}` },
    scope: { dispose: () => { for (const d of rowDisposers) { try { d() } catch {} } } },
    logger: rowOverrides.logger,
    get(serviceName) {
      const resolve = () => (serviceName in rowOverrides
        ? rowOverrides[serviceName]
        : runtimeState.services.get(serviceName))
      const listeners = runtimeState.eventListeners.get('internal/get')
      if (listeners && listeners.size > 0) {
        let val = resolve()
        for (const fn of [...listeners]) {
          try {
            const next = fn(ctxProxy, serviceName, undefined, () => val)
            if (next !== undefined) val = next
          } catch {}
        }
        return val
      }
      return resolve()
    },
    provide(serviceName, value) {
      if (typeof serviceName === 'string' && value !== undefined) {
        runtimeState.services.set(serviceName, value)
        flushDeferredInjects()
      }
      return ctxProxy
    },
    set(serviceName, value) {
      return baseCtx.provide(serviceName, value)
    },
    on(event, listener) {
      if (typeof listener !== 'function') return () => {}
      if (!runtimeState.eventListeners.has(event)) runtimeState.eventListeners.set(event, new Set())
      runtimeState.eventListeners.get(event).add(listener)
      return track(() => runtimeState.eventListeners.get(event)?.delete(listener))
    },
    emit(event, ...args) {
      emitEvent(event, ...args)
    },
    effect(fn, _label) {
      try {
        const cleanup = fn?.()
        return track(cleanup)
      } catch (err) {
        sendLog('warn', `${bundleName}:${rowId}`, `effect failed: ${err?.message || err}`)
        return () => {}
      }
    },
    inject(deps, callback) {
      const required = normalizeInjectDeps(deps)
      if (typeof callback !== 'function') return ctxProxy
      const allReady = required.every(d => ctxProxy.get(d) !== undefined)
      if (allReady) {
        try {
          const cleanup = callback(ctxProxy)
          if (cleanup) track(cleanup)
        } catch (err) {
          sendLog('warn', `${bundleName}:${rowId}`, `inject([${required.join(',')}]) failed: ${err?.message || err}`)
        }
      } else {
        runtimeState.deferredInjects.push({ deps: required, cb: callback, ctx: ctxProxy, invoked: false })
      }
      return ctxProxy
    },
    plugin(subPlugin, cfg) {
      if (typeof subPlugin === 'function') subPlugin(ctxProxy, cfg)
      else if (subPlugin && typeof subPlugin.apply === 'function') subPlugin.apply(ctxProxy, cfg)
      return ctxProxy
    },
  }

  const ctxProxy = new Proxy(baseCtx, {
    get(target, prop, receiver) {
      if (typeof prop === 'string') {
        if (prop in target) return Reflect.get(target, prop, receiver)
        if (prop in rowOverrides) return rowOverrides[prop]
        if (runtimeState.services.has(prop)) return runtimeState.services.get(prop)
      }
      return Reflect.get(target, prop, receiver)
    },
    has(target, prop) {
      if (typeof prop === 'string') {
        return (prop in target) || (prop in rowOverrides) || runtimeState.services.has(prop)
      }
      return Reflect.has(target, prop)
    },
  })

  return { ctx: ctxProxy, dispose: () => { for (const d of rowDisposers) { try { d() } catch {} } } }
}

async function resolveModuleEntry(moduleName, bundleDir, profileDir) {
  if (moduleName.startsWith('./') || moduleName.startsWith('../')) {
    return path.resolve(bundleDir, moduleName)
  }
  // Self-referencing bundle row (e.g. dsh-context cordis.patch.yml -> name: dsh-context)
  if (bundleDir) {
    const selfPkg = path.join(bundleDir, 'package.json')
    if (fs.existsSync(selfPkg)) {
      try {
        const m = readJsonClean(selfPkg)
        if (m.name === moduleName) {
          const exp = typeof m.exports === 'string'
            ? m.exports
            : m.exports?.['.']?.default || m.exports?.['.']?.import || m.module || m.main || 'index.js'
          const candidate = path.resolve(bundleDir, typeof exp === 'string' ? exp : 'index.js')
          if (fs.existsSync(candidate)) return candidate
        }
      } catch {}
    }
  }
  for (const base of [bundleDir, profileDir]) {
    if (!base) continue
    const pkgJson = path.join(base, 'package.json')
    try {
      const req = createRequire(fs.existsSync(pkgJson) ? pkgJson : path.join(base, '__resolver__.cjs'))
      return req.resolve(moduleName)
    } catch {
      const nmDir = path.join(base, 'node_modules', ...moduleName.split('/'))
      const nmPkg = path.join(nmDir, 'package.json')
      if (fs.existsSync(nmPkg)) {
        const m = readJsonClean(nmPkg)
        const exp = typeof m.exports === 'string'
          ? m.exports
          : m.exports?.['.']?.default || m.exports?.['.']?.import || m.module || m.main || 'index.js'
        const candidate = path.resolve(nmDir, typeof exp === 'string' ? exp : 'index.js')
        if (fs.existsSync(candidate)) return candidate
      }
    }
  }
  throw new Error(`Cannot resolve plugin module '${moduleName}' from '${bundleDir}'`)
}

async function loadBundles(params) {
  // Dispose previous state cleanly
  for (const dispose of state.disposers) {
    try { dispose() } catch {}
  }

  const next = createEmptyState()
  next.profileDir = params.profileDir || ''
  next.workspace = params.workspace || process.cwd()
  next.sessionsDir = params.sessionsDir || (next.profileDir ? path.join(path.dirname(next.profileDir), 'sessions') : '')
  createKernelServices(next)

  const targets = Array.isArray(params.bundles) ? params.bundles : []

  for (const target of targets) {
    if (target.name && target.packageDir) {
      next.bundleDirs.set(target.name, target.packageDir)
    }
    let hasClientBundle = false
    if (target.packageDir) {
      try {
        const pkg = readJsonClean(path.join(target.packageDir, 'package.json'))
        hasClientBundle = Boolean(pkg?.dsh?.client)
      } catch {}
    }

    const bundleReport = {
      name: target.name,
      status: 'active',
      error: null,
      toolCount: 0,
      skillCount: 0,
      commandCount: 0,
      projectionCount: 0,
      routeCount: 0,
      hasClientBundle,
      rows: [],
    }

    try {
      if (!target.patchPath || !fs.existsSync(target.patchPath)) {
        bundleReport.status = 'error'
        bundleReport.error = `找不到 cordis.patch.yml：${target.patchPath || '(未声明)'}`
        next.bundles.push(bundleReport)
        continue
      }

      const yamlText = fs.readFileSync(target.patchPath, 'utf8')
      const rows = parseCordisPatchYaml(yamlText)
      let activeRows = 0
      let skippedUiRows = 0
      let errorRows = 0

      for (const row of rows) {
        if (row.disabled) {
          bundleReport.rows.push({
            rowId: row.id,
            moduleName: row.name,
            status: 'disabled',
            diagnostic: '该行已在 patch 中禁用。',
          })
          continue
        }

        try {
          const entryPath = await resolveModuleEntry(row.name, target.packageDir, next.profileDir)
          const importUrl = `${pathToFileURL(entryPath).href}?t=${Date.now()}`
          const mod = await import(importUrl)
          const pluginTarget = typeof mod.apply === 'function'
            ? mod
            : mod.default ?? mod

          const injectList = extractInjectList(mod, pluginTarget)
          const uiDeps = injectList.filter(s => WEB_UI_SERVICES.has(s))
          if (uiDeps.length > 0) {
            skippedUiRows++
            bundleReport.rows.push({
              rowId: row.id,
              moduleName: row.name,
              status: 'client-ui-skipped',
              diagnostic: `此行依赖 DSH Web 前端服务（${uiDeps.join(', ')}），桌面端已跳过该前端行。`,
              missingServices: uiDeps,
            })
            continue
          }

          const missing = injectList.filter(s => !SUPPORTED_SERVICES.has(s) && !next.services.has(s))
          if (missing.length > 0) {
            errorRows++
            bundleReport.rows.push({
              rowId: row.id,
              moduleName: row.name,
              status: 'missing-service',
              diagnostic: `缺少未桥接的 DSH 内核服务：${missing.join(', ')}`,
              missingServices: missing,
            })
            continue
          }

          const rowStats = { tools: 0, commands: 0, projections: 0, routes: 0, promptSections: 0, skillProviders: [] }
          const { ctx } = createPluginContext(target.name, row.id, rowStats, next)

          if (typeof mod.apply === 'function') {
            await mod.apply(ctx, row.config)
          } else if (typeof pluginTarget === 'function') {
            if (pluginTarget.prototype && pluginTarget.prototype.constructor === pluginTarget && /^\s*class\s/.test(Function.prototype.toString.call(pluginTarget))) {
              new pluginTarget(ctx, row.config)
            } else {
              await pluginTarget(ctx, row.config)
            }
          } else if (pluginTarget && typeof pluginTarget.apply === 'function') {
            await pluginTarget.apply(ctx, row.config)
          } else {
            throw new Error(`模块 '${row.name}' 未导出 apply(ctx) 函数或插件对象`)
          }

          let rowSkillCount = 0
          for (const sp of rowStats.skillProviders) {
            const candidates = await Promise.resolve(sp.provider.list())
            if (Array.isArray(candidates)) {
              for (const c of candidates) {
                if (!c || typeof c.name !== 'string') continue
                rowSkillCount++
                next.skillCatalog.push({
                  name: c.name,
                  description: typeof c.description === 'string' ? c.description : '',
                  provider: sp.provider.name || target.name,
                  bundle: target.name,
                  userInvocable: c.invocation?.userInvocable !== false,
                  modelInvocable: c.invocation?.modelInvocable !== false,
                  candidate: c,
                  providerObj: sp.provider,
                })
              }
            }
          }

          bundleReport.toolCount += rowStats.tools
          bundleReport.skillCount += rowSkillCount
          bundleReport.commandCount += rowStats.commands
          bundleReport.projectionCount += rowStats.projections
          bundleReport.routeCount += rowStats.routes
          activeRows++
          bundleReport.rows.push({
            rowId: row.id,
            moduleName: row.name,
            status: 'active',
          })
        } catch (rowErr) {
          const msg = rowErr?.message || String(rowErr)
          const missingPkgMatch = msg.match(/Cannot find package '([^']+)'/)
          if (missingPkgMatch && missingPkgMatch[1].startsWith('@deepseek-ai/')) {
            const missingPkg = missingPkgMatch[1]
            errorRows++
            bundleReport.rows.push({
              rowId: row.id,
              moduleName: row.name,
              status: 'missing-service',
              diagnostic: `此插件依赖 DSH 内部宿主包（${missingPkg}），当前 Sidecar 尚未提供该内部包。`,
              missingServices: [missingPkg],
            })
          } else {
            errorRows++
            bundleReport.rows.push({
              rowId: row.id,
              moduleName: row.name,
              status: 'error',
              diagnostic: msg,
            })
          }
        }
      }

      if (activeRows > 0 && skippedUiRows > 0) {
        bundleReport.status = 'client-ui-skipped'
      } else if (activeRows === 0 && errorRows > 0) {
        bundleReport.status = 'error'
        bundleReport.error = '该组合包中没有可激活的后端插件行（请展开行诊断查看缺失服务或加载错误）。'
      } else if (activeRows === 0 && skippedUiRows > 0) {
        bundleReport.status = 'client-ui-skipped'
      }
    } catch (bundleErr) {
      bundleReport.status = 'error'
      bundleReport.error = bundleErr?.message || String(bundleErr)
    }

    next.bundles.push(bundleReport)
  }

  state = next
  const clientHostUrl = await ensureClientHttpServer()

  return {
    clientHostUrl,
    bundles: state.bundles,
    tools: [...state.tools.values()].map(t => ({
      name: t.name,
      description: t.description,
      inputSchema: t.inputSchema,
      bundle: t.bundle,
    })),
    skills: state.skillCatalog.map(s => ({
      name: s.name,
      description: s.description,
      provider: s.provider,
      bundle: s.bundle,
      userInvocable: s.userInvocable,
      modelInvocable: s.modelInvocable,
    })),
    commands: [...state.commands.values()].map(c => ({
      name: c.name,
      description: c.description,
      bundle: c.bundle,
    })),
    projections: [...state.projections.entries()].map(([key, entry]) => ({
      key,
      bundle: entry.bundle,
      stateVersion: entry.def.stateVersion ?? 0,
    })),
    routes: [...state.routes.values()].map(r => ({
      path: r.path,
      methods: r.methods,
      bundle: r.bundle,
    })),
  }
}

async function handleRequest(req) {
  const { id, method, params = {} } = req

  try {
    switch (method) {
      case 'host/init':
      case 'host/reload': {
        const result = await loadBundles(params)
        sendFrame({ id, result })
        return
      }

      case 'tool/execute': {
        const tool = state.tools.get(params.toolName)
        if (!tool) {
          sendFrame({ id, error: `DSH tool '${params.toolName}' is not registered.` })
          return
        }
        const ac = new AbortController()
        if (params.callId) inflightCalls.set(params.callId, ac)
        if (params.workspace) state.workspace = params.workspace
        try {
          const execCtx = {
            signal: ac.signal,
            workspace: params.workspace || state.workspace,
            sessionId: params.sessionId || '',
            agent: { sessionId: params.sessionId || '', workspace: params.workspace || state.workspace },
          }
          const raw = await tool.execute(params.arguments ?? {}, execCtx)
          let output = raw
          if (typeof tool.render === 'function') {
            try {
              const rendered = tool.render(params.arguments ?? {}, raw)
              if (Array.isArray(rendered)) {
                output = rendered.map(b => b?.text ?? JSON.stringify(b)).join('\n')
              }
            } catch {
              output = raw
            }
          }
          sendFrame({ id, result: { output } })
        } finally {
          if (params.callId) inflightCalls.delete(params.callId)
        }
        return
      }

      case 'tool/cancel': {
        const ac = inflightCalls.get(params.callId)
        if (ac) ac.abort(new Error('Cancelled by Dougong host'))
        sendFrame({ id, result: { cancelled: Boolean(ac) } })
        return
      }

      case 'skill/read': {
        const item = state.skillCatalog.find(s =>
          s.name === params.name && (!params.provider || s.provider === params.provider))
        if (!item) {
          sendFrame({ id, error: `Skill '${params.name}' not found.` })
          return
        }
        const def = await item.providerObj.get(item.candidate)
        sendFrame({ id, result: { name: def.name, description: def.description, content: def.content } })
        return
      }

      case 'prompt/assemble': {
        if (params.workspace) state.workspace = params.workspace
        const ordered = [...state.promptProviders].sort((a, b) => (a.order ?? 500) - (b.order ?? 500))
        const sections = []
        for (const p of ordered) {
          try {
            const val = await Promise.resolve(p.fn({
              sessionId: params.sessionId || '',
              workspace: params.workspace || state.workspace,
            }))
            if (typeof val === 'string' && val.trim()) sections.push(val.trim())
          } catch (err) {
            sendLog('warn', p.bundle, `systemPrompt 组装失败：${err?.message || err}`)
          }
        }
        sendFrame({ id, result: { sections } })
        return
      }

      case 'command/execute': {
        const cmd = state.commands.get(params.name)
        if (!cmd) {
          sendFrame({ id, error: `Command '${params.name}' not found.` })
          return
        }
        const out = await cmd.execute(params.args ?? '', { sessionId: params.sessionId || '', workspace: state.workspace })
        sendFrame({ id, result: { output: out ?? '' } })
        return
      }

      case 'route/invoke': {
        const route = state.routes.get(params.path)
        if (!route) {
          sendFrame({ id, error: `DSH route '${params.path}' is not registered.` })
          return
        }
        const httpMethod = (params.method || 'POST').toUpperCase()
        const init = {
          method: httpMethod,
          headers: { 'content-type': 'application/json' },
        }
        if (httpMethod !== 'GET' && httpMethod !== 'HEAD') {
          init.body = typeof params.body === 'string' ? params.body : JSON.stringify(params.body ?? {})
        }
        const request = new Request(`http://127.0.0.1${params.path}`, init)
        const response = await route.fetch(request)
        const text = await response.text()
        let parsed = text
        try { parsed = JSON.parse(text) } catch {}
        sendFrame({ id, result: { status: response.status, ok: response.ok, body: parsed } })
        return
      }

      case 'projection/snapshot': {
        const sp = state.services.get('sessionProjections')
        const snap = sp ? sp.snapshot(params.sessionId || '', params.keys) : { asOfSeq: -1, values: {} }
        sendFrame({ id, result: snap })
        return
      }

      default:
        sendFrame({ id, error: `Unknown sidecar method: ${method}` })
    }
  } catch (err) {
    sendFrame({ id, error: err?.message || String(err) })
  }
}

const rl = readline.createInterface({ input: process.stdin, crlfDelay: Infinity })
rl.on('line', line => {
  const trimmed = line.trim()
  if (!trimmed) return
  let msg
  try {
    msg = JSON.parse(trimmed)
  } catch {
    return
  }

  // Handle reverse RPC response from C# host
  if (msg.reverseResponse && msg.id && pendingReverse.has(msg.id)) {
    const entry = pendingReverse.get(msg.id)
    pendingReverse.delete(msg.id)
    clearTimeout(entry.timer)
    if (msg.error) entry.reject(new Error(msg.error))
    else entry.resolve(msg.result)
    return
  }

  void handleRequest(msg)
})

// ── Local Loopback HTTP Gateway for Real DSH Web Client Bundles (lib/client.js) ──

function buildVendorBundle() {
  if (cachedVendorBundle !== null) return cachedVendorBundle
  const vendorDir = path.join(__clientHostDir, 'vendor')
  const files = [
    ['scheduler', 'scheduler.production.js'],
    ['react', 'react.production.js'],
    ['react/jsx-runtime', 'react-jsx-runtime.production.js'],
    ['react-dom', 'react-dom.production.js'],
    ['react-dom/client', 'react-dom-client.production.js'],
  ]
  const parts = ['window.__DSH_VENDOR_SOURCES__ = window.__DSH_VENDOR_SOURCES__ || {};']
  for (const [modId, fileName] of files) {
    const fp = path.join(vendorDir, fileName)
    if (!fs.existsSync(fp)) continue
    const src = fs.readFileSync(fp, 'utf8')
    parts.push(`window.__DSH_VENDOR_SOURCES__[${JSON.stringify(modId)}] = function(module, exports, require) {\n${src}\n};`)
  }
  cachedVendorBundle = parts.join('\n')
  return cachedVendorBundle
}

function contentTypeFor(filePath) {
  const ext = path.extname(filePath).toLowerCase()
  switch (ext) {
    case '.html': return 'text/html; charset=utf-8'
    case '.js':
    case '.mjs': return 'application/javascript; charset=utf-8'
    case '.css': return 'text/css; charset=utf-8'
    case '.json': return 'application/json; charset=utf-8'
    case '.svg': return 'image/svg+xml'
    case '.png': return 'image/png'
    case '.jpg':
    case '.jpeg': return 'image/jpeg'
    case '.woff2': return 'font/woff2'
    default: return 'application/octet-stream'
  }
}

function readReqBody(req) {
  return new Promise((resolve, reject) => {
    const chunks = []
    req.on('data', c => chunks.push(c))
    req.on('end', () => resolve(Buffer.concat(chunks)))
    req.on('error', reject)
  })
}

async function handleHttpRequest(req, res) {
  try {
    const url = new URL(req.url || '/', 'http://127.0.0.1')
    const pathname = url.pathname

    // 1. Host shell page
    if (pathname === '/' || pathname === '/dsh-host') {
      const htmlPath = path.join(__clientHostDir, 'host.html')
      res.writeHead(200, { 'content-type': 'text/html; charset=utf-8', 'cache-control': 'no-store' })
      res.end(fs.readFileSync(htmlPath))
      return
    }

    // 2. Runtime shim & vendored React 19
    if (pathname === '/__dsh_runtime__/vendor-bundle.js') {
      res.writeHead(200, { 'content-type': 'application/javascript; charset=utf-8', 'cache-control': 'max-age=3600' })
      res.end(buildVendorBundle())
      return
    }
    if (pathname.startsWith('/__dsh_runtime__/')) {
      const rel = path.basename(pathname.slice('/__dsh_runtime__/'.length))
      const fp = path.join(__clientHostDir, rel)
      if (!fs.existsSync(fp) || !fs.statSync(fp).isFile()) {
        res.writeHead(404)
        res.end('Not Found')
        return
      }
      res.writeHead(200, { 'content-type': contentTypeFor(fp), 'cache-control': 'no-store' })
      res.end(fs.readFileSync(fp))
      return
    }

    // 3. Real installed DSH bundle client.js & static assets
    if (pathname.startsWith('/__dsh_bundles__/')) {
      const rest = pathname.slice('/__dsh_bundles__/'.length)
      const slashIdx = rest.indexOf('/')
      if (slashIdx <= 0) {
        res.writeHead(400)
        res.end('Missing bundle asset path')
        return
      }
      const bundleName = decodeURIComponent(rest.slice(0, slashIdx))
      const assetRel = decodeURIComponent(rest.slice(slashIdx + 1))
      const pkgDir = state.bundleDirs.get(bundleName)
      if (!pkgDir) {
        res.writeHead(404)
        res.end(`Unknown DSH bundle: ${bundleName}`)
        return
      }
      let targetPath
      if (assetRel === 'client.js') {
        const pkg = readJsonClean(path.join(pkgDir, 'package.json'))
        const clientExp = pkg?.exports?.['./client']
        const relEntry = typeof clientExp === 'string'
          ? clientExp
          : clientExp?.default || clientExp?.import || './lib/client.js'
        targetPath = path.resolve(pkgDir, relEntry)
      } else {
        targetPath = path.resolve(pkgDir, assetRel)
      }
      const normalizedPkg = path.resolve(pkgDir) + path.sep
      if (!targetPath.startsWith(normalizedPkg) || !fs.existsSync(targetPath)) {
        res.writeHead(404)
        res.end('Bundle asset not found')
        return
      }
      res.writeHead(200, { 'content-type': contentTypeFor(targetPath), 'cache-control': 'no-store' })
      res.end(fs.readFileSync(targetPath))
      return
    }

    // 4. Live sessions + sessionProjections bridge for client shim
    if (pathname === '/__dsh_host__/sessions') {
      const sessSvc = state.services.get('sessions')
      const projSvc = state.services.get('sessionProjections')
      const list = sessSvc ? sessSvc.list() : []
      const sessionsPayload = list.map(s => {
        let projectionValues = {}
        try {
          projectionValues = projSvc ? projSvc.snapshot(s).values : {}
        } catch {}
        return {
          id: s.id,
          title: s.header?.title || s.id,
          cwd: s.header?.cwd || state.workspace,
          createdAt: s.header?.createdAt || Date.now(),
          updatedAt: s.header?.updatedAt || Date.now(),
          projectionValues,
        }
      })
      res.writeHead(200, { 'content-type': 'application/json; charset=utf-8', 'cache-control': 'no-store' })
      res.end(JSON.stringify({ sessions: sessionsPayload }))
      return
    }

    // 5. Client action callback -> notify C# host
    if (pathname === '/__dsh_host__/action' && req.method === 'POST') {
      const raw = await readReqBody(req)
      try {
        const action = JSON.parse(raw.toString('utf8'))
        sendFrame({ event: 'client/action', action })
      } catch {}
      res.writeHead(200, { 'content-type': 'application/json; charset=utf-8' })
      res.end('{"ok":true}')
      return
    }

    // 6. Plugin backend routes (/api/*) -> dispatch directly to ctx.connection.fetch.register handlers
    if (pathname.startsWith('/api/') && state.routes.has(pathname)) {
      const route = state.routes.get(pathname)
      const method = (req.method || 'POST').toUpperCase()
      const init = {
        method,
        headers: { 'content-type': req.headers['content-type'] || 'application/json' },
      }
      if (method !== 'GET' && method !== 'HEAD') {
        const raw = await readReqBody(req)
        init.body = raw.length > 0 ? raw : '{}'
      }
      const webReq = new Request(`http://127.0.0.1${url.pathname}${url.search}`, init)
      const webRes = await route.fetch(webReq)
      const buf = Buffer.from(await webRes.arrayBuffer())
      const headers = { 'cache-control': 'no-store' }
      webRes.headers.forEach((v, k) => { headers[k] = v })
      res.writeHead(webRes.status, headers)
      res.end(buf)
      return
    }

    // 7. Plugin HTTP server routes registered via ctx.webServer.register({ kind, path, handler })
    //    e.g. dsh-media-desk (/media-desk/*), dsh-guizang-design (/guizang-design/*)
    if (state.webRoutes.length > 0) {
      const sorted = [...state.webRoutes].sort((a, b) => b.path.length - a.path.length)
      for (const entry of sorted) {
        const matched = entry.kind === 'exact'
          ? pathname === entry.path
          : pathname === entry.path || pathname.startsWith(entry.path.endsWith('/') ? entry.path : entry.path + '/')
        if (matched) {
          await entry.handler(req, res)
          return
        }
      }
    }

    if (pathname.startsWith('/api/')) {
      res.writeHead(404, { 'content-type': 'application/json; charset=utf-8' })
      res.end(JSON.stringify({ ok: false, error: { code: 'not-found', message: `No DSH route for ${pathname}` } }))
      return
    }

    res.writeHead(404)
    res.end('Not Found')
  } catch (err) {
    res.writeHead(500, { 'content-type': 'application/json; charset=utf-8' })
    res.end(JSON.stringify({ ok: false, error: err?.message || String(err) }))
  }
}

function ensureClientHttpServer() {
  if (httpServer && httpBaseUrl) return Promise.resolve(httpBaseUrl)
  return new Promise((resolve, reject) => {
    const srv = http.createServer((req, res) => {
      void handleHttpRequest(req, res)
    })
    srv.on('error', reject)
    srv.listen(0, '127.0.0.1', () => {
      const addr = srv.address()
      const port = typeof addr === 'object' && addr ? addr.port : 0
      httpServer = srv
      httpBaseUrl = `http://127.0.0.1:${port}`
      resolve(httpBaseUrl)
    })
  })
}

rl.on('close', () => {
  try { httpServer?.close() } catch {}
  for (const dispose of state.disposers) {
    try { dispose() } catch {}
  }
  process.exit(0)
})
