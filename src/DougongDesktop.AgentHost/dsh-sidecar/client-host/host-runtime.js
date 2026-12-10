/**
 * Dougong Desktop — DSH Web Client Runtime Host
 *
 * Loads real third-party DSH client bundles (`lib/client.js`, which call
 * `window.__ModuleLoader__.load({ id, factory })`), provides real React 19,
 * @deepseek-ai/dsh-client-ui-primitives, and a live DSH Cordis Client Context
 * (slots, locale, sessions, connection, uiConversation, uiWorkspace, sidebarRight,
 * pluginNavigation, configForms), and mounts the requested slot directly into #root.
 */
(function () {
  const params = new URLSearchParams(window.location.search)
  const initialState = {
    bundle: params.get('bundle') || 'dsh-context',
    slot: params.get('slot') || 'main',
    slotId: params.get('id') || '',
    sessionId: params.get('sessionId') || '',
    theme: params.get('theme') || 'light',
    lang: params.get('lang') || 'zh',
  }

  function applyTheme(theme) {
    if (theme === 'dark') document.body.setAttribute('data-ds-dark-theme', 'true')
    else document.body.removeAttribute('data-ds-dark-theme')
  }
  applyTheme(initialState.theme)

  // ── 1. Synchronous CJS loader for vendored React 19 production modules ──
  const cjsSources = window.__DSH_VENDOR_SOURCES__ || {}
  const cjsCache = new Map()

  function cjsRequire(id) {
    if (cjsCache.has(id)) return cjsCache.get(id).exports
    if (id === '@deepseek-ai/dsh-client-ui-primitives') {
      const mod = { exports: window.__DSH_BUILD_UI_PRIMITIVES__(cjsRequire('react'), cjsRequire('react-dom')) }
      cjsCache.set(id, mod)
      return mod.exports
    }
    const factory = cjsSources[id]
    if (!factory) {
      console.warn('[dsh-client-host] Unknown module requested:', id)
      return {}
    }
    const mod = { exports: {} }
    cjsCache.set(id, mod)
    factory(mod, mod.exports, cjsRequire)
    return mod.exports
  }

  const React = cjsRequire('react')
  const ReactDOM = cjsRequire('react-dom')
  const ReactDOMClient = cjsRequire('react-dom/client')
  const h = React.createElement

  // ── 2. DSH window.__ModuleLoader__ contract ─────────────────────────────
  const loadedPlugins = new Map()
  window.__ModuleLoader__ = {
    load(spec) {
      if (!spec || typeof spec.factory !== 'function') return
      const exported = spec.factory(cjsRequire)
      const key = spec.id || exported?.name || initialState.bundle
      loadedPlugins.set(key, exported)
      return exported
    },
  }

  // ── 3. Reactive Host State (sessions, projections, active slot/session) ─
  const hostState = { ...initialState }
  const hostListeners = new Set()
  const sessionListListeners = new Set()
  const sessionsListeners = new Set()
  const localeListeners = new Set()
  const slotListeners = new Set()

  let sessionsData = {
    ids: [],
    byId: {},
  }

  function notify(set) {
    for (const fn of [...set]) {
      try { fn() } catch (e) { console.error('[dsh-client-host] listener error', e) }
    }
  }

  async function fetchHostSessions() {
    try {
      const res = await fetch('/__dsh_host__/sessions', { cache: 'no-store' })
      if (!res.ok) return
      const payload = await res.json()
      const list = Array.isArray(payload?.sessions) ? payload.sessions : []
      const ids = []
      const byId = {}
      for (const s of list) {
        if (!s || typeof s.id !== 'string') continue
        ids.push(s.id)
        byId[s.id] = {
          id: s.id,
          title: s.title || s.id,
          displayTitle: s.title || s.id,
          cwd: s.cwd || '',
          createdAt: s.createdAt || Date.now(),
          updatedAt: s.updatedAt || Date.now(),
          archived: false,
          projectionValues: s.projectionValues || {},
        }
      }
      sessionsData = { ids, byId }
      if (!hostState.sessionId && ids.length > 0) {
        hostState.sessionId = ids[0]
      }
      notify(sessionListListeners)
      notify(sessionsListeners)
      notify(hostListeners)
    } catch (e) {
      console.warn('[dsh-client-host] failed to fetch sessions', e)
    }
  }

  async function postHostAction(action) {
    try {
      await fetch('/__dsh_host__/action', {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify(action),
      })
    } catch {}
  }

  // ── 4. Full DSH Client Cordis Context ───────────────────────────────────
  const dicts = new Map() // ns -> { [lang]: { [k]: text } }
  const slotMap = new Map() // slotName -> Array<{ options, render }>
  const disposers = []

  function track(fn) {
    if (typeof fn === 'function') disposers.push(fn)
    return typeof fn === 'function' ? fn : () => {}
  }

  const localeService = {
    register(ns, bundleDicts) {
      dicts.set(ns, bundleDicts || {})
      notify(localeListeners)
      return () => {
        dicts.delete(ns)
        notify(localeListeners)
      }
    },
    getLocale() {
      return { active: hostState.lang || 'zh' }
    },
    subscribe(fn) {
      localeListeners.add(fn)
      return () => localeListeners.delete(fn)
    },
    bind(ns) {
      return (key, vars) => {
        const d = dicts.get(ns) || {}
        const lang = hostState.lang || 'zh'
        const table = d[lang] || d['zh-CN'] || d['zh'] || d['en'] || {}
        const fallback = d['en'] || {}
        let text = table[key] ?? fallback[key] ?? key
        if (typeof text === 'string' && vars && typeof vars === 'object') {
          text = text.replace(/\{([a-zA-Z0-9_]+)\}/g, (_, k) =>
            vars[k] !== undefined && vars[k] !== null ? String(vars[k]) : `{${k}}`,
          )
        }
        return text
      }
    },
  }

  const slotsService = {
    inject(_name, factory) {
      try {
        const cleanup = typeof factory === 'function' ? factory() : undefined
        return track(cleanup)
      } catch (e) {
        console.warn('[dsh-client-host] slot inject error', _name, e)
        return () => {}
      }
    },
    register(options, render) {
      const name = options?.name || 'main'
      if (!slotMap.has(name)) slotMap.set(name, [])
      const entry = { options: options || {}, render }
      slotMap.get(name).push(entry)
      slotMap.get(name).sort((a, b) => (a.options?.order ?? 100) - (b.options?.order ?? 100))
      notify(slotListeners)
      return () => {
        const arr = slotMap.get(name)
        if (!arr) return
        const idx = arr.indexOf(entry)
        if (idx >= 0) arr.splice(idx, 1)
        notify(slotListeners)
      }
    },
    entries(name) {
      return slotMap.get(name) || []
    },
    list(name) {
      return slotMap.get(name) || []
    },
    subscribe(fn) {
      slotListeners.add(fn)
      return () => slotListeners.delete(fn)
    },
  }

  const sessionsService = {
    getSnapshot: () => ({ current: hostState.sessionId || undefined }),
    subscribe: (fn) => {
      sessionsListeners.add(fn)
      return () => sessionsListeners.delete(fn)
    },
    list: {
      getSnapshot: () => sessionsData,
      subscribe: (fn) => {
        sessionListListeners.add(fn)
        return () => sessionListListeners.delete(fn)
      },
    },
    refresh: () => fetchHostSessions(),
    refreshProjections: () => fetchHostSessions(),
    select: (sessionId) => {
      if (typeof sessionId === 'string' && sessionId) {
        hostState.sessionId = sessionId
        notify(sessionsListeners)
        notify(hostListeners)
        void postHostAction({ type: 'select-session', sessionId })
      }
    },
  }

  const connectionService = {
    rpc: {
      async call(method, rpcParams) {
        const res = await fetch('/api/rpc', {
          method: 'POST',
          headers: { 'content-type': 'application/json' },
          body: JSON.stringify({ method, params: rpcParams }),
        })
        return res.json()
      },
    },
  }

  const clientServices = new Map([
    ['slots', slotsService],
    ['locale', localeService],
    ['sessions', sessionsService],
    ['connection', connectionService],
    ['uiConversation', {
      imageUrl: () => '',
      selectTab: (tabId) => void postHostAction({ type: 'select-tab', tabId }),
    }],
    ['uiWorkspace', {
      openResource: (uri) => void postHostAction({ type: 'open-resource', uri }),
    }],
    ['sidebarRight', {
      openTab: (id) => void postHostAction({ type: 'open-right-tab', id }),
    }],
    ['sidebarRightTabs', {
      register: () => () => {},
    }],
    ['pluginNavigation', {
      openBundle: (name) => void postHostAction({ type: 'open-bundle', name }),
    }],
    ['inputTriggers', {
      register: () => () => {},
    }],
    ['configForms', (() => {
      const forms = new Map()
      function getForm(name) {
        const key = String(name || initialState.bundle)
        if (forms.has(key)) return forms.get(key)
        const storageKey = `dsh.configForm.${key}`
        let value = {}
        try {
          const raw = window.localStorage?.getItem(storageKey)
          if (raw) value = JSON.parse(raw) || {}
        } catch {}
        const listeners = new Set()
        let snap = { status: 'ready', writable: true, value }
        const emit = () => {
          snap = { status: 'ready', writable: true, value: { ...value } }
          for (const fn of [...listeners]) {
            try { fn() } catch {}
          }
        }
        const form = {
          getSnapshot: () => snap,
          subscribe(fn) {
            listeners.add(fn)
            return () => listeners.delete(fn)
          },
          async set(field, nextVal) {
            value = { ...value, [field]: nextVal }
            try { window.localStorage?.setItem(storageKey, JSON.stringify(value)) } catch {}
            emit()
            return { ok: true }
          },
          async patch(partial) {
            if (partial && typeof partial === 'object') {
              value = { ...value, ...partial }
              try { window.localStorage?.setItem(storageKey, JSON.stringify(value)) } catch {}
              emit()
            }
            return { ok: true }
          },
        }
        forms.set(key, form)
        return form
      }
      return {
        get: getForm,
        whileServed(_names, cb) {
          try { return typeof cb === 'function' ? track(cb()) : () => {} } catch { return () => {} }
        },
      }
    })()],
  ])

  const clientCtx = new Proxy(
    {
      fiber: { name: `client:${initialState.bundle}` },
      get: (name) => clientServices.get(name),
      on: () => () => {},
      effect: (fn) => {
        try {
          return track(fn?.())
        } catch (e) {
          console.warn('[dsh-client-host] effect error', e)
          return () => {}
        }
      },
      inject: (deps, cb) => {
        const list = Array.isArray(deps) ? deps : []
        if (list.every(d => clientServices.has(d)) && typeof cb === 'function') {
          try {
            return track(cb(clientCtx))
          } catch (e) {
            console.warn('[dsh-client-host] inject error', list, e)
          }
        }
        return () => {}
      },
      logger: Object.assign(
        () => ({ info: console.info, warn: console.warn, error: console.error, debug: console.debug }),
        { info: console.info, warn: console.warn, error: console.error, debug: console.debug },
      ),
    },
    {
      get(target, prop) {
        if (prop in target) return target[prop]
        if (typeof prop === 'string' && clientServices.has(prop)) return clientServices.get(prop)
        return undefined
      },
    },
  )

  // ── 5. React Host Shell + ErrorBoundary ─────────────────────────────────
  class PluginErrorBoundary extends React.Component {
    constructor(props) {
      super(props)
      this.state = { error: null }
    }
    static getDerivedStateFromError(error) {
      return { error }
    }
    render() {
      if (this.state.error) {
        return h(
          'div',
          { className: 'dsh-host-status' },
          h(
            'div',
            { className: 'dsh-host-error' },
            h('strong', null, `DSH 插件视图渲染异常（${hostState.bundle}）`),
            h('pre', null, String(this.state.error?.stack || this.state.error)),
          ),
        )
      }
      return this.props.children
    }
  }

  function makeUseProjection(sessionId) {
    return function useProjection(key) {
      const snap = React.useSyncExternalStore(
        sessionsService.list.subscribe,
        sessionsService.list.getSnapshot,
      )
      const s = sessionId ? snap.byId[sessionId] : undefined
      return s?.projectionValues?.[key] ?? null
    }
  }

  function makeUseSessions() {
    return function useSessions(selector) {
      const snap = React.useSyncExternalStore(
        sessionsService.list.subscribe,
        sessionsService.list.getSnapshot,
      )
      return typeof selector === 'function' ? selector(snap) : snap
    }
  }

  function pickSlotEntry() {
    const requestedSlot = hostState.slot
    const requestedId = hostState.slotId
    const list = slotMap.get(requestedSlot) || []
    if (list.length > 0) {
      if (requestedId) {
        const match = list.find(e => e.options?.id === requestedId || e.options?.key === requestedId)
        if (match) return match
      }
      return list[0]
    }
    // Fallback: first main or conversation.view slot registered by the plugin
    for (const fallback of ['main', 'conversation.view', 'sidebar.right.pane.tab']) {
      const arr = slotMap.get(fallback)
      if (arr && arr.length > 0) return arr[0]
    }
    return null
  }

  function HostApp() {
    const [, setTick] = React.useState(0)
    React.useEffect(() => {
      const bump = () => setTick(t => t + 1)
      hostListeners.add(bump)
      slotListeners.add(bump)
      return () => {
        hostListeners.delete(bump)
        slotListeners.delete(bump)
      }
    }, [])

    const entry = pickSlotEntry()
    if (!entry || typeof entry.render !== 'function') {
      const available = [...slotMap.entries()].map(([k, v]) => `${k}(${v.length})`).join(', ')
      return h(
        'div',
        { className: 'dsh-host-status' },
        h('div', null, `插件 ${hostState.bundle} 已加载，但未找到槽位「${hostState.slot}${hostState.slotId ? ':' + hostState.slotId : ''}」`),
        available ? h('div', { style: { fontSize: '12px' } }, `已注册槽位：${available}`) : null,
      )
    }

    const injected = typeof entry.options?.inject === 'function'
      ? (entry.options.inject(hostState.sessionId || '') || {})
      : {}
    const injectedHooks = {}
    if (injected && typeof injected.hooks === 'object' && injected.hooks !== null) {
      for (const [hookKey, store] of Object.entries(injected.hooks)) {
        if (!store || typeof store.subscribe !== 'function' || typeof store.getSnapshot !== 'function') continue
        const cap = hookKey.charAt(0).toUpperCase() + hookKey.slice(1)
        injectedHooks[`use${cap}`] = (selector) => {
          const snap = React.useSyncExternalStore(store.subscribe, store.getSnapshot)
          return typeof selector === 'function' ? selector(snap) : snap
        }
      }
    }
    const injectedExtras = {}
    if (injected && typeof injected === 'object') {
      for (const [k, v] of Object.entries(injected)) {
        if (k !== 'hooks') injectedExtras[k] = v
      }
    }

    const slotProps = {
      sessionId: hostState.sessionId || '',
      view: hostState.slot === 'plugins.bundle.config' ? 'page' : undefined,
      host: hostState.slot === 'sidebar.right.pane.tab' ? 'sidebar' : 'tab',
      useProjection: makeUseProjection(hostState.sessionId || ''),
      useSessions: makeUseSessions(),
      ...injectedExtras,
      ...injectedHooks,
    }

    return h(
      PluginErrorBoundary,
      { key: `${hostState.bundle}:${hostState.slot}:${hostState.slotId}:${hostState.sessionId}` },
      h(
        'div',
        {
          'data-conversation-scroll': 'true',
          'data-dsh-plugin-root': hostState.bundle,
          style: { flex: 1, minHeight: 0, width: '100%', height: '100%', overflow: 'auto' },
        },
        entry.render(slotProps),
      ),
    )
  }

  // Allow native Avalonia shell to live-update session/theme/slot without page reload
  window.__DSH_HOST_UPDATE__ = function updateHost(patch) {
    if (!patch || typeof patch !== 'object') return
    if (typeof patch.theme === 'string') {
      hostState.theme = patch.theme
      applyTheme(patch.theme)
    }
    if (typeof patch.lang === 'string' && patch.lang !== hostState.lang) {
      hostState.lang = patch.lang
      notify(localeListeners)
    }
    if (typeof patch.sessionId === 'string') hostState.sessionId = patch.sessionId
    if (typeof patch.slot === 'string') hostState.slot = patch.slot
    if (typeof patch.slotId === 'string') hostState.slotId = patch.slotId
    notify(sessionsListeners)
    notify(hostListeners)
    void fetchHostSessions()
  }

  // Expose registered slots for diagnostics
  window.__DSH_HOST_DIAGNOSTICS__ = () => ({
    bundle: hostState.bundle,
    slot: hostState.slot,
    slotId: hostState.slotId,
    sessionId: hostState.sessionId,
    registeredSlots: [...slotMap.entries()].map(([name, arr]) => ({
      name,
      entries: arr.map(e => ({
        id: e.options?.id || e.options?.key || '',
        label: typeof e.options?.label === 'function' ? e.options.label() : (e.options?.label || ''),
      })),
    })),
  })

  // ── 6. Boot: fetch sessions -> load plugin client.js -> apply -> mount ──
  async function boot() {
    const rootEl = document.getElementById('root')
    const reactRoot = ReactDOMClient.createRoot(rootEl)
    reactRoot.render(h('div', { className: 'dsh-host-status' }, `正在加载 DSH 插件界面（${hostState.bundle}）…`))

    await fetchHostSessions()

    try {
      await new Promise((resolve, reject) => {
        const script = document.createElement('script')
        script.src = `/__dsh_bundles__/${encodeURIComponent(hostState.bundle)}/client.js`
        script.onload = resolve
        script.onerror = () => reject(new Error(`无法加载插件前端脚本：${script.src}`))
        document.head.appendChild(script)
      })

      const plugin = loadedPlugins.get(hostState.bundle) || [...loadedPlugins.values()][0]
      if (!plugin || typeof plugin.apply !== 'function') {
        throw new Error(`插件 ${hostState.bundle} 的 client.js 未导出 apply(ctx)`)
      }
      await plugin.apply(clientCtx)

      // Notify sidecar of the slots this plugin actually registered
      void postHostAction({
        type: 'slots-discovered',
        bundle: hostState.bundle,
        slots: window.__DSH_HOST_DIAGNOSTICS__().registeredSlots,
      })

      reactRoot.render(h(HostApp))
      setInterval(() => void fetchHostSessions(), 10000)
    } catch (err) {
      reactRoot.render(
        h(
          'div',
          { className: 'dsh-host-status' },
          h(
            'div',
            { className: 'dsh-host-error' },
            h('strong', null, `加载 DSH 插件前端失败（${hostState.bundle}）`),
            h('pre', null, String(err?.stack || err)),
          ),
        ),
      )
    }
  }

  void boot()
})()
