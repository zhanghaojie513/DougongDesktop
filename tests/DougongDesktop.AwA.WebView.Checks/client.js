window.__ModuleLoader__.load({
  id: 'webview-check',
  factory(require) {
    const React = require('react')
    return { apply(ctx) {
      for (const name of ['conversation.view', 'sidebar.right.pane.tab', 'plugins.bundle.config', 'main']) {
        ctx.get('slots').register({ name, id: 'sample' }, props =>
          React.createElement('button', { id: 'probe', onClick: () => document.body.dataset.clicked = 'yes' },
            [name, props.sessionId, props.host, props.view || ''].join('|')))
      }
    } }
  }
})
