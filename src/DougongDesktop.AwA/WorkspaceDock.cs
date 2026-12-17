using DougongDesktop.App.Services;
using AwA.Arc.Dock;
using AwAUI.UI;
using DougongDesktop.Presentation;

namespace DougongDesktop.AwAFrontend;

public sealed class WorkspaceDock : Component
{
    private readonly Dictionary<string, DockWorkspace> _layouts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, WorkspaceTerminals> _terminals = new(DougongDesktop.Ui.Core.WorkspaceCatalog.PathComparer);
    public Action<DiskAction, string, bool> FileAction { get; set; } = null!;
    public WorkspaceDesktop Desktop { get; set; } = null!;
    private readonly State<int> _revision = new(0);

    public ConversationWorkspace Model { get; set; } = null!;

    public ArcExtensionHost Extensions { get; set; } = null!;
    private readonly Dictionary<string, ArcExtensionHost.Panel> _installed = new(StringComparer.Ordinal);

    public Action<WorkspaceDock?>? Mounted { get; set; }
    private DockWorkspace? Current => _layouts.GetValueOrDefault(Model.Current?.Id ?? "");
    public WorkspaceBrowser? Browser { get; private set; }
    public string? Selected => Current?.ActivePaneId;
    public void Select(string id) => Current?.ActivatePane(id);

    protected override void OnMount()
    {
        Mounted?.Invoke(this);
        Model.Changed += Refresh;
        Extensions.Changed += PanelsChanged;
        PanelsChanged();
    }

    private void PanelsChanged()
    {
        var next = Extensions.DockPanels.ToDictionary(panel => panel.Id, StringComparer.Ordinal);
        foreach (var (session, layout) in _layouts)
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
                    group.AddPane(PluginPane(panel, session), activate: false);
            if (active != null && layout.FindPane(active) != null) layout.ActivatePane(active);
            else layout.ActivatePane("files");
        }
        _installed.Clear();
        foreach (var panel in next.Values) _installed.Add(panel.Id, panel);
        Refresh();
    }

    protected override void OnUnmount()
    {
        Mounted?.Invoke(null);
        Model.Changed -= Refresh;
        Extensions.Changed -= PanelsChanged;
        foreach (var terminal in _terminals.Values) terminal.Dispose();
        _terminals.Clear();
        _layouts.Clear();
    }

    protected override Node Build()
    {
        _ = _revision.Value;
        var session = Model.Current;
        var key = session?.Id ?? "";
        if (!_layouts.TryGetValue(key, out var layout))
        {
            layout = new DockWorkspace
            {
                Root = new DockGroup([
                    Pane("files", "文件", () => new WorkspaceFiles { Model = Model, FileAction = FileAction, Extensions = Extensions }),
                    Pane("changes", "改动", () => new WorkspaceChanges { Model = Model, FileAction = FileAction }),
                    Pane("plan", "计划", () => new WorkspacePlan { Model = Model }),
                    Pane("context", "参考资料", () => session is null
                        ? new Text("打开会话后查看参考资料")
                        : new TaskContextPage { ViewModel = session.Context }),
                    Pane("terminal", "终端", () => new WorkspaceTerminalPane { Terminals = Terminals() }),
                    Pane("browser", "浏览器", () => new WorkspaceBrowser { Mounted = browser => Browser = browser }),
                    ..Extensions.DockPanels.Select(panel => PluginPane(panel, key))
                ]),
            };
            layout.ActivatePane("files");
            _layouts.Add(key, layout);
        }
        return new DockLayout { Workspace = layout, Class = "dg-dock-layout" };
    }

    private DockPane PluginPane(ArcExtensionHost.Panel panel, string session) =>
        Pane(panel.Id, panel.Title, () => new ExtensionView
        {
            Panel = panel, Workspace = Model.Workspace, SessionId = session.Length == 0 ? null : session
        });

    private WorkspaceTerminals Terminals()
    {
        if (!_terminals.TryGetValue(Model.Workspace, out var terminals))
            _terminals.Add(Model.Workspace, terminals = new WorkspaceTerminals(Model.Workspace, Desktop));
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

    private void Refresh() => _revision.Value = _revision.Peek() + 1;
}
