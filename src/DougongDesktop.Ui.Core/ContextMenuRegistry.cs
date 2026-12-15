namespace DougongDesktop.Ui.Core;

/// <summary>内置右键菜单扩展表面常量（P8e E8）。</summary>
public static class ContextMenuSurfaces
{
    /// <summary>任意表面通配符（注册到所有右键菜单）。</summary>
    public const string Any = "*";

    /// <summary>右栏文件树的文件或目录条目。</summary>
    public const string FileTreeItem = "file-tree.item";

    /// <summary>中区消息流中的用户或助手消息。</summary>
    public const string ConversationMessage = "conversation.message";

    /// <summary>侧边栏的会话条目。</summary>
    public const string SidebarSession = "sidebar.session";

    /// <summary>侧边栏的工作区文件夹条目（对齐 DSH target: 'workspace'）。</summary>
    public const string SidebarWorkspace = "sidebar.workspace";
}

/// <summary>触发右键菜单时的目标上下文。</summary>
public sealed record ContextMenuTarget(
    string Surface,
    string? TargetId = null,
    string? DisplayText = null,
    bool IsDirectory = false,
    string? Role = null,
    IReadOnlyDictionary<string, string>? Metadata = null);

/// <summary>
/// 一条右键菜单扩展项声明（P8e E8）。
/// </summary>
/// <param name="Id">唯一标识（同表面同 Id 按 <paramref name="Priority"/> 最小者胜出，供插件覆写内置项）。</param>
/// <param name="Surface">目标表面（如 <see cref="ContextMenuSurfaces.FileTreeItem"/> 或 <see cref="ContextMenuSurfaces.Any"/>）。</param>
/// <param name="Label">菜单显示文案。</param>
/// <param name="Execute">点击回调（由注册表做异常隔离，插件异常不会拖垮宿主）。</param>
/// <param name="Group">分组键；相邻不同分组之间自动插入分隔线，空分组不产生多余分隔线。</param>
/// <param name="Order">组内及分组间排序（升序，并列按注册先后）。</param>
/// <param name="Priority">同 Id 竞争优先级（数值小胜出；内置用 100，插件覆写给更小值）。</param>
/// <param name="When">可选可见性谓词；返回 false 或抛异常时该项隐藏。</param>
/// <param name="IsEnabled">可选可用性谓词；返回 false 或抛异常时该项置灰。</param>
/// <param name="IsDanger">是否为破坏性操作（用于视觉区分）。</param>
/// <param name="Origin">来源（默认 <see cref="SlotOccupantOrigin.Installed"/>）。</param>
/// <param name="IconKey">可选语义图标键（如 <c>rename</c>、<c>open-in-app</c> 或 <c>app:vscode</c>）。</param>
/// <param name="ShortcutText">可选右侧快捷键展示文本（如 macOS <c>⌥ ⌘ G</c>）。</param>
/// <param name="SubItemsProvider">可选级联子菜单条目提供器（如「在应用中打开」子菜单）。</param>
public sealed record ContextMenuContribution(
    string Id,
    string Surface,
    string Label,
    Action<ContextMenuTarget> Execute,
    string Group = "default",
    int Order = 100,
    int Priority = 1000,
    Func<ContextMenuTarget, bool>? When = null,
    Func<ContextMenuTarget, bool>? IsEnabled = null,
    bool IsDanger = false,
    SlotOccupantOrigin Origin = SlotOccupantOrigin.Installed,
    string? IconKey = null,
    string? ShortcutText = null,
    Func<ContextMenuTarget, IReadOnlyList<ContextMenuContribution>>? SubItemsProvider = null);

/// <summary>经过上下文求值后的单条可渲染菜单项。</summary>
public sealed record ResolvedContextMenuItem(
    ContextMenuContribution Contribution,
    bool Enabled);

/// <summary>
/// 可选扩展接口：第三方 <see cref="IDesktopUiExtension"/> 实现本接口后，
/// 加载时自动注册右键菜单贡献、卸载时自动回收零残留（P8e E8）。
/// </summary>
public interface IContextMenuContributor
{
    IEnumerable<ContextMenuContribution> GetContextMenuContributions();
}

/// <summary>
/// 右键菜单扩展点注册表（P8e E8）：支持多表面分发、分组排序、条件显隐、同 Id 优先级覆写、
/// 异常隔离与 <see cref="IDisposable"/> 零残留卸载。
/// </summary>
public sealed class ContextMenuRegistry
{
    private sealed record Entry(ContextMenuContribution Contribution, int RegistrationIndex);

    private readonly Dictionary<(string Surface, string Id), List<Entry>> _entries = new();
    private int _nextIndex;

    /// <summary>菜单注册或卸载变化时触发。</summary>
    public event Action? Changed;

    /// <summary>当前生效的唯一菜单注册数。</summary>
    public int Count => _entries.Count;

    /// <summary>注册一条右键菜单项；释放返回句柄即可卸载并恢复被覆写的旧项。</summary>
    public IDisposable Register(ContextMenuContribution contribution)
    {
        ArgumentNullException.ThrowIfNull(contribution);
        ArgumentException.ThrowIfNullOrWhiteSpace(contribution.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(contribution.Surface);
        ArgumentException.ThrowIfNullOrWhiteSpace(contribution.Label);
        ArgumentNullException.ThrowIfNull(contribution.Execute);

        var key = (contribution.Surface, contribution.Id);
        var entry = new Entry(contribution, _nextIndex++);

        if (!_entries.TryGetValue(key, out var list))
            _entries[key] = list = [];

        list.Add(entry);
        Changed?.Invoke();

        return new RegistrationHandle(this, key, entry);
    }

    /// <summary>批量注册多条贡献并返回一个组合卸载句柄（供插件卸载一次清理）。</summary>
    public IDisposable RegisterMany(IEnumerable<ContextMenuContribution> contributions)
    {
        ArgumentNullException.ThrowIfNull(contributions);
        var handles = contributions.Select(Register).ToArray();
        return new CompositeHandle(handles);
    }

    /// <summary>解析指定目标上下文的分组菜单项（已按优先级决胜、条件过滤与分组排序）。</summary>
    public IReadOnlyList<IReadOnlyList<ResolvedContextMenuItem>> ResolveGroups(
        ContextMenuTarget target,
        Action<string, Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(target);

        // 先按 Id 合并匹配当前表面与通配符 "*" 的胜出者（具体表面优先于 "*"，再比 Priority）
        var winnersById = new Dictionary<string, (Entry Entry, bool IsSpecific)>(StringComparer.Ordinal);

        foreach (var ((surface, id), list) in _entries)
        {
            if (list.Count == 0) continue;
            var isSpecific = string.Equals(surface, target.Surface, StringComparison.Ordinal);
            var isWildcard = string.Equals(surface, ContextMenuSurfaces.Any, StringComparison.Ordinal);
            if (!isSpecific && !isWildcard) continue;

            var candidate = PickWinner(list);
            if (!winnersById.TryGetValue(id, out var existing))
            {
                winnersById[id] = (candidate, isSpecific);
                continue;
            }

            // Priority 小者胜；Priority 相同时具体表面优先于通配符，仍相同时按先注册者胜
            var cmp = candidate.Contribution.Priority.CompareTo(existing.Entry.Contribution.Priority);
            if (cmp < 0
                || (cmp == 0 && isSpecific && !existing.IsSpecific)
                || (cmp == 0 && isSpecific == existing.IsSpecific
                    && candidate.RegistrationIndex < existing.Entry.RegistrationIndex))
            {
                winnersById[id] = (candidate, isSpecific);
            }
        }

        var visible = new List<(Entry Entry, bool Enabled)>();
        foreach (var (entry, _) in winnersById.Values)
        {
            var c = entry.Contribution;
            if (!EvaluatePredicate(c.When, target, c.Id, defaultValue: true, onError))
                continue;

            var enabled = EvaluatePredicate(c.IsEnabled, target, c.Id, defaultValue: true, onError);
            visible.Add((entry, enabled));
        }

        if (visible.Count == 0)
            return [];

        return visible
            .GroupBy(x => string.IsNullOrWhiteSpace(x.Entry.Contribution.Group) ? "default" : x.Entry.Contribution.Group,
                StringComparer.Ordinal)
            .OrderBy(g => g.Min(x => x.Entry.Contribution.Order))
            .ThenBy(g => g.Min(x => x.Entry.RegistrationIndex))
            .Select(g => (IReadOnlyList<ResolvedContextMenuItem>)g
                .OrderBy(x => x.Entry.Contribution.Order)
                .ThenBy(x => x.Entry.RegistrationIndex)
                .Select(x => new ResolvedContextMenuItem(x.Entry.Contribution, x.Enabled))
                .ToArray())
            .ToArray();
    }

    /// <summary>安全执行一条菜单项回调，隔离插件异常。</summary>
    public static bool ExecuteSafely(
        ContextMenuContribution contribution,
        ContextMenuTarget target,
        Action<string, Exception>? onError = null)
    {
        try
        {
            contribution.Execute(target);
            return true;
        }
        catch (Exception ex)
        {
            onError?.Invoke(contribution.Id, ex);
            return false;
        }
    }

    private static bool EvaluatePredicate(
        Func<ContextMenuTarget, bool>? predicate,
        ContextMenuTarget target,
        string id,
        bool defaultValue,
        Action<string, Exception>? onError)
    {
        if (predicate is null) return defaultValue;
        try
        {
            return predicate(target);
        }
        catch (Exception ex)
        {
            onError?.Invoke(id, ex);
            return false;
        }
    }

    private static Entry PickWinner(List<Entry> list) =>
        list.OrderBy(e => e.Contribution.Priority)
            .ThenBy(e => e.RegistrationIndex)
            .First();

    private void Unregister((string Surface, string Id) key, Entry entry)
    {
        if (!_entries.TryGetValue(key, out var list)) return;
        if (!list.Remove(entry)) return;
        if (list.Count == 0) _entries.Remove(key);

        Changed?.Invoke();
    }

    private sealed class RegistrationHandle(
        ContextMenuRegistry owner,
        (string Surface, string Id) key,
        Entry entry) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            owner.Unregister(key, entry);
        }
    }

    private sealed class CompositeHandle(IDisposable[] handles) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            foreach (var h in handles) h.Dispose();
        }
    }
}
