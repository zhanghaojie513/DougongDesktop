namespace DougongDesktop.Ui.Core;

/// <summary>插件管理页的筛选范围（P8e E1）。</summary>
public enum PluginFilterKind
{
    All,
    Installed,
    BuiltIn,
}

/// <summary>插件管理页单条行数据（统一内置模块与已加载第三方插件）。</summary>
public sealed record PluginRowItem(
    string Id,
    string Name,
    string SlotSummary,
    string SourceLabel,
    SlotOccupantOrigin Origin,
    bool CanUnload,
    string? StatusNote = null);

/// <summary>按槽位职责归类的内置组合包（对应 dsh 的 bundle 分组语义）。</summary>
public sealed record PluginBundleGroup(
    string Key,
    string Title,
    string Description,
    IReadOnlyList<PluginRowItem> Items);

/// <summary>插件管理页的完整投影快照（纯数据，不含控件）。</summary>
public sealed record PluginManagerSnapshot(
    IReadOnlyList<PluginRowItem> AllItems,
    IReadOnlyList<PluginRowItem> FilteredItems,
    IReadOnlyList<PluginBundleGroup> BuiltInBundles,
    IReadOnlyList<PluginRowItem> InstalledItems,
    IReadOnlyList<ExtensionLoadResult> Diagnostics,
    string? PluginDirectory,
    string DirectorySource,
    PluginFilterKind Filter,
    string Query)
{
    public int InstalledCount => InstalledItems.Count;

    public int BuiltInCount => AllItems.Count - InstalledItems.Count;

    public int DiagnosticIssueCount => Diagnostics.Count(d =>
        d.Status is ExtensionLoadStatus.Failed
            or ExtensionLoadStatus.Rejected
            or ExtensionLoadStatus.Ambiguous);
}

/// <summary>
/// 插件管理页纯投影器（P8e E1）：汇总内置组合包、已加载插件与扫描诊断。
/// </summary>
public static class PluginManagerCatalog
{
    private static readonly (string SlotKey, string Title, string Description)[] BundleDefinitions =
    [
        (ReservedSlots.Sidebar, "导航区组合包", "工作区切换、会话目录与底部入口（shell.leading）"),
        (ReservedSlots.Main, "主区面板组合包", "对话、插件管理与设置面板（main）"),
        (ReservedSlots.RightBar, "右栏停靠组合包", "文件树、预览、改动、计划、终端与轨迹（shell.trailing）"),
        (ReservedSlots.Bottom, "状态与底部组合包", "连接状态胶囊与底部扩展条（shell.bottom）"),
    ];

    /// <summary>按筛选条件与关键词生成插件管理页快照。</summary>
    public static PluginManagerSnapshot Build(
        IReadOnlyList<BuiltInModule> builtIn,
        IReadOnlyList<LoadedExtension> installed,
        IReadOnlyList<ExtensionLoadResult> diagnostics,
        string? pluginDirectory,
        string? directorySource,
        PluginFilterKind filter = PluginFilterKind.All,
        string? query = null)
    {
        ArgumentNullException.ThrowIfNull(builtIn);
        ArgumentNullException.ThrowIfNull(installed);
        ArgumentNullException.ThrowIfNull(diagnostics);

        var normalizedQuery = query?.Trim() ?? string.Empty;

        var installedRows = installed
            .OrderBy(p => p.Origin)
            .ThenBy(p => p.Extension.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Extension.Id, StringComparer.OrdinalIgnoreCase)
            .Select(ToInstalledRow)
            .ToArray();

        var builtInRows = builtIn
            .Select(ToBuiltInRow)
            .ToArray();

        var bundles = BuildBundles(builtIn, builtInRows);

        // 第三方插件排前、内置模块排后，便于用户第一时间看到自己装的插件
        var allItems = new List<PluginRowItem>(installedRows.Length + builtInRows.Length);
        allItems.AddRange(installedRows);
        allItems.AddRange(builtInRows);

        var filtered = allItems
            .Where(item => MatchesFilter(item, filter) && MatchesQuery(item, normalizedQuery))
            .ToArray();

        var visibleDiagnostics = diagnostics
            .Where(d => d.IsUserVisible)
            .ToArray();

        var dir = string.IsNullOrWhiteSpace(pluginDirectory) ? null : pluginDirectory.Trim();
        var source = string.IsNullOrWhiteSpace(directorySource)
            ? (dir is null ? "未配置" : "本地设置")
            : directorySource.Trim();

        return new PluginManagerSnapshot(
            AllItems: allItems,
            FilteredItems: filtered,
            BuiltInBundles: bundles,
            InstalledItems: installedRows,
            Diagnostics: visibleDiagnostics,
            PluginDirectory: dir,
            DirectorySource: source,
            Filter: filter,
            Query: normalizedQuery);
    }

    /// <summary>在已有快照上切换筛选范围或关键词，不丢目录与诊断信息。</summary>
    public static PluginManagerSnapshot WithFilter(
        PluginManagerSnapshot snapshot,
        PluginFilterKind filter,
        string? query = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var normalizedQuery = query is null ? snapshot.Query : query.Trim();

        var filtered = snapshot.AllItems
            .Where(item => MatchesFilter(item, filter) && MatchesQuery(item, normalizedQuery))
            .ToArray();

        return snapshot with
        {
            FilteredItems = filtered,
            Filter = filter,
            Query = normalizedQuery,
        };
    }

    /// <summary>把加载状态翻成中文，供诊断行直接展示。</summary>
    public static string FormatStatus(ExtensionLoadStatus status) => status switch
    {
        ExtensionLoadStatus.Loaded => "已加载",
        ExtensionLoadStatus.Skipped => "已跳过",
        ExtensionLoadStatus.Failed => "加载失败",
        ExtensionLoadStatus.Rejected => "已拒绝",
        ExtensionLoadStatus.Ambiguous => "多实现冲突",
        _ => status.ToString(),
    };

    private static PluginRowItem ToInstalledRow(LoadedExtension loaded)
    {
        var ext = loaded.Extension;
        var name = string.IsNullOrWhiteSpace(ext.DisplayName) ? ext.Id : ext.DisplayName;
        var slot = string.IsNullOrWhiteSpace(ext.SlotKeyValue)
            ? ext.SlotKey
            : $"{ext.SlotKey} / {ext.SlotKeyValue}";
        var fileName = Path.GetFileName(loaded.AssemblyFile);
        var source = string.IsNullOrWhiteSpace(fileName) ? loaded.AssemblyFile : fileName;
        var canUnload = loaded.Origin == SlotOccupantOrigin.Installed;

        return new PluginRowItem(
            Id: ext.Id,
            Name: name,
            SlotSummary: slot,
            SourceLabel: source,
            Origin: loaded.Origin,
            CanUnload: canUnload,
            StatusNote: canUnload ? "已加载 · 可卸载" : "内置扩展");
    }

    private static PluginRowItem ToBuiltInRow(BuiltInModule module)
    {
        var slot = string.IsNullOrWhiteSpace(module.Key)
            ? module.SlotKey
            : $"{module.SlotKey} / {module.Key}";
        var name = string.IsNullOrWhiteSpace(module.Title) ? module.Id : module.Title;
        var source = module.Kind switch
        {
            BuiltInModuleKind.Sidebar => "核心侧栏",
            BuiltInModuleKind.RightDock => "右栏停靠",
            BuiltInModuleKind.StatusCapsule => "状态胶囊",
            _ => "内置面板",
        };

        return new PluginRowItem(
            Id: module.Id,
            Name: name,
            SlotSummary: slot,
            SourceLabel: source,
            Origin: SlotOccupantOrigin.BuiltIn,
            CanUnload: false,
            StatusNote: module.Subtitle ?? "内置组合包成员");
    }

    private static IReadOnlyList<PluginBundleGroup> BuildBundles(
        IReadOnlyList<BuiltInModule> modules,
        PluginRowItem[] rows)
    {
        var result = new List<PluginBundleGroup>();
        var used = new HashSet<int>();

        foreach (var (slotKey, title, description) in BundleDefinitions)
        {
            var members = new List<PluginRowItem>();
            for (var i = 0; i < modules.Count; i++)
            {
                if (!string.Equals(modules[i].SlotKey, slotKey, StringComparison.Ordinal)) continue;
                members.Add(rows[i]);
                used.Add(i);
            }

            if (members.Count > 0)
                result.Add(new PluginBundleGroup(slotKey, title, description, members));
        }

        var others = new List<PluginRowItem>();
        for (var i = 0; i < modules.Count; i++)
        {
            if (used.Contains(i)) continue;
            others.Add(rows[i]);
        }

        if (others.Count > 0)
            result.Add(new PluginBundleGroup("other", "其他内置模块", "未归类的内置模块", others));

        return result;
    }

    private static bool MatchesFilter(PluginRowItem item, PluginFilterKind filter) => filter switch
    {
        PluginFilterKind.Installed => item.Origin == SlotOccupantOrigin.Installed,
        PluginFilterKind.BuiltIn => item.Origin == SlotOccupantOrigin.BuiltIn,
        _ => true,
    };

    private static bool MatchesQuery(PluginRowItem item, string query)
    {
        if (query.Length == 0) return true;
        return item.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
            || item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || item.SlotSummary.Contains(query, StringComparison.OrdinalIgnoreCase)
            || item.SourceLabel.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (item.StatusNote?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);
    }
}
