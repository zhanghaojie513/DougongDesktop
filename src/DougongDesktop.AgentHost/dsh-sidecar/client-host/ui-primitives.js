/**
 * Lightweight browser shim for @deepseek-ai/dsh-client-ui-primitives
 * Gives real DSH plugins (dsh-context and other community bundles) the exact
 * React primitives, hooks, icons, Tooltip, Menu, StateDot, JsonTree, and MarkdownText
 * they expect when running inside Dougong Desktop's WebView host.
 */
(function () {
  function buildUiPrimitives(React, ReactDOM) {
    const h = React.createElement
    const { useState, useEffect, useRef } = React

    function makeIcon(paths, viewBox = '0 0 24 24') {
      return function DshIcon(props) {
        const size = props?.size ?? props?.width ?? 16
        return h(
          'svg',
          {
            width: size,
            height: size,
            viewBox,
            fill: 'none',
            stroke: 'currentColor',
            strokeWidth: 1.75,
            strokeLinecap: 'round',
            strokeLinejoin: 'round',
            className: props?.className,
            style: props?.style,
            'aria-hidden': 'true',
          },
          ...paths.map((d, i) =>
            typeof d === 'string'
              ? h('path', { key: i, d })
              : h(d.tag, { key: i, ...d.attrs }),
          ),
        )
      }
    }

    const IconUsersOutlineRegular = makeIcon([
      'M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2',
      { tag: 'circle', attrs: { cx: '9', cy: '7', r: '4' } },
      'M22 21v-2a4 4 0 0 0-3-3.87',
      'M16 3.13a4 4 0 0 1 0 7.75',
    ])
    const IconAgentPresetOutlineRegular = makeIcon([
      { tag: 'rect', attrs: { x: '3', y: '6', width: '18', height: '13', rx: '3' } },
      'M12 2v4',
      { tag: 'circle', attrs: { cx: '9', cy: '12', r: '1.2' } },
      { tag: 'circle', attrs: { cx: '15', cy: '12', r: '1.2' } },
    ])
    const IconChecklistOutlineRegular = makeIcon([
      'M9 6h11', 'M9 12h11', 'M9 18h11',
      'M4 6l1.2 1.2L7.5 4.8', 'M4 12l1.2 1.2L7.5 10.8', 'M4 18l1.2 1.2L7.5 16.8',
    ])
    const IconPanelLeftOutlineRegular = makeIcon([
      { tag: 'rect', attrs: { x: '3', y: '3', width: '18', height: '18', rx: '2' } },
      'M9 3v18',
    ])
    const IconQueueOutlineRegular = makeIcon([
      'M4 6h16', 'M4 12h16', 'M4 18h10',
    ])
    const IconRightUpOutlineRegular = makeIcon([
      'M7 17L17 7', 'M7 7h10v10',
    ])
    const GenericIcon = makeIcon([
      { tag: 'circle', attrs: { cx: '12', cy: '12', r: '8' } },
    ])

    function Tooltip(props) {
      const label = typeof props?.label === 'string' ? props.label : undefined
      return h(
        'span',
        {
          title: label,
          style: { display: 'inline-flex', alignItems: 'center' },
        },
        props?.children ?? null,
      )
    }

    function StateDot(props) {
      const st = props?.state || 'idle'
      const size = typeof props?.size === 'number' ? props.size : 8
      const color = st === 'ongoing' || st === 'running'
        ? 'var(--dsw-alias-state-business-primary)'
        : st === 'done' || st === 'completed' || st === 'success'
          ? 'var(--dsw-alias-state-success-primary)'
          : st === 'error' || st === 'failed'
            ? 'var(--dsw-alias-state-error-primary)'
            : 'var(--dsw-alias-label-tertiary)'
      return h('span', {
        className: props?.className,
        style: {
          display: 'inline-block',
          width: `${size}px`,
          height: `${size}px`,
          borderRadius: '999px',
          background: color,
          flexShrink: 0,
          ...(props?.style || {}),
        },
      })
    }

    function useDismissOnOutsidePointer(ref, open, onDismiss) {
      useEffect(() => {
        if (!open) return
        const onDown = (ev) => {
          const el = ref?.current
          if (el && !el.contains(ev.target)) {
            onDismiss?.()
          }
        }
        const onKey = (ev) => {
          if (ev.key === 'Escape') onDismiss?.()
        }
        document.addEventListener('pointerdown', onDown, true)
        document.addEventListener('keydown', onKey, true)
        return () => {
          document.removeEventListener('pointerdown', onDown, true)
          document.removeEventListener('keydown', onKey, true)
        }
      }, [ref, open, onDismiss])
    }

    function Menu(props) {
      const wrapRef = useRef(null)
      const open = Boolean(props?.open)
      useDismissOnOutsidePointer(wrapRef, open, props?.onClose)
      const items = Array.isArray(props?.items) ? props.items : []
      return h(
        'span',
        { ref: wrapRef, style: { position: 'relative', display: 'inline-flex' } },
        props?.anchor ?? null,
        open
          ? h(
              'div',
              {
                role: 'menu',
                style: {
                  position: 'absolute',
                  [props?.side === 'top' ? 'bottom' : 'top']: 'calc(100% + 4px)',
                  [props?.align === 'end' ? 'right' : 'left']: 0,
                  zIndex: 9999,
                  minWidth: '168px',
                  padding: '4px',
                  borderRadius: '10px',
                  background: 'var(--dsw-alias-bg-layer-2)',
                  border: '1px solid var(--dsw-alias-border-l3)',
                  boxShadow: 'var(--dsw-shadow-lv2)',
                },
              },
              ...items.map((item, idx) => {
                if (!item || item.type === 'separator') {
                  return h('div', {
                    key: `sep-${idx}`,
                    style: { height: '1px', margin: '4px 6px', background: 'var(--dsw-alias-border-l2)' },
                  })
                }
                const id = item.id ?? item.value ?? String(idx)
                const selected = id === props?.selectedId
                return h(
                  'button',
                  {
                    key: id,
                    type: 'button',
                    role: 'menuitem',
                    disabled: Boolean(item.disabled),
                    onClick: () => {
                      if (typeof item.onSelect === 'function') item.onSelect(id)
                      props?.onSelect?.(id)
                    },
                    style: {
                      display: 'flex',
                      alignItems: 'center',
                      justifyContent: 'space-between',
                      gap: '8px',
                      width: '100%',
                      padding: '6px 10px',
                      border: 'none',
                      borderRadius: '6px',
                      background: selected ? 'var(--dsw-alias-interactive-bg-active)' : 'transparent',
                      color: 'var(--dsw-alias-label-primary)',
                      fontSize: '12.5px',
                      textAlign: 'left',
                      cursor: item.disabled ? 'default' : 'pointer',
                    },
                  },
                  h('span', null, item.label ?? String(id)),
                  selected ? h('span', { style: { color: 'var(--dsw-alias-state-business-primary)' } }, '✓') : null,
                )
              }),
            )
          : null,
      )
    }

    function JsonTree(props) {
      const [collapsed, setCollapsed] = useState(false)
      let pretty = ''
      try {
        pretty = typeof props?.data === 'string' ? props.data : JSON.stringify(props?.data, null, 2)
      } catch {
        pretty = String(props?.data)
      }
      return h(
        'div',
        {
          style: {
            borderRadius: '8px',
            border: '1px solid var(--dsw-alias-border-l2)',
            background: 'var(--dsw-alias-bg-module-platform)',
            overflow: 'hidden',
          },
        },
        h(
          'div',
          {
            style: {
              display: 'flex',
              justifyContent: 'space-between',
              alignItems: 'center',
              padding: '4px 10px',
              borderBottom: collapsed ? 'none' : '1px solid var(--dsw-alias-border-l1)',
              fontSize: '11.5px',
              color: 'var(--dsw-alias-label-secondary)',
            },
          },
          h('span', null, props?.label || 'JSON'),
          h(
            'button',
            {
              type: 'button',
              onClick: () => setCollapsed(v => !v),
              style: { border: 'none', background: 'transparent', color: 'inherit', cursor: 'pointer', fontSize: '11px' },
            },
            collapsed ? '展开' : '收起',
          ),
        ),
        !collapsed
          ? h(
              'pre',
              {
                style: {
                  margin: 0,
                  padding: '8px 10px',
                  fontFamily: 'var(--dsw-font-family-mono)',
                  fontSize: '11.5px',
                  overflow: 'auto',
                  maxHeight: '320px',
                  whiteSpace: 'pre-wrap',
                  wordBreak: 'break-word',
                },
              },
              pretty,
            )
          : null,
      )
    }

    function MarkdownText(props) {
      const text = typeof props?.content === 'string'
        ? props.content
        : typeof props?.text === 'string'
          ? props.text
          : typeof props?.children === 'string'
            ? props.children
            : ''
      return h(
        'div',
        {
          className: props?.className,
          style: {
            whiteSpace: 'pre-wrap',
            wordBreak: 'break-word',
            fontSize: '12.5px',
            lineHeight: 1.55,
            ...(props?.style || {}),
          },
        },
        text,
      )
    }

    function useCodeHighlighter() {
      return null
    }

    async function writeClipboard(text) {
      const str = String(text ?? '')
      try {
        if (navigator.clipboard && typeof navigator.clipboard.writeText === 'function') {
          await navigator.clipboard.writeText(str)
          return true
        }
      } catch {}
      try {
        const ta = document.createElement('textarea')
        ta.value = str
        ta.style.position = 'fixed'
        ta.style.opacity = '0'
        document.body.appendChild(ta)
        ta.select()
        document.execCommand('copy')
        document.body.removeChild(ta)
        return true
      } catch {
        return false
      }
    }

    const exportsObj = {
      __esModule: true,
      IconUsersOutlineRegular,
      IconAgentPresetOutlineRegular,
      IconChecklistOutlineRegular,
      IconPanelLeftOutlineRegular,
      IconQueueOutlineRegular,
      IconRightUpOutlineRegular,
      Tooltip,
      Menu,
      StateDot,
      JsonTree,
      MarkdownText,
      useCodeHighlighter,
      useDismissOnOutsidePointer,
      writeClipboard,
    }

    return new Proxy(exportsObj, {
      get(target, prop) {
        if (prop in target) return target[prop]
        if (typeof prop === 'string' && prop.startsWith('Icon')) return GenericIcon
        return undefined
      },
    })
  }

  window.__DSH_BUILD_UI_PRIMITIVES__ = buildUiPrimitives
})()
