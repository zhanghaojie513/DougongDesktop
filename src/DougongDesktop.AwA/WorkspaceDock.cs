using DougongDesktop.App.Services;
using AwA.Arc.Dock;
using AwAUI.UI;
using DougongDesktop.Presentation;

namespace DougongDesktop.AwAFrontend;

public sealed partial class WorkspaceDock : Component
{
    private readonly Dictionary<string, DockWorkspace> _layouts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EventHandler<DockLayoutChangedEventArgs>> _layoutChangedHandlers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, WorkspaceTerminals> _terminals = new(DougongDesktop.Ui.Core.WorkspaceCatalog.PathComparer);
    public Action<DiskAction, string, bool> FileAction { get; set; } = null!;
    public WorkspaceDesktop Desktop { get; set; } = null!;
    // DockLayout remounts panes when splitting. Keep the active document's view choices.
    private readonly WorkspaceFiles.ViewOptions _fileView = new();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<WorkspaceFileDiff, WorkspaceDiffView.ViewOptions> _diffViews = new();
    private readonly State<int> _revision = new(0);

    public ConversationWorkspace Model { get; set; } = null!;

    public ArcExtensionHost Extensions { get; set; } = null!;
    private readonly Dictionary<string, ArcExtensionHost.Panel> _installed = new(StringComparer.Ordinal);
    private UIHost? _host;

    public Action<WorkspaceDock?>? Mounted { get; set; }
    private string LayoutKey => Model.Current is { } session ? "session:" + session.Id : "workspace:" + Model.Workspace;
    private DockWorkspace? Current => _layouts.GetValueOrDefault(LayoutKey);
    public WorkspaceBrowser? Browser { get; private set; }
    public string? Selected => Current?.ActivePaneId;
    public void Select(string id) => Current?.ActivatePane(id);

    private void BindBrowser(WorkspaceBrowser browser, bool mounted)
    {
        if (mounted) Browser = browser;
        else if (ReferenceEquals(Browser, browser)) Browser = null;
    }

    protected override void OnMount()
    {
        Mounted?.Invoke(this);
        Model.Changed += Refresh;
        Model.SessionDeleted += ForgetLayout;
        _host = Root?.Host;
        if (_host is not null) _host.Closed += Closed;
        Extensions.Changed += PanelsChanged;
        PanelsChanged();
    }

    private void PanelsChanged()
    {
        // Application shutdown unloads extensions before UIHost unmounts the Dock.
        // Preserve the arrangement that existed before those unload notifications.
        if (Extensions.IsDisposed) return;
        var next = Extensions.DockPanels.ToDictionary(panel => panel.Id, StringComparer.Ordinal);
        foreach (var (key, layout) in _layouts)
        {
            using var batch = layout.BeginBatch();
            var active = layout.ActivePaneId;
            foreach (var (id, old) in _installed)
                if (!next.TryGetValue(id, out var replacement) || !ReferenceEquals(replacement, old))
                    layout.ClosePane(id, force: true);
            var group = layout.FindGroupContaining("files") ?? layout.AllGroups().FirstOrDefault();
            if (group is null) continue;
            foreach (var panel in next.Values)
                if (layout.FindPane(panel.Id) is null)
                    group.AddPane(PluginPane(panel, key), activate: false);
            if (active != null && layout.FindPane(active) != null) layout.ActivatePane(active);
            else layout.ActivatePane("files");
        }
        _installed.Clear();
        foreach (var panel in next.Values) _installed.Add(panel.Id, panel);
        Refresh();
    }

    protected override void OnUnmount()
    {
        Flush();
        if (_host is not null)
        {
            _host.Closed -= Closed;
            _host = null;
        }
        Model.SessionDeleted -= ForgetLayout;
        Mounted?.Invoke(null);
        Model.Changed -= Refresh;
        Extensions.Changed -= PanelsChanged;
        foreach (var terminal in _terminals.Values) terminal.Dispose();
        _terminals.Clear();
        foreach (var (key, layout) in _layouts)
            if (_layoutChangedHandlers.Remove(key, out var handler))
                layout.Changed -= handler;
        _layoutChangedHandlers.Clear();
        _layouts.Clear();
        Browser = null;
    }

    protected override Node Build()
    {
        _ = _revision.Value;
        return new DockLayout { Workspace = GetLayout(), Class = "dg-dock-layout" };
    }

    private DockWorkspace GetLayout()
    {
        var session = Model.Current;
        var key = LayoutKey;
        if (!_layouts.TryGetValue(key, out var layout))
        {
            DockPane[] panes =
            [
                Pane("files", "文件", () => new WorkspaceFiles { Model = Model, Options = _fileView, FileAction = FileAction, Extensions = Extensions }),
                Pane("changes", "改动", () => new WorkspaceChanges
                {
                    Model = Model, FileAction = FileAction,
                    OptionsFor = diff => _diffViews.GetValue(diff, static _ => new()),
                }),
                Pane("plan", "计划", () => new WorkspacePlan { Model = Model }),
                Pane("context", "参考资料", () => session is null
                    ? new Text("打开会话后查看参考资料")
                    : new TaskContextPage { Key = session.Id, ViewModel = session.Context }),
                Pane("terminal", "终端", () => new WorkspaceTerminalPane { Terminals = Terminals() }),
                Pane("browser", "浏览器", () => new WorkspaceBrowser { Desktop = Desktop, Mounted = BindBrowser }),
                ..Extensions.DockPanels.Select(panel => PluginPane(panel, key))
            ];
            layout = RestoreLayout(key, panes);
            EventHandler<DockLayoutChangedEventArgs> handler = (_, _) =>
            {
                MarkLayout(key);
                if (key == LayoutKey) ReportMode(layout);
            };
            layout.Changed += handler;
            _layoutChangedHandlers[key] = handler;
            _layouts.Add(key, layout);
        }
        return layout;
    }

    private DockPane PluginPane(ArcExtensionHost.Panel panel, string key) =>
        Pane(panel.Id, panel.Title, () => new ExtensionView
        {
            Panel = panel, Workspace = Model.Workspace, SessionId = key.StartsWith("session:", StringComparison.Ordinal) ? key["session:".Length..] : null
        });

    private WorkspaceTerminals Terminals()
    {
        var workspace = Model.Workspace;
        if (!_terminals.TryGetValue(workspace, out var terminals))
        {
            terminals = new WorkspaceTerminals(workspace, Desktop, Preferences.TerminalFolders(workspace));
            terminals.SelectionChanged += () => MarkFolders(workspace);
            _terminals.Add(workspace, terminals);
        }
        return terminals;
    }

    public void OpenTerminal(string path)
    {
        if (Root?.Host?.Dispatcher is not { } dispatcher) return;
        var terminals = Terminals();
        terminals.Select(path);
        Select("terminal");
        terminals.Current.Start(dispatcher);
    }

    private static DockPane Pane(string id, string title, Func<Node> content) => new(id, title, content)
    {
        CanClose = false,
        CanFloat = true,
        CanAutoHide = false,
    };

    private void Refresh()
    {
        ReportMode(GetLayout());
        _revision.Value = _revision.Peek() + 1;
    }
}
