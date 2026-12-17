using System.Text.Json.Nodes;
using DougongDesktop.Ui.Core;

namespace DougongDesktop.Presentation;

public sealed partial class DesktopPreferences
{
    public SessionListMode ListMode { get; private set; } = SessionListMode.Flat;
    public SessionOrderBy OrderBy { get; private set; }
    public IReadOnlyList<string> ManualOrder { get; private set; } = [];
    public IReadOnlyDictionary<string, string> WorkspaceTitles { get; private set; } =
        new Dictionary<string, string>(WorkspaceCatalog.PathComparer);
    public IReadOnlySet<string> DeletedWorkspaces { get; private set; } = new HashSet<string>(WorkspaceCatalog.PathComparer);

    private static JsonArray Strings(IEnumerable<string> values) =>
        new(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());

    private void LoadSidebar(JsonObject doc)
    {
        ListMode = WorkspaceCatalog.ParseMode(doc["sessionListMode"]?.ToString() ?? "flat");
        OrderBy = WorkspaceCatalog.ParseOrderBy(doc["sessionOrderBy"]?.ToString());
        if (doc["manualSessionOrder"] is JsonArray ids)
            ManualOrder = ids.Select(n => Clean(n?.ToString())).OfType<string>().Distinct().ToArray();
        if (doc["deletedWorkspaces"] is JsonArray hidden)
            DeletedWorkspaces = hidden.Select(n => WorkspaceCatalog.NormalizePath(n?.ToString()))
                .Where(p => p.Length > 0).ToHashSet(WorkspaceCatalog.PathComparer);
        var titles = new Dictionary<string, string>(WorkspaceCatalog.PathComparer);
        if (doc["workspaceTitles"] is JsonObject names)
            foreach (var (path, value) in names)
                if (WorkspaceCatalog.NormalizePath(path) is { Length: > 0 } key &&
                    !DeletedWorkspaces.Contains(key) && Clean(value?.ToString()) is { } title)
                    titles[key] = title;
        WorkspaceTitles = titles;
    }

    public void SaveListMode(SessionListMode mode)
    {
        Update(doc => doc["sessionListMode"] = WorkspaceCatalog.FormatMode(mode));
        ListMode = mode;
    }

    public void SaveOrder(SessionOrderBy order, IReadOnlyList<string>? ids = null)
    {
        Update(doc =>
        {
            doc["sessionOrderBy"] = WorkspaceCatalog.FormatOrderBy(order);
            if (ids != null) doc["manualSessionOrder"] = Strings(ids);
        });
        OrderBy = order;
        if (ids != null) ManualOrder = ids;
    }

    public void RememberWorkspace(string path)
    {
        var key = WorkspaceCatalog.NormalizePath(path);
        var recent = RecentWorkspaces.Prepend(key).Distinct(WorkspaceCatalog.PathComparer)
            .Take(WorkspaceCatalog.MaxRecentWorkspaces).ToArray();
        var hidden = DeletedWorkspaces.ToHashSet(WorkspaceCatalog.PathComparer);
        hidden.Remove(key);
        Update(doc =>
        {
            doc["recentWorkspaces"] = Strings(recent);
            doc["deletedWorkspaces"] = Strings(hidden);
        });
        RecentWorkspaces = recent;
        DeletedWorkspaces = hidden;
    }

    public void EditWorkspace(string path, string? title, string active, IReadOnlyList<SessionSummary> sessions)
    {
        var owner = new WorkspacePickerOwner();
        owner.Initialize(active, RecentWorkspaces, ListMode, workspaceTitles: WorkspaceTitles,
            deletedWorkspaces: DeletedWorkspaces);
        owner.SyncSessions(sessions);
        if (title == null) owner.DeleteWorkspace(path);
        else if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("请输入工作区名称");
        else if (owner.HasDuplicateWorkspaceTitle(path, title)) throw new ArgumentException("已有同名工作区");
        else if (!owner.RenameWorkspace(path, title)) return;

        Update(doc =>
        {
            var titles = new JsonObject();
            foreach (var (key, name) in owner.WorkspaceTitles) titles[key] = name;
            doc["workspaceTitles"] = titles;
            if (title != null) return;
            doc["recentWorkspaces"] = Strings(owner.RecentWorkspaces);
            doc["deletedWorkspaces"] = Strings(owner.DeletedWorkspaces);
        });
        WorkspaceTitles = owner.WorkspaceTitles;
        if (title != null) return;
        RecentWorkspaces = owner.RecentWorkspaces;
        DeletedWorkspaces = owner.DeletedWorkspaces;
    }
}
