using AwA.Arc;
using AwAUI.Svg;
using AwAUI.UI;
using DougongDesktop.Ui.Core;

namespace DougongDesktop.AwAFrontend;

public partial class ConversationWorkspacePage
{
    private readonly HashSet<string> _collapsed = new(WorkspaceCatalog.PathComparer);
    private string? _editPath;
    private bool _removing;
    private readonly State<string> _workspaceTitle = new("");
    private string? _sidebarError;
    private string SidebarContainerClass => _drawer.Value ? SidebarClass + " sidebar-drawer" : SidebarClass;
    private static Node SearchLeadingIcon => new Icon { Document = DesktopIcons.Search, Size = DesktopIcons.HintSize };
    private string ModeLabel => Preferences.ListMode switch
    {
        SessionListMode.Grouped => "按工作区",
        SessionListMode.WorkspaceTree => "工作区树",
        _ => "单列表"
    };
    private SvgDocument ModeIcon => Preferences.ListMode switch
    {
        SessionListMode.Grouped => DesktopIcons.Folder,
        SessionListMode.WorkspaceTree => DesktopIcons.Layers,
        _ => DesktopIcons.List
    };
    private string OrderLabel => Preferences.OrderBy == SessionOrderBy.Manual ? "手动排序" : "最近更新";
    private SvgDocument OrderIcon => Preferences.OrderBy == SessionOrderBy.Manual
        ? ArcIcons.ChevronsUpDown
        : ArcIcons.Clock;
    private SvgDocument FilterIcon => Preferences.ArchiveFilter == "only"
        ? DesktopIcons.Archive
        : ArcIcons.ListFilter;
    private int RecentFolderCount => RecentFolders.Count();
    private string WorkspaceName(string path) => WorkspaceCatalog.DisplayNameOf(path, Preferences.WorkspaceTitles);
    private string FolderLabel(string path) =>
        Preferences.WorkspaceTitles.TryGetValue(WorkspaceCatalog.NormalizePath(path), out var name) ? $"{name} · {path}" : path;
    private string GroupTooltip(SidebarGroup group) => group.Path.Length > 0 ? FolderLabel(group.Path) : group.Name;
    private bool Hidden(string path) => Preferences.DeletedWorkspaces.Contains(WorkspaceCatalog.NormalizePath(path));

    private void CloseDrawerIfOpen()
    {
        if (_drawer.Peek()) _drawer.Value = false;
    }

    private void OpenPluginsFromSidebar() { CloseDrawerIfOpen(); Plugins(); }
    private void OpenTasksFromSidebar() { CloseDrawerIfOpen(); Tasks(); }
    private void OpenSessionDataFromSidebar() { CloseDrawerIfOpen(); SessionData(); }
    private void OpenSettingsFromSidebar() { CloseDrawerIfOpen(); Settings(); }
    private void VisitFromSidebar(string folder) { CloseDrawerIfOpen(); Visit(folder); }
    private void ShowLauncherFromSidebar(string id) { CloseDrawerIfOpen(); Show(id); }

    private sealed record SidebarGroup(string Path, string Name, int Depth, IReadOnlyList<SessionSummary> Sessions, bool Closed)
    {
        public string CountLabel => Sessions.Count.ToString();
        public string AriaLabel => $"{Name}，{Sessions.Count} 个会话";
        public string Indent => $"padding-left: {Math.Min(Depth, 6) * 12}px";
        public ContextMenuTarget? Target => Path.Length == 0 ? null :
            new(ContextMenuSurfaces.SidebarWorkspace, Path, Name, true);
    }

    private IEnumerable<SidebarGroup> Groups()
    {
        var p = Preferences;
        var filter = WorkspaceCatalog.ParseArchivedFilter(p.ArchiveFilter);
        var known = p.RecentWorkspaces.Prepend(Model.Workspace);
        var query = Model.Query.Trim();
        if (query.Length > 0 || p.ListMode == SessionListMode.Flat)
        {
            var rows = WorkspaceCatalog.FlattenSessions(Model.Sessions, p.OrderBy, filter, p.Pinned, p.Archived, p.ManualOrder);
            if (query.Length > 0)
                rows = rows.Where(s => s.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    s.Workspace.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    WorkspaceName(s.Workspace).Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    Hit(s.Id) != null).ToArray();
            if (rows.Count > 0) yield return new("", "", 0, rows, false);
        }
        else if (p.ListMode == SessionListMode.Grouped)
        {
            foreach (var group in WorkspaceCatalog.GroupSessions(Model.Sessions, Model.Workspace, known,
                         p.OrderBy, filter, p.Pinned, p.Archived, p.ManualOrder, p.WorkspaceTitles, p.DeletedWorkspaces))
                yield return new(group.WorkspacePath, group.DisplayName, 0, group.Sessions, _collapsed.Contains(group.WorkspacePath));
        }
        else
        {
            var roots = WorkspaceCatalog.BuildWorkspaceTree(Model.Sessions, Model.Workspace, known,
                p.OrderBy, filter, p.Pinned, p.Archived, p.ManualOrder, p.WorkspaceTitles, p.DeletedWorkspaces);
            foreach (var group in Walk(roots, 0)) yield return group;
        }
    }

    private IEnumerable<SidebarGroup> Walk(IReadOnlyList<WorkspaceTreeNode> nodes, int depth)
    {
        foreach (var node in nodes)
        {
            var closed = _collapsed.Contains(node.WorkspacePath);
            yield return new(node.WorkspacePath, node.DisplayName, depth, node.Sessions, closed);
            if (!closed)
                foreach (var child in Walk(node.Children, depth + 1)) yield return child;
        }
    }

    private void ToggleGroup(string path)
    {
        if (!_collapsed.Add(path)) _collapsed.Remove(path);
        Refresh();
    }

    private void SaveSidebar(Action save)
    {
        try { save(); _sidebarError = null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
        {
            if (_editPath == null) CommandNotice("无法保存侧栏设置：" + ex.Message);
            else _sidebarError = ex.Message;
        }
        Refresh();
    }

    private void CycleMode() => SaveSidebar(() => Preferences.SaveListMode(Preferences.ListMode switch
    {
        SessionListMode.Flat => SessionListMode.Grouped,
        SessionListMode.Grouped => SessionListMode.WorkspaceTree,
        _ => SessionListMode.Flat
    }));

    private void ToggleOrder() => SaveSidebar(() => Preferences.SaveOrder(
        Preferences.OrderBy == SessionOrderBy.Manual ? SessionOrderBy.Updated : SessionOrderBy.Manual));

    private string? Neighbor(string? id, int delta)
    {
        if (id == null || !string.IsNullOrWhiteSpace(Model.Query) || Archived(id) || Preferences.Pinned.Contains(id)) return null;
        var group = Groups().FirstOrDefault(g => !g.Closed && g.Sessions.Any(s => s.Id == id));
        if (group == null) return null;
        var ids = group.Sessions.Select(s => s.Id).Where(i => !Archived(i) && !Preferences.Pinned.Contains(i)).ToList();
        return ids.ElementAtOrDefault(ids.IndexOf(id) + delta);
    }

    private void MoveSession(string id, int delta)
    {
        if (Neighbor(id, delta) is not { } next) return;
        var order = WorkspaceCatalog.OrderSessions(Model.Sessions, Preferences.OrderBy, manualOrder: Preferences.ManualOrder)
            .Select(s => s.Id).Concat(Preferences.ManualOrder).Distinct().ToList();
        int a = order.IndexOf(id), b = order.IndexOf(next);
        (order[a], order[b]) = (order[b], order[a]);
        SaveSidebar(() => Preferences.SaveOrder(SessionOrderBy.Manual, order));
    }

    private void EditFolder(string path, bool removing)
    {
        CaptureDialogOrigin();
        _editPath = path;
        _removing = removing;
        _workspaceTitle.Value = WorkspaceName(path);
        _sidebarError = null;
        Refresh();
    }

    private void FolderOpenChanged(bool open) { if (!open) CancelFolder(); }
    private void SetWorkspaceTitle(string value) => _workspaceTitle.Value = value;

    private void CancelFolder()
    {
        _editPath = null;
        _sidebarError = null;
        Refresh();
        RestoreDialogOrigin();
    }

    private void ConfirmFolder()
    {
        if (_editPath is not { } path) return;
        SaveSidebar(() =>
        {
            Preferences.EditWorkspace(path, _removing ? null : _workspaceTitle.Peek(), Model.Workspace, Model.Sessions);
            _editPath = null;
            _collapsed.Remove(path);
        });
    }
}
