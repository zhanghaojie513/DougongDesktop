using DougongDesktop.Ipc;

namespace DougongDesktop.Ui.Core;

/// <summary>
/// 顶部前插更早消息前记录的滚动锚点（P8g M14）。
/// </summary>
/// <remarks>
/// 对应 dsh <c>ChatView.tsx:239-245</c> 的锚点补偿语义：前插之前记下
/// <c>ExtentBefore</c> 与 <c>OffsetBefore</c>，前插测量完成后把滚动偏移
/// 同步增加 <c>extentAfter - extentBefore</c>，确保用户眼前正在读的那条消息不动。
/// </remarks>
public sealed record ScrollAnchorSnapshot(
    double ExtentBefore,
    double OffsetBefore,
    string? AnchorItemId,
    double ViewportY = 0);

/// <summary>
/// 会话历史分页窗口与滚动锚点补偿器（P8g M14）。
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item>打开长会话时只把最近 <see cref="DefaultInitialPageTurns"/> 轮挂进可视列表，
///   更早轮次留在窗口外等待按需前插；</item>
///   <item>每次点击「加载更早」往前扩展 <see cref="DefaultLoadStepTurns"/> 轮，
///   按时间正序返回待前插的轮次切片；</item>
///   <item>为右侧轮次导航条（M13）提供全量轮次 ID 与 <see cref="IsTurnLoaded"/> 判定，
///   让未加载轮次显示为 <see cref="TurnMarkState.Unloaded"/>（<c>scaleX=0.4</c>），
///   点击未加载刻度时通过 <see cref="LoadThroughTurn"/> 按需加载并跳转。</item>
/// </list>
/// </remarks>
public sealed class ConversationHistoryWindow
{
    /// <summary>打开会话时首屏默认加载的最新轮次数。</summary>
    public const int DefaultInitialPageTurns = 8;

    /// <summary>每次点击「加载更早」向前扩展的轮次数。</summary>
    public const int DefaultLoadStepTurns = 8;

    private readonly List<TurnSnapshot> _archivedTurns = [];
    private readonly List<string> _liveTurnIds = [];
    private readonly HashSet<string> _archivedTurnIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _loadedTurnIds = new(StringComparer.Ordinal);

    /// <summary>已加载切片在 <see cref="_archivedTurns"/> 中的起始下标。</summary>
    public int LoadedStartIndex { get; private set; }

    /// <summary>是否存在尚未加载到当前消息流的更早轮次。</summary>
    public bool HasEarlier => LoadedStartIndex > 0;

    /// <summary>尚未加载的更早轮次数。</summary>
    public int UnloadedTurnCount => LoadedStartIndex;

    /// <summary>尚未加载的更早消息条目总数。</summary>
    public int UnloadedItemCount
    {
        get
        {
            var sum = 0;
            for (var i = 0; i < LoadedStartIndex; i++)
                sum += _archivedTurns[i].Items.Count;
            return sum;
        }
    }

    /// <summary>当前已加载到视图中的归档轮次数 + 实时新增轮次数。</summary>
    public int LoadedTurnCount => (_archivedTurns.Count - LoadedStartIndex) + _liveTurnIds.Count;

    /// <summary>会话总轮次数（未加载 + 已加载 + 实时新增）。</summary>
    public int TotalTurnCount => _archivedTurns.Count + _liveTurnIds.Count;

    /// <summary>按轮次 ID 查找已归档快照（供 TurnRail 悬停预览未加载轮次的提示摘要）。</summary>
    public bool TryGetTurn(string turnId, out TurnSnapshot turn)
    {
        foreach (var t in _archivedTurns)
        {
            if (string.Equals(t.Id, turnId, StringComparison.Ordinal))
            {
                turn = t;
                return true;
            }
        }
        turn = null!;
        return false;
    }

    /// <summary>全量轮次 ID（按时间正序，含未加载轮次，供 M13 轮次导航条渲染）。</summary>
    public IReadOnlyList<string> AllTurnIds
    {
        get
        {
            var result = new List<string>(_archivedTurns.Count + _liveTurnIds.Count);
            foreach (var t in _archivedTurns)
                result.Add(t.Id);
            foreach (var id in _liveTurnIds)
                result.Add(id);
            return result;
        }
    }

    /// <summary>载入完整会话快照，返回首屏应挂载的最新一页轮次。</summary>
    public IReadOnlyList<TurnSnapshot> LoadSession(
        IReadOnlyList<TurnSnapshot> turns,
        int? initialPageTurns = null)
    {
        ArgumentNullException.ThrowIfNull(turns);
        Clear();

        var pageSize = Math.Max(1, initialPageTurns ?? DefaultInitialPageTurns);
        foreach (var turn in turns)
        {
            _archivedTurns.Add(turn);
            _archivedTurnIds.Add(turn.Id);
        }

        LoadedStartIndex = Math.Max(0, _archivedTurns.Count - pageSize);
        var initial = new List<TurnSnapshot>(_archivedTurns.Count - LoadedStartIndex);
        for (var i = LoadedStartIndex; i < _archivedTurns.Count; i++)
        {
            initial.Add(_archivedTurns[i]);
            _loadedTurnIds.Add(_archivedTurns[i].Id);
        }

        return initial;
    }

    /// <summary>
    /// 向前加载更早一页轮次；返回按时间正序排列的待前插切片。
    /// </summary>
    public IReadOnlyList<TurnSnapshot> LoadEarlier(int? stepTurns = null)
    {
        if (!HasEarlier) return [];

        var step = Math.Max(1, stepTurns ?? DefaultLoadStepTurns);
        var previousStart = LoadedStartIndex;
        var nextStart = Math.Max(0, previousStart - step);
        LoadedStartIndex = nextStart;

        return SliceAndMarkLoaded(nextStart, previousStart);
    }

    /// <summary>
    /// 加载直至包含指定轮次（用于用户点击 M13 轮次导航条上的未加载刻度时按需补拉）。
    /// </summary>
    public IReadOnlyList<TurnSnapshot> LoadThroughTurn(string turnId)
    {
        if (string.IsNullOrWhiteSpace(turnId) || !HasEarlier) return [];

        var targetIdx = _archivedTurns.FindIndex(t => string.Equals(t.Id, turnId, StringComparison.Ordinal));
        if (targetIdx < 0 || targetIdx >= LoadedStartIndex) return [];

        var previousStart = LoadedStartIndex;
        LoadedStartIndex = targetIdx;

        return SliceAndMarkLoaded(targetIdx, previousStart);
    }

    /// <summary>记录会话载入后实时新增的轮次 ID（保持与归档轮次去重）。</summary>
    public void RecordLiveTurn(string? turnId)
    {
        if (string.IsNullOrWhiteSpace(turnId)) return;
        _loadedTurnIds.Add(turnId);
        if (_archivedTurnIds.Contains(turnId)) return;
        if (!_liveTurnIds.Contains(turnId, StringComparer.Ordinal))
            _liveTurnIds.Add(turnId);
    }

    /// <summary>判断某轮次是否已加载到当前可视列表（false 表示处于未加载前缀）。</summary>
    public bool IsTurnLoaded(string turnId)
    {
        if (string.IsNullOrWhiteSpace(turnId)) return true;
        if (_loadedTurnIds.Contains(turnId)) return true;
        return !_archivedTurnIds.Contains(turnId);
    }

    /// <summary>格式化顶部「加载更早」按钮文案。</summary>
    public string FormatLoadEarlierLabel() =>
        HasEarlier
            ? $"加载更早（还有 {UnloadedTurnCount} 轮）"
            : "已加载全部消息";

    /// <summary>清空分页状态（切换会话或执行 /clear 时调用）。</summary>
    public void Clear()
    {
        _archivedTurns.Clear();
        _liveTurnIds.Clear();
        _archivedTurnIds.Clear();
        _loadedTurnIds.Clear();
        LoadedStartIndex = 0;
    }

    /// <summary>
    /// 计算前插更早内容后的锚点补偿垂直偏移（纯函数，便于无头确定性验证）。
    /// </summary>
    /// <remarks>
    /// 前插前滚动区高度为 <paramref name="extentBefore"/>、偏移为 <paramref name="offsetBefore"/>；
    /// 前插后高度增至 <paramref name="extentAfter"/>，增量 <c>delta = extentAfter - extentBefore</c>。
    /// 把偏移补足 <c>delta</c> 并在合法范围 <c>[0, max(0, extentAfter - viewportHeight)]</c> 内夹取，
    /// 即可保持前插前位于视口顶部的消息纹丝不动。
    /// </remarks>
    public static double ComputeCompensatedOffset(
        double extentBefore,
        double offsetBefore,
        double extentAfter,
        double viewportHeight)
    {
        var delta = extentAfter - extentBefore;
        var target = Math.Max(0, offsetBefore + delta);

        if (viewportHeight > 0 && extentAfter > 0)
        {
            var maxOffset = Math.Max(0, extentAfter - viewportHeight);
            return Math.Clamp(target, 0, maxOffset);
        }

        return target;
    }

    private IReadOnlyList<TurnSnapshot> SliceAndMarkLoaded(int fromInclusive, int toExclusive)
    {
        var slice = new List<TurnSnapshot>(toExclusive - fromInclusive);
        for (var i = fromInclusive; i < toExclusive; i++)
        {
            slice.Add(_archivedTurns[i]);
            _loadedTurnIds.Add(_archivedTurns[i].Id);
        }

        return slice;
    }
}
