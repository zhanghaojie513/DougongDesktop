using DougongDesktop.Ipc;

namespace DougongDesktop.Ui.Core;

/// <summary>侧栏会话列表的分组方式（1:1 对齐 DSH <c>groupBy</c>：按工作区 / 按工作区树 / 单列表）。</summary>
public enum SessionListMode
{
    /// <summary>按工作区分组，每个工作区为一个可折叠文件夹。</summary>
    Grouped,

    /// <summary>按工作区树嵌套展示（子目录工作区归入已登记的最近父工作区节点下）。</summary>
    WorkspaceTree,

    /// <summary>全部会话单列表展示。</summary>
    Flat,
}

/// <summary>侧栏会话的排序方式（对齐 DSH <c>SessionOrderBy</c>）。</summary>
public enum SessionOrderBy
{
    /// <summary>手动排序（置顶优先，其余按保存顺序 + 新会话按最近更新补充）。</summary>
    Manual,

    /// <summary>按最近更新时间倒序（置顶仍排在分区最前）。</summary>
    Updated,
}

/// <summary>已归档会话筛选方式（对齐 DSH <c>ArchivedFilter</c>）。</summary>
public enum ArchivedFilter
{
    /// <summary>隐藏已归档会话（默认）。</summary>
    Default,

    /// <summary>全部对话（显示已归档）。</summary>
    Show,

    /// <summary>仅显示已归档。</summary>
    Only,
}

/// <summary>工作区选择器所处的界面表面（dsh rc.3：两个表面共用同一份 owner 状态）。</summary>
public enum WorkspacePickerSurface
{
    /// <summary>空白会话 Hero 下的工作区 chip。</summary>
    EmptyHero,

    /// <summary>侧栏 / 新会话视图中的工作区选择器。</summary>
    NewSession,
}

/// <summary>用户触发工作区选择器时的裁决动作（dsh rc.3 契约）。</summary>
public enum WorkspacePickerOpenAction
{
    /// <summary>菜单无锚点时保持关闭，不弹出悬浮孤立菜单。</summary>
    None,

    /// <summary>在锚点处打开工作区切换菜单。</summary>
    OpenMenu,

    /// <summary>列表已就绪但尚无可用工作区，直接打开目录选择流（<c>workspace.picker.directoryFlow</c>）。</summary>
    OpenDirectoryFlow,
}

/// <summary>一条可选的工作区摘要。</summary>
public sealed record WorkspaceEntry(
    string Path,
    string DisplayName,
    bool IsCurrent,
    int SessionCount,
    DateTimeOffset? LastActivity);

/// <summary>分组模式下的一组工作区会话。</summary>
public sealed record WorkspaceSessionGroup(
    string WorkspacePath,
    string DisplayName,
    IReadOnlyList<SessionSummary> Sessions);

/// <summary>工作区树模式下的节点（支持父子工作区嵌套，对齐 DSH <c>owningParentFolder</c>）。</summary>
public sealed record WorkspaceTreeNode(
    string WorkspacePath,
    string DisplayName,
    IReadOnlyList<SessionSummary> Sessions,
    IReadOnlyList<WorkspaceTreeNode> Children);

/// <summary>合并本地元数据与 Host 全文检索后的扁平搜索结果项（对齐 DSH <c>SearchResultNode</c>）。</summary>
public sealed record SessionSearchResult(
    SessionSummary Session,
    string WorkspaceLabel,
    string? Snippet,
    bool IsArchived);

/// <summary>合并后的搜索结果集及是否截断提示（对齐 DSH <c>SearchResultSet</c>）。</summary>
public sealed record SessionSearchResultSet(
    IReadOnlyList<SessionSearchResult> Items,
    bool HasMore);

/// <summary>
/// 工作区归一化、会话分组/扁平投影与 rc.3 选择器规则（纯逻辑，零 UI 依赖）。
/// </summary>
public static class WorkspaceCatalog
{
    public const int MaxRecentWorkspaces = 12;

    /// <summary>DSH 同款默认工作区目录末级名（语言无关，磁盘路径固定）。</summary>
    public const string DefaultWorkspaceDirectoryName = "default-workspace";

    /// <summary>默认工作区在中文界面中的展示名（对齐 DSH <c>workspaceDisplayTitle</c>）。</summary>
    public const string DefaultWorkspaceDisplayName = "默认工作区";

    /// <summary>返回桌面端默认工作区路径（<c>&lt;Documents&gt;/dougong-desktop/default-workspace</c>）。</summary>
    public static string GetDefaultWorkspacePath()
    {
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrWhiteSpace(docs))
            docs = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(docs))
            docs = Environment.CurrentDirectory;
        return NormalizePath(Path.Combine(docs, "dougong-desktop", DefaultWorkspaceDirectoryName));
    }

    /// <summary>确保默认工作区目录存在于磁盘，并返回其规范化路径。</summary>
    public static string EnsureDefaultWorkspacePath()
    {
        var path = GetDefaultWorkspacePath();
        try
        {
            Directory.CreateDirectory(path);
        }
        catch
        {
            // 只读沙箱或受限环境下不阻塞启动
        }

        return path;
    }

    public static StringComparer PathComparer => OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    /// <summary>解析持久化的列表模式字符串，未知值回落为 <see cref="SessionListMode.Grouped"/>。</summary>
    public static SessionListMode ParseMode(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "flat" => SessionListMode.Flat,
        "workspace-tree" or "tree" => SessionListMode.WorkspaceTree,
        _ => SessionListMode.Grouped,
    };

    /// <summary>序列化列表模式字符串。</summary>
    public static string FormatMode(SessionListMode mode) => mode switch
    {
        SessionListMode.Flat => "flat",
        SessionListMode.WorkspaceTree => "workspace-tree",
        _ => "grouped",
    };

    /// <summary>解析持久化的排序方式字符串（默认 <see cref="SessionOrderBy.Updated"/>）。</summary>
    public static SessionOrderBy ParseOrderBy(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "manual" => SessionOrderBy.Manual,
        _ => SessionOrderBy.Updated,
    };

    /// <summary>序列化排序方式字符串。</summary>
    public static string FormatOrderBy(SessionOrderBy orderBy) => orderBy switch
    {
        SessionOrderBy.Manual => "manual",
        _ => "updated",
    };

    /// <summary>解析持久化的已归档筛选方式（默认 <see cref="ArchivedFilter.Default"/>）。</summary>
    public static ArchivedFilter ParseArchivedFilter(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "show" => ArchivedFilter.Show,
        "only" => ArchivedFilter.Only,
        _ => ArchivedFilter.Default,
    };

    /// <summary>序列化已归档筛选方式字符串。</summary>
    public static string FormatArchivedFilter(ArchivedFilter filter) => filter switch
    {
        ArchivedFilter.Show => "show",
        ArchivedFilter.Only => "only",
        _ => "default",
    };

    /// <summary>判断会话在当前归档筛选条件下是否可见（对齐 DSH <c>sessionVisible</c>）。</summary>
    public static bool IsSessionVisible(
        string sessionId,
        IReadOnlySet<string>? archivedIds,
        ArchivedFilter filter)
    {
        var isArchived = archivedIds is not null && archivedIds.Contains(sessionId);
        return filter switch
        {
            ArchivedFilter.Default => !isArchived,
            ArchivedFilter.Show => true,
            ArchivedFilter.Only => isArchived,
            _ => !isArchived,
        };
    }

    /// <summary>
    /// 按 DSH 规则排序会话列表：置顶（非归档）优先，其余按手动顺序或最近更新倒序。
    /// </summary>
    public static IReadOnlyList<SessionSummary> OrderSessions(
        IEnumerable<SessionSummary> sessions,
        SessionOrderBy orderBy = SessionOrderBy.Updated,
        IReadOnlySet<string>? pinnedIds = null,
        IReadOnlySet<string>? archivedIds = null,
        IReadOnlyList<string>? manualOrder = null)
    {
        var list = sessions.ToList();
        if (list.Count <= 1) return list;

        var manualRank = new Dictionary<string, int>(StringComparer.Ordinal);
        if (orderBy == SessionOrderBy.Manual && manualOrder is not null)
        {
            for (var i = 0; i < manualOrder.Count; i++)
                manualRank.TryAdd(manualOrder[i], i);
        }

        var pinnedRank = new Dictionary<string, int>(StringComparer.Ordinal);
        if (pinnedIds is not null)
        {
            var idx = 0;
            foreach (var id in pinnedIds)
                pinnedRank.TryAdd(id, idx++);
        }

        bool IsPinnedActive(SessionSummary s) =>
            pinnedIds is not null
            && pinnedIds.Contains(s.Id)
            && (archivedIds is null || !archivedIds.Contains(s.Id));

        if (orderBy == SessionOrderBy.Manual)
        {
            return list
                .OrderByDescending(IsPinnedActive)
                .ThenBy(s => pinnedRank.TryGetValue(s.Id, out var pr) ? pr : int.MaxValue)
                .ThenBy(s => manualRank.TryGetValue(s.Id, out var mr) ? mr : int.MaxValue)
                .ThenByDescending(s => s.UpdatedAt)
                .ThenBy(s => s.Id, StringComparer.Ordinal)
                .ToArray();
        }

        return list
            .OrderByDescending(IsPinnedActive)
            .ThenBy(s => pinnedRank.TryGetValue(s.Id, out var pr) ? pr : int.MaxValue)
            .ThenByDescending(s => s.UpdatedAt)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// 查找路径在已登记工作区集合中的最近祖先父目录（严格对齐 DSH <c>owningParentFolder</c>）。
    /// </summary>
    public static string? OwningParentFolder(string path, IEnumerable<string> candidateParents)
    {
        var child = NormalizeForPrefix(path);
        if (child.Length == 0) return null;

        string? owner = null;
        var longest = -1;
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        foreach (var parent in candidateParents)
        {
            var root = NormalizeForPrefix(parent);
            if (root.Length == 0 || root.Length <= longest) continue;
            if (string.Equals(child, root, comparison)) continue;
            var prefix = root.EndsWith('/') ? root : root + "/";
            if (child.StartsWith(prefix, comparison))
            {
                owner = parent;
                longest = root.Length;
            }
        }

        return owner;
    }

    private static string NormalizeForPrefix(string? path)
    {
        var norm = NormalizePath(path);
        if (norm.Length == 0) return string.Empty;
        var slash = norm.Replace('\\', '/');
        return slash.Length > 1 ? slash.TrimEnd('/') : slash;
    }

    /// <summary>规范化工作区路径：去首尾空白与非根尾部路径分隔符。</summary>
    public static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;

        var trimmed = path.Trim();
        var root = Path.GetPathRoot(trimmed);
        if (!string.IsNullOrEmpty(root) && string.Equals(trimmed, root, StringComparison.OrdinalIgnoreCase))
            return trimmed;

        return trimmed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    /// <summary>工作区显示名：默认工作区显示为「默认工作区」，其余取末级目录名，根目录回退为完整路径。</summary>
    public static string DisplayNameOf(string? path) => DisplayNameOf(path, customTitles: null);

    /// <summary>工作区显示名（优先使用用户重命名后的自定义标题）。</summary>
    public static string DisplayNameOf(string? path, IReadOnlyDictionary<string, string>? customTitles)
    {
        var normalized = NormalizePath(path);
        if (normalized.Length == 0) return "未分组";

        if (customTitles is not null
            && customTitles.TryGetValue(normalized, out var custom)
            && !string.IsNullOrWhiteSpace(custom))
        {
            return custom.Trim();
        }

        var leaf = Path.GetFileName(normalized);
        if (string.IsNullOrWhiteSpace(leaf)) return normalized;
        if (string.Equals(leaf, DefaultWorkspaceDirectoryName, StringComparison.OrdinalIgnoreCase))
            return DefaultWorkspaceDisplayName;
        return leaf;
    }

    /// <summary>
    /// 汇总已知工作区（保存的历史 + 会话里出现的工作区 + 当前活动工作区），去重并按活跃度排序。
    /// </summary>
    public static IReadOnlyList<WorkspaceEntry> BuildEntries(
        IEnumerable<string>? knownWorkspaces,
        IReadOnlyList<SessionSummary>? sessions,
        string? activeWorkspace,
        IReadOnlyDictionary<string, string>? customTitles = null,
        IReadOnlySet<string>? deletedWorkspaces = null)
    {
        var cmp = PathComparer;
        var active = NormalizePath(activeWorkspace);

        var stats = new Dictionary<string, (int Count, DateTimeOffset? LastActivity, int Order)>(cmp);
        var order = 0;

        bool IsDeleted(string norm) => deletedWorkspaces is not null && deletedWorkspaces.Contains(norm);

        void Register(string? rawPath)
        {
            var norm = NormalizePath(rawPath);
            if (norm.Length == 0 || IsDeleted(norm)) return;
            if (!stats.ContainsKey(norm))
                stats[norm] = (0, null, order++);
        }

        if (active.Length > 0) Register(active);

        if (knownWorkspaces is not null)
        {
            foreach (var ws in knownWorkspaces)
                Register(ws);
        }

        if (sessions is not null)
        {
            foreach (var s in sessions)
            {
                var norm = NormalizePath(s.Workspace);
                if (norm.Length == 0 || IsDeleted(norm)) continue;

                if (stats.TryGetValue(norm, out var existing))
                {
                    var latest = existing.LastActivity is { } prev && prev > s.UpdatedAt
                        ? prev
                        : s.UpdatedAt;
                    stats[norm] = (existing.Count + 1, latest, existing.Order);
                }
                else
                {
                    stats[norm] = (1, s.UpdatedAt, order++);
                }
            }
        }

        return stats
            .Select(kv => new WorkspaceEntry(
                Path: kv.Key,
                DisplayName: DisplayNameOf(kv.Key, customTitles),
                IsCurrent: active.Length > 0 && cmp.Equals(kv.Key, active),
                SessionCount: kv.Value.Count,
                LastActivity: kv.Value.LastActivity))
            .OrderByDescending(e => e.IsCurrent)
            .ThenByDescending(e => e.LastActivity ?? DateTimeOffset.MinValue)
            .ThenBy(e => stats[e.Path].Order)
            .ToArray();
    }

    /// <summary>按工作区分组会话：组内按排序策略排列，组间按活动工作区与最新会话倒序，并保留已登记的空工作区。</summary>
    public static IReadOnlyList<WorkspaceSessionGroup> GroupSessions(
        IReadOnlyList<SessionSummary> sessions,
        string? activeWorkspace = null,
        IEnumerable<string>? knownWorkspaces = null,
        SessionOrderBy orderBy = SessionOrderBy.Updated,
        ArchivedFilter archivedFilter = ArchivedFilter.Default,
        IReadOnlySet<string>? pinnedIds = null,
        IReadOnlySet<string>? archivedIds = null,
        IReadOnlyList<string>? manualOrder = null,
        IReadOnlyDictionary<string, string>? customTitles = null,
        IReadOnlySet<string>? deletedWorkspaces = null)
    {
        var cmp = PathComparer;
        var active = NormalizePath(activeWorkspace);
        var buckets = new Dictionary<string, List<SessionSummary>>(cmp);
        var registerOrder = new Dictionary<string, int>(cmp);
        var orderCounter = 0;

        bool IsDeleted(string norm) => deletedWorkspaces is not null && deletedWorkspaces.Contains(norm);

        void EnsureBucket(string rawPath)
        {
            var norm = NormalizePath(rawPath);
            if (norm.Length == 0 || IsDeleted(norm)) return;
            if (!buckets.ContainsKey(norm))
            {
                buckets[norm] = [];
                registerOrder[norm] = orderCounter++;
            }
        }

        if (archivedFilter != ArchivedFilter.Only && knownWorkspaces is not null)
        {
            foreach (var ws in knownWorkspaces)
                EnsureBucket(ws);
        }

        foreach (var s in sessions)
        {
            if (!IsSessionVisible(s.Id, archivedIds, archivedFilter))
                continue;

            var key = NormalizePath(s.Workspace);
            if (key.Length > 0 && IsDeleted(key))
                key = string.Empty; // 已删除的工作区会话归入「未分组」（对齐 DSH delete.desc）
            if (!buckets.TryGetValue(key, out var list))
            {
                buckets[key] = list = [];
                registerOrder[key] = orderCounter++;
            }
            list.Add(s);
        }

        if (buckets.Count == 0) return [];

        return buckets
            .Where(kv => archivedFilter != ArchivedFilter.Only || kv.Value.Count > 0)
            .Select(kv =>
            {
                var sorted = OrderSessions(kv.Value, orderBy, pinnedIds, archivedIds, manualOrder);
                return new WorkspaceSessionGroup(
                    WorkspacePath: kv.Key,
                    DisplayName: DisplayNameOf(kv.Key, customTitles),
                    Sessions: sorted);
            })
            .OrderByDescending(g => active.Length > 0 && cmp.Equals(g.WorkspacePath, active))
            .ThenBy(g => g.WorkspacePath.Length == 0 ? 1 : 0) // 未分组放最后，对齐 DSH UNGROUPED_KEY
            .ThenByDescending(g => g.Sessions.Count > 0 ? g.Sessions[0].UpdatedAt : DateTimeOffset.MinValue)
            .ThenBy(g => registerOrder.TryGetValue(g.WorkspacePath, out var r) ? r : int.MaxValue)
            .ToArray();
    }

    /// <summary>
    /// 按工作区树（<see cref="SessionListMode.WorkspaceTree"/>）构建父子嵌套工作区列表（对齐 DSH <c>owningParentFolder</c>）。
    /// </summary>
    public static IReadOnlyList<WorkspaceTreeNode> BuildWorkspaceTree(
        IReadOnlyList<SessionSummary> sessions,
        string? activeWorkspace = null,
        IEnumerable<string>? knownWorkspaces = null,
        SessionOrderBy orderBy = SessionOrderBy.Updated,
        ArchivedFilter archivedFilter = ArchivedFilter.Default,
        IReadOnlySet<string>? pinnedIds = null,
        IReadOnlySet<string>? archivedIds = null,
        IReadOnlyList<string>? manualOrder = null,
        IReadOnlyDictionary<string, string>? customTitles = null,
        IReadOnlySet<string>? deletedWorkspaces = null)
    {
        var groups = GroupSessions(
            sessions, activeWorkspace, knownWorkspaces, orderBy, archivedFilter, pinnedIds, archivedIds, manualOrder, customTitles, deletedWorkspaces);
        if (groups.Count == 0) return [];

        var cmp = PathComparer;
        var allPaths = groups
            .Select(g => g.WorkspacePath)
            .Where(p => p.Length > 0)
            .ToArray();
        var byPath = groups.ToDictionary(g => g.WorkspacePath, cmp);
        var childrenMap = new Dictionary<string, List<WorkspaceSessionGroup>>(cmp);
        var roots = new List<WorkspaceSessionGroup>();

        foreach (var group in groups)
        {
            if (group.WorkspacePath.Length == 0)
            {
                roots.Add(group);
                continue;
            }

            var parent = OwningParentFolder(group.WorkspacePath, allPaths);
            if (parent is not null && byPath.ContainsKey(parent))
            {
                if (!childrenMap.TryGetValue(parent, out var list))
                    childrenMap[parent] = list = [];
                list.Add(group);
            }
            else
            {
                roots.Add(group);
            }
        }

        WorkspaceTreeNode ToNode(WorkspaceSessionGroup g)
        {
            var kids = childrenMap.TryGetValue(g.WorkspacePath, out var childGroups)
                ? childGroups.Select(ToNode).ToArray()
                : [];
            return new WorkspaceTreeNode(g.WorkspacePath, g.DisplayName, g.Sessions, kids);
        }

        return roots.Select(ToNode).ToArray();
    }

    /// <summary>扁平会话列表：应用归档筛选与排序规则。</summary>
    public static IReadOnlyList<SessionSummary> FlattenSessions(
        IReadOnlyList<SessionSummary> sessions,
        SessionOrderBy orderBy = SessionOrderBy.Updated,
        ArchivedFilter archivedFilter = ArchivedFilter.Default,
        IReadOnlySet<string>? pinnedIds = null,
        IReadOnlySet<string>? archivedIds = null,
        IReadOnlyList<string>? manualOrder = null) =>
        OrderSessions(
            sessions.Where(s => IsSessionVisible(s.Id, archivedIds, archivedFilter)),
            orderBy, pinnedIds, archivedIds, manualOrder);

    /// <summary>
    /// 合并本地会话元数据匹配（标题/工作区/ID，按最近更新倒序）与 Host 全文内容匹配结果，
    /// 去重并附加匹配摘要（1:1 对齐 DSH <c>deriveSearchResults</c>）。
    /// </summary>
    public static SessionSearchResultSet MergeSearchResults(
        IReadOnlyList<SessionSummary> sessions,
        string query,
        IReadOnlyList<SessionSearchHit>? contentHits,
        bool contentHasMore,
        ArchivedFilter archivedFilter = ArchivedFilter.Default,
        IReadOnlySet<string>? archivedIds = null,
        int limit = 20)
    {
        var q = query?.Trim() ?? string.Empty;
        if (q.Length == 0) return new SessionSearchResultSet([], false);

        var byId = sessions.ToDictionary(s => s.Id, StringComparer.Ordinal);
        var snippetBySession = new Dictionary<string, string>(StringComparer.Ordinal);
        if (contentHits is not null)
        {
            foreach (var hit in contentHits)
                snippetBySession.TryAdd(hit.SessionId, hit.Snippet);
        }

        var localMatches = sessions
            .Where(s => IsSessionVisible(s.Id, archivedIds, archivedFilter))
            .Where(s =>
                (s.Title?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
                || DisplayNameOf(s.Workspace).Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.Id.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(s => s.UpdatedAt)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .ToList();

        var ordered = new List<SessionSummary>(localMatches.Count + (contentHits?.Count ?? 0));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in localMatches)
        {
            if (seen.Add(s.Id)) ordered.Add(s);
        }

        if (contentHits is not null)
        {
            foreach (var hit in contentHits)
            {
                if (!byId.TryGetValue(hit.SessionId, out var summary)) continue;
                if (!IsSessionVisible(summary.Id, archivedIds, archivedFilter)) continue;
                if (seen.Add(summary.Id)) ordered.Add(summary);
            }
        }

        var maxRows = Math.Max(1, limit);
        var hasMore = contentHasMore || ordered.Count > maxRows;
        var items = ordered
            .Take(maxRows)
            .Select(s => new SessionSearchResult(
                Session: s,
                WorkspaceLabel: DisplayNameOf(s.Workspace),
                Snippet: snippetBySession.GetValueOrDefault(s.Id),
                IsArchived: archivedIds is not null && archivedIds.Contains(s.Id)))
            .ToArray();

        return new SessionSearchResultSet(items, hasMore);
    }
}

/// <summary>
/// dsh 0.2.2-rc.3 <c>workspace.picker</c> 的触发裁决规则
/// （对照 <c>ui-workspace/src/client/contract/slots.ts:145,235</c>）。
/// </summary>
public static class WorkspacePickerPolicy
{
    /// <summary>
    /// 裁决用户点击 picker 触发器时的行为：
    /// <list type="number">
    /// <item>列表已就绪且没有任何可用工作区 → 直接进入目录选择流（不需要菜单锚点）。</item>
    /// <item>否则若没有锚点 → 不显示菜单（防止出现孤立浮层）。</item>
    /// <item>有锚点且有工作区（或列表仍在加载） → 打开锚定菜单。</item>
    /// </list>
    /// </summary>
    public static WorkspacePickerOpenAction DecideOnTrigger(
        bool listReady,
        int workspaceCount,
        bool hasAnchor)
    {
        if (listReady && workspaceCount == 0)
            return WorkspacePickerOpenAction.OpenDirectoryFlow;

        if (!hasAnchor)
            return WorkspacePickerOpenAction.None;

        return WorkspacePickerOpenAction.OpenMenu;
    }
}

/// <summary>
/// 工作区选择器的单一 owner：空白会话 Hero 与新会话/侧栏两个表面共用这份状态。
/// </summary>
/// <remarks>
/// <b>为什么抽成单一 owner</b>（dsh rc.3 的设计）：两个表面若各自维护一份
/// "当前工作区"，在一处切换后另一处会停在旧值。共用 owner 后，任意一处切换或通过
/// <c>workspace.picker.directoryFlow</c> 选入新目录，两处同步刷新。
/// </remarks>
public sealed class WorkspacePickerOwner
{
    private readonly List<string> _recent = [];
    private readonly List<string> _pinnedSessionIds = [];
    private readonly List<string> _archivedSessionIds = [];
    private readonly List<string> _manualSessionOrder = [];
    private IReadOnlyList<SessionSummary>? _sessions;
    private IReadOnlyList<WorkspaceEntry> _entries = [];
    private readonly Dictionary<string, string> _workspaceTitles = new(WorkspaceCatalog.PathComparer);
    private readonly HashSet<string> _deletedWorkspaces = new(WorkspaceCatalog.PathComparer);

    /// <summary>当前活动工作区路径；null 表示尚未选定。</summary>
    public string? ActiveWorkspace { get; private set; }

    /// <summary>工作区/会话列表是否已就绪（决定 0 工作区时是否直接开目录流）。</summary>
    public bool IsReady { get; private set; }

    /// <summary>当前侧栏会话分组模式（按工作区 / 按工作区树 / 单列表）。</summary>
    public SessionListMode ListMode { get; private set; } = SessionListMode.Grouped;

    /// <summary>当前侧栏会话排序方式（手动排序 / 最近更新）。</summary>
    public SessionOrderBy OrderBy { get; private set; } = SessionOrderBy.Updated;

    /// <summary>当前侧栏归档筛选方式（隐藏已归档 / 全部对话 / 仅显示已归档）。</summary>
    public ArchivedFilter ArchivedFilter { get; private set; } = ArchivedFilter.Default;

    /// <summary>已置顶会话 ID 列表。</summary>
    public IReadOnlyList<string> PinnedSessionIds => _pinnedSessionIds;

    /// <summary>已归档会话 ID 列表。</summary>
    public IReadOnlyList<string> ArchivedSessionIds => _archivedSessionIds;

    /// <summary>手动排序保存的会话 ID 顺序。</summary>
    public IReadOnlyList<string> ManualSessionOrder => _manualSessionOrder;

    /// <summary>已置顶会话只读集合。</summary>
    public IReadOnlySet<string> PinnedSet => new HashSet<string>(_pinnedSessionIds, StringComparer.Ordinal);

    /// <summary>已归档会话只读集合。</summary>
    public IReadOnlySet<string> ArchivedSet => new HashSet<string>(_archivedSessionIds, StringComparer.Ordinal);

    /// <summary>当前合并排序后的可选工作区列表。</summary>
    public IReadOnlyList<WorkspaceEntry> Entries => _entries;

    /// <summary>持久化用的最近工作区列表（规范化去重）。</summary>
    public IReadOnlyList<string> RecentWorkspaces => _recent;

    /// <summary>用户重命名后的工作区自定义标题映射。</summary>
    public IReadOnlyDictionary<string, string> WorkspaceTitles => _workspaceTitles;

    /// <summary>已从侧栏移除的工作区规范化路径集合。</summary>
    public IReadOnlySet<string> DeletedWorkspaces => _deletedWorkspaces;

    /// <summary>查询指定工作区路径的当前显示名（优先返回自定义重命名标题）。</summary>
    public string DisplayNameOf(string? path) =>
        WorkspaceCatalog.DisplayNameOf(path, _workspaceTitles);

    /// <summary>当前活动工作区的显示名；未选定时返回"选择工作区"。</summary>
    public string ActiveDisplayName => string.IsNullOrWhiteSpace(ActiveWorkspace)
        ? "选择工作区"
        : DisplayNameOf(ActiveWorkspace);

    /// <summary>任一字段变化时通知所有 picker 表面刷新文本/状态。</summary>
    public event Action? StateChanged;

    /// <summary>当前工作区切换为新路径时触发（参数为规范化路径）。</summary>
    public event Action<string>? WorkspaceChanged;

    /// <summary>侧栏分组/树/扁平模式切换时触发。</summary>
    public event Action<SessionListMode>? ListModeChanged;

    /// <summary>排序方式、归档筛选、置顶或归档集合变化时触发。</summary>
    public event Action? ViewPreferencesChanged;

    /// <summary>
    /// <c>workspace.picker.directoryFlow</c> 洞：请求打开系统目录选择器。
    /// 桌面端挂 Avalonia <c>StorageProvider.OpenFolderPickerAsync</c>，测试可注入假实现。
    /// </summary>
    public event Action<WorkspacePickerSurface>? DirectoryFlowRequested;

    /// <summary>用保存的偏好与默认工作区初始化 owner。</summary>
    public void Initialize(
        string? activeWorkspace,
        IEnumerable<string>? recentWorkspaces,
        SessionListMode listMode,
        bool isReady = false,
        SessionOrderBy orderBy = SessionOrderBy.Updated,
        ArchivedFilter archivedFilter = ArchivedFilter.Default,
        IEnumerable<string>? pinnedSessionIds = null,
        IEnumerable<string>? archivedSessionIds = null,
        IEnumerable<string>? manualSessionOrder = null,
        IReadOnlyDictionary<string, string>? workspaceTitles = null,
        IEnumerable<string>? deletedWorkspaces = null)
    {
        _deletedWorkspaces.Clear();
        if (deletedWorkspaces is not null)
        {
            foreach (var raw in deletedWorkspaces)
            {
                var norm = WorkspaceCatalog.NormalizePath(raw);
                if (norm.Length > 0) _deletedWorkspaces.Add(norm);
            }
        }

        _workspaceTitles.Clear();
        if (workspaceTitles is not null)
        {
            foreach (var (rawKey, rawTitle) in workspaceTitles)
            {
                var norm = WorkspaceCatalog.NormalizePath(rawKey);
                var title = rawTitle?.Trim() ?? string.Empty;
                if (norm.Length > 0 && title.Length > 0 && !_deletedWorkspaces.Contains(norm))
                    _workspaceTitles[norm] = title;
            }
        }

        _recent.Clear();
        if (recentWorkspaces is not null)
        {
            foreach (var raw in recentWorkspaces)
                AppendRecentInternal(raw);
        }

        var normActive = WorkspaceCatalog.NormalizePath(activeWorkspace);
        if (normActive.Length > 0 && _deletedWorkspaces.Contains(normActive))
            normActive = string.Empty;
        ActiveWorkspace = normActive.Length > 0 ? normActive : null;
        if (ActiveWorkspace is not null)
            PromoteRecentInternal(ActiveWorkspace);

        ListMode = listMode;
        OrderBy = orderBy;
        ArchivedFilter = archivedFilter;

        _pinnedSessionIds.Clear();
        if (pinnedSessionIds is not null)
        {
            foreach (var id in pinnedSessionIds.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal))
                _pinnedSessionIds.Add(id);
        }

        _archivedSessionIds.Clear();
        if (archivedSessionIds is not null)
        {
            foreach (var id in archivedSessionIds.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal))
                _archivedSessionIds.Add(id);
        }

        _manualSessionOrder.Clear();
        if (manualSessionOrder is not null)
        {
            foreach (var id in manualSessionOrder.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal))
                _manualSessionOrder.Add(id);
        }

        IsReady = isReady;
        RebuildEntries();
        StateChanged?.Invoke();
    }

    /// <summary>同步引擎返回的会话列表，并标记列表已就绪。</summary>
    public void SyncSessions(IReadOnlyList<SessionSummary>? sessions)
    {
        _sessions = sessions;
        IsReady = true;
        RebuildEntries();
        StateChanged?.Invoke();
    }

    /// <summary>切换当前活动工作区（同时加入最近列表并通知订阅方）。</summary>
    public bool SelectWorkspace(string path)
    {
        var norm = WorkspaceCatalog.NormalizePath(path);
        if (norm.Length == 0) return false;

        _deletedWorkspaces.Remove(norm);
        PromoteRecentInternal(norm);
        var changed = !WorkspaceCatalog.PathComparer.Equals(ActiveWorkspace, norm);
        ActiveWorkspace = norm;
        RebuildEntries();
        StateChanged?.Invoke();

        if (changed)
            WorkspaceChanged?.Invoke(norm);

        return changed;
    }

    /// <summary>新增一个工作区到最近列表，可选立即切换为当前工作区。</summary>
    public void AddWorkspace(string path, bool select = true)
    {
        var norm = WorkspaceCatalog.NormalizePath(path);
        if (norm.Length == 0) return;

        _deletedWorkspaces.Remove(norm);
        if (select)
        {
            SelectWorkspace(norm);
            return;
        }

        AppendRecentInternal(norm);
        RebuildEntries();
        StateChanged?.Invoke();
    }

    /// <summary>检查目标名称是否与其他已存在工作区重名（排除自身路径）。</summary>
    public bool HasDuplicateWorkspaceTitle(string path, string candidateTitle)
    {
        var norm = WorkspaceCatalog.NormalizePath(path);
        var trimmed = candidateTitle?.Trim() ?? string.Empty;
        if (trimmed.Length == 0) return false;

        var cmp = WorkspaceCatalog.PathComparer;
        return _entries.Any(e => !cmp.Equals(e.Path, norm)
            && string.Equals(e.DisplayName, trimmed, StringComparison.Ordinal));
    }

    /// <summary>重命名指定工作区显示标题（持久化至 ui.json，不修改磁盘文件夹名，对齐 DSH renameWorkspace）。</summary>
    public bool RenameWorkspace(string path, string newTitle)
    {
        var norm = WorkspaceCatalog.NormalizePath(path);
        var trimmed = newTitle?.Trim() ?? string.Empty;
        if (norm.Length == 0 || trimmed.Length == 0) return false;
        if (HasDuplicateWorkspaceTitle(norm, trimmed)) return false;

        var currentDisplay = DisplayNameOf(norm);
        if (string.Equals(currentDisplay, trimmed, StringComparison.Ordinal))
            return false;

        var defaultDisplay = WorkspaceCatalog.DisplayNameOf(norm);
        if (string.Equals(trimmed, defaultDisplay, StringComparison.Ordinal))
            _workspaceTitles.Remove(norm);
        else
            _workspaceTitles[norm] = trimmed;

        RebuildEntries();
        StateChanged?.Invoke();
        ViewPreferencesChanged?.Invoke();
        return true;
    }

    /// <summary>
    /// 从工作区列表移除指定工作区（保留磁盘文件夹与会话日志，其会话自动归入「未分组」，对齐 DSH deleteWorkspace）。
    /// </summary>
    public bool DeleteWorkspace(string path)
    {
        var norm = WorkspaceCatalog.NormalizePath(path);
        if (norm.Length == 0) return false;

        var cmp = WorkspaceCatalog.PathComparer;
        _recent.RemoveAll(x => cmp.Equals(x, norm));
        _workspaceTitles.Remove(norm);
        _deletedWorkspaces.Add(norm);

        var activeChanged = ActiveWorkspace is not null && cmp.Equals(ActiveWorkspace, norm);
        if (activeChanged)
        {
            ActiveWorkspace = _recent.FirstOrDefault();
        }

        RebuildEntries();
        StateChanged?.Invoke();
        ViewPreferencesChanged?.Invoke();
        if (activeChanged && ActiveWorkspace is { Length: > 0 } nextWs)
            WorkspaceChanged?.Invoke(nextWs);

        return true;
    }

    /// <summary>切换侧栏会话分组模式（按工作区 / 按工作区树 / 单列表）。</summary>
    public void SetListMode(SessionListMode mode)
    {
        if (ListMode == mode) return;
        ListMode = mode;
        StateChanged?.Invoke();
        ListModeChanged?.Invoke(mode);
        ViewPreferencesChanged?.Invoke();
    }

    /// <summary>切换侧栏会话排序方式（手动排序 / 最近更新）。</summary>
    public void SetOrderBy(SessionOrderBy orderBy)
    {
        if (OrderBy == orderBy) return;
        OrderBy = orderBy;
        if (orderBy == SessionOrderBy.Manual && _manualSessionOrder.Count == 0 && _sessions is { Count: > 0 })
        {
            foreach (var s in _sessions.OrderByDescending(x => x.UpdatedAt))
                _manualSessionOrder.Add(s.Id);
        }
        StateChanged?.Invoke();
        ViewPreferencesChanged?.Invoke();
    }

    /// <summary>切换已归档会话筛选方式。</summary>
    public void SetArchivedFilter(ArchivedFilter filter)
    {
        if (ArchivedFilter == filter) return;
        ArchivedFilter = filter;
        StateChanged?.Invoke();
        ViewPreferencesChanged?.Invoke();
    }

    /// <summary>查询会话是否已置顶。</summary>
    public bool IsPinned(string sessionId) =>
        _pinnedSessionIds.Contains(sessionId, StringComparer.Ordinal);

    /// <summary>查询会话是否已归档。</summary>
    public bool IsArchived(string sessionId) =>
        _archivedSessionIds.Contains(sessionId, StringComparer.Ordinal);

    /// <summary>置顶或取消置顶指定会话。</summary>
    public bool TogglePinSession(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return false;
        var idx = _pinnedSessionIds.IndexOf(sessionId);
        bool nowPinned;
        if (idx >= 0)
        {
            _pinnedSessionIds.RemoveAt(idx);
            nowPinned = false;
        }
        else
        {
            _pinnedSessionIds.Insert(0, sessionId);
            nowPinned = true;
        }
        StateChanged?.Invoke();
        ViewPreferencesChanged?.Invoke();
        return nowPinned;
    }

    /// <summary>设置指定会话的归档状态（归档时保留其位置槽位，取消归档可恢复）。</summary>
    public bool SetArchived(string sessionId, bool archived)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return false;
        var exists = _archivedSessionIds.Contains(sessionId, StringComparer.Ordinal);
        if (archived == exists) return false;
        if (archived)
        {
            _archivedSessionIds.Add(sessionId);
            _pinnedSessionIds.Remove(sessionId);
        }
        else
        {
            _archivedSessionIds.Remove(sessionId);
        }
        StateChanged?.Invoke();
        ViewPreferencesChanged?.Invoke();
        return true;
    }

    /// <summary>手动排序中将指定会话上移或下移一位。</summary>
    public bool MoveSessionInManualOrder(string sessionId, int delta, IReadOnlyList<SessionSummary>? allSessions = null)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || delta == 0) return false;
        var source = allSessions ?? _sessions;
        if (source is not null)
        {
            foreach (var s in source.OrderByDescending(x => x.UpdatedAt))
            {
                if (!_manualSessionOrder.Contains(s.Id, StringComparer.Ordinal))
                    _manualSessionOrder.Add(s.Id);
            }
        }
        var idx = _manualSessionOrder.IndexOf(sessionId);
        if (idx < 0) return false;
        var next = Math.Clamp(idx + delta, 0, _manualSessionOrder.Count - 1);
        if (next == idx) return false;
        _manualSessionOrder.RemoveAt(idx);
        _manualSessionOrder.Insert(next, sessionId);
        OrderBy = SessionOrderBy.Manual;
        StateChanged?.Invoke();
        ViewPreferencesChanged?.Invoke();
        return true;
    }

    /// <summary>
    /// 按 rc.3 契约响应用户触发 picker：无工作区且已就绪时直接触发 <see cref="DirectoryFlowRequested"/>。
    /// </summary>
    public WorkspacePickerOpenAction TriggerPicker(WorkspacePickerSurface surface, bool hasAnchor)
    {
        var action = WorkspacePickerPolicy.DecideOnTrigger(IsReady, _entries.Count, hasAnchor);
        if (action == WorkspacePickerOpenAction.OpenDirectoryFlow)
            DirectoryFlowRequested?.Invoke(surface);

        return action;
    }

    /// <summary>显式打开目录选择流（例如点击菜单里的「打开其他目录…」）。</summary>
    public void RequestDirectoryFlow(WorkspacePickerSurface surface) =>
        DirectoryFlowRequested?.Invoke(surface);

    private void RebuildEntries()
    {
        _entries = WorkspaceCatalog.BuildEntries(_recent, _sessions, ActiveWorkspace, _workspaceTitles, _deletedWorkspaces);
    }

    private void AppendRecentInternal(string? raw)
    {
        var norm = WorkspaceCatalog.NormalizePath(raw);
        if (norm.Length == 0 || _deletedWorkspaces.Contains(norm)) return;
        if (_recent.Contains(norm, WorkspaceCatalog.PathComparer)) return;
        if (_recent.Count < WorkspaceCatalog.MaxRecentWorkspaces)
            _recent.Add(norm);
    }

    private void PromoteRecentInternal(string norm)
    {
        var cmp = WorkspaceCatalog.PathComparer;
        _recent.RemoveAll(x => cmp.Equals(x, norm));
        _recent.Insert(0, norm);
        if (_recent.Count > WorkspaceCatalog.MaxRecentWorkspaces)
            _recent.RemoveRange(WorkspaceCatalog.MaxRecentWorkspaces, _recent.Count - WorkspaceCatalog.MaxRecentWorkspaces);
    }
}
