using System.Text.Json;
using Dougong.Agent;
using DougongDesktop.Ipc;

using Microsoft.Extensions.AI;

// SDK 的 Dougong.Agent 也有一个 SessionSummary，名字撞了。
// 我们的契约类型不带别名，SDK 那个也不需要——本文件只用前者。
using SessionSummary = DougongDesktop.Ipc.SessionSummary;

namespace DougongDesktop.Framework;

/// <summary>
/// 一个会话的运行时：持有内核装配好的 <see cref="IAgentRuntime"/>，
/// 把它的 <see cref="AgentEvent"/> 流翻译成 IPC 条目。
/// </summary>
/// <remarks>
/// 职责边界很窄，刻意的：它只做**投影**，不做产品决策。
/// 用什么工具、怎么开场、权限策略，都由 <see cref="SessionComposer"/> 在装配时决定。
/// <para>
/// 序号（<see cref="Sequence"/>）是单调递增的，客户端据此检测缺口。
/// 它不是时间戳——重连时客户端拿快照的序号做基准，只能应用更大的。
/// </para>
/// <para>
/// <b>⚠ 延后事项（P4 收尾必须处理）</b>：本类现在把两件事混在一起——
/// <list type="number">
/// <item><b>纯映射</b>：<see cref="AgentEvent"/> → <see cref="ConversationItem"/>（无状态，可测）</item>
/// <item><b>状态容器</b>：序号递增、当前条目 ID、turn 列表（有状态）</item>
/// </list>
/// 换 agent 框架时只有第 1 件要重写。拆开后重写量从 466 行降到约 200 行
/// （见实施方案 §3.6）。
/// <para>
/// <b>现在不拆的理由</b>：P4 还没定下消息流的投影形状，提前拆会返工。
/// <b>触发条件</b>：P4 收尾时。
/// <b>台账位置</b>：vault <c>projects/dougong/Dougong-Desktop-开发计划.md</c> §六之二 第 1 条。
/// </para>
/// </para>
/// </remarks>
public sealed class SessionRuntime : IAsyncDisposable
{
    // The SDK dispatcher lives for the session, while IPC cards belong to one turn.
    // Scope the routing ID to the originating async flow, including parallel tools.
    private static readonly AsyncLocal<(string Session, string Turn)?> DecisionScope = new();
    internal static string? DecisionTurn(string sessionId) =>
        DecisionScope.Value is { } scope && scope.Session == sessionId ? scope.Turn : null;

    // The PTC listener outlives a turn. Bind each callback to its execution instead
    // of the execution context inherited when the listener was first started.
    internal static (string Session, string Turn)? CurrentDecisionScope => DecisionScope.Value;

    internal static async ValueTask<ToolDispatchResult> DispatchInScopeAsync(
        (string Session, string Turn)? scope, IToolDispatcher dispatcher, ToolInvocation invocation, CancellationToken ct)
    {
        var previous = DecisionScope.Value;
        DecisionScope.Value = scope;
        try { return await dispatcher.DispatchAsync(invocation, ct).ConfigureAwait(false); }
        finally { DecisionScope.Value = previous; }
    }

    private readonly IAgentRuntime _runtime;
    private readonly List<TurnSnapshot> _turns = [];
    private readonly object _sync = new();
    private long _lastSequence;
    private CancellationTokenSource? _currentTurn;
    private string? _currentAssistantItemId;

    /// <summary>
    /// 当前正在流式的推理条目。
    /// </summary>
    /// <remarks>
    /// <b>与正文条目分开维护</b>：推理与回答是两条独立的流，交错到达。
    /// 共用一个 Id 会让推理追加到回答里——那正是"把推理当结论"的错误。
    /// </remarks>
    private string? _currentReasoningItemId;

    private readonly Func<long> _nextSequence;
    private readonly SessionGoal _goal;
    private readonly JobRegistry _jobs;
    private readonly IAgentStore? _store;
    private readonly IAsyncDisposable? _owner;
    private readonly Action<SessionRuntime>? _onMetadataChanged;
    private readonly Func<string, CancellationToken, ValueTask<string>>? _summarizer;
    private readonly int _contextWindowTokens;
    private readonly int _requestOutputReserve;
    private readonly string? _compactionPath;
    private volatile ManualCompaction? _manualCompaction;
    private int _cumulativeInputTokens;
    private int _cumulativeOutputTokens;
    private int _cumulativeCacheReadTokens;
    private int _cumulativeCacheWriteTokens;
    private int _cumulativeSteps;
    private long _totalLlmMs;
    private long _totalDecodeMs;
    private long _totalToolMs;
    private long _totalTtftMs;
    private int _ttftSteps;
    private long? _lastTtftMs;
    private EventProjection.Projection.ContextUsage? _lastContextUsage;
    private UsageReportedEvent? _latestUsage;
    private readonly Dictionary<string, TurnUsageInfo> _turnUsages = new(StringComparer.Ordinal);

    /// <param name="nextSequence">
    /// 序号分配器。**必须由宿主提供全局唯一计数器**——
    /// 每会话各自从 0 计数会让同一条连接上的序号错乱
    /// （客户端按严格递增检测缺口，会误判为丢消息）。
    /// </param>
    public SessionRuntime(
        string sessionId,
        string title,
        string workspace,
        IAgentRuntime runtime,
        string? modelName,
        Func<long> nextSequence,
        SessionGoal? goal = null,
        JobRegistry? jobs = null,
        IAgentStore? store = null,
        IAsyncDisposable? owner = null,
        IReadOnlyList<TurnSnapshot>? initialTurns = null,
        DateTimeOffset? initialUpdatedAt = null,
        Action<SessionRuntime>? onMetadataChanged = null,
        Func<string, CancellationToken, ValueTask<string>>? summarizer = null,
        int contextWindowTokens = 0,
        int requestOutputReserve = 4096,
        UsageReportedEvent? initialUsage = null,
        IReadOnlyList<TurnUsageInfo>? initialTurnUsages = null,
        string? agentPresetId = null,
        string? agentPresetName = null,
        string? compactionPath = null)
    {
        SessionId = sessionId;
        Title = title;
        Workspace = workspace;
        ModelName = modelName;
        AgentPresetId = agentPresetId;
        AgentPresetName = agentPresetName;
        _compactionPath = compactionPath;
        _manualCompaction = ManualCompaction.Load(compactionPath);
        _runtime = runtime;
        _nextSequence = nextSequence;
        _goal = goal ?? new SessionGoal();
        _jobs = jobs ?? new JobRegistry(workspace);
        _store = store;
        _owner = owner;
        _onMetadataChanged = onMetadataChanged;
        _summarizer = summarizer;
        _contextWindowTokens = contextWindowTokens;
        _requestOutputReserve = requestOutputReserve;

        if (initialTurns is { Count: > 0 })
            _turns.AddRange(initialTurns);

        if (initialUpdatedAt is { } ts)
            UpdatedAt = ts;

        if (initialUsage is not null)
        {
            _latestUsage = initialUsage with { SessionId = sessionId };
            _cumulativeInputTokens = Math.Max(0, initialUsage.CumulativeInputTokens);
            _cumulativeOutputTokens = Math.Max(0, initialUsage.CumulativeOutputTokens);
            _cumulativeCacheReadTokens = Math.Max(0, initialUsage.CumulativeCacheReadTokens);
            _cumulativeCacheWriteTokens = Math.Max(0, initialUsage.CumulativeCacheWriteTokens);
            _cumulativeSteps = Math.Max(0, initialUsage.StepCount ?? 0);
            _totalLlmMs = Math.Max(0, initialUsage.TotalLlmMs ?? 0);
            _totalToolMs = Math.Max(0, initialUsage.TotalToolMs ?? 0);
            _lastTtftMs = initialUsage.AverageTtftMs ?? initialUsage.LastTtftMs;
            if (initialUsage.OutputTokensPerSecond is { } tps and > 0.1 && _cumulativeOutputTokens > 0)
                _totalDecodeMs = (long)Math.Round(_cumulativeOutputTokens / tps * 1000.0);
            if (_lastTtftMs is { } avgTtft and > 0 && _cumulativeSteps > 0)
            {
                _ttftSteps = _cumulativeSteps;
                _totalTtftMs = avgTtft * _ttftSteps;
            }
            if (initialUsage.ContextWindowTokens is > 0 and var win)
            {
                var est = initialUsage.EstimatedContextTokens ?? initialUsage.VerifiedInputTokens ?? initialUsage.InputTokens ?? 0;
                _lastContextUsage = new EventProjection.Projection.ContextUsage(
                    initialUsage.SystemPromptTokens ?? 0,
                    initialUsage.ToolDefinitionTokens ?? 0,
                    initialUsage.MessageTokens ?? est,
                    est,
                    initialUsage.VerifiedInputTokens,
                    win,
                    initialUsage.WindowRatio ?? Math.Clamp((double)est / win, 0, 1));
            }
        }

        if (initialTurnUsages is { Count: > 0 })
        {
            var turnIds = new HashSet<string>(_turns.Select(t => t.Id), StringComparer.Ordinal);
            foreach (var tu in initialTurnUsages)
            {
                if (tu.EffectiveTotalTokens <= 0) continue;
                var resolvedId = turnIds.Contains(tu.TurnId)
                    ? tu.TurnId
                    : tu.TurnIndex is { } idx && idx >= 0 && idx < _turns.Count
                        ? _turns[idx].Id
                        : null;
                if (resolvedId is not null)
                    _turnUsages[resolvedId] = tu with { TurnId = resolvedId };
            }
        }
        else if (initialUsage is not null && _turns.Count > 0)
        {
            var lastIn = initialUsage.InputTokens ?? 0;
            var lastOut = initialUsage.OutputTokens ?? 0;
            var lastTot = initialUsage.TotalTokens ?? (lastIn + lastOut);
            if (lastTot > 0)
            {
                var lastIndex = _turns.Count - 1;
                var lastTurnId = _turns[lastIndex].Id;
                _turnUsages[lastTurnId] = new TurnUsageInfo(
                    TurnId: lastTurnId,
                    ModelName: modelName,
                    InputTokens: lastIn,
                    OutputTokens: lastOut,
                    CacheReadTokens: initialUsage.CacheReadTokens,
                    CacheWriteTokens: initialUsage.CacheWriteTokens,
                    TotalTokens: lastTot,
                    TurnIndex: lastIndex);
            }
        }
    }

    /// <summary>本会话持有的后台任务注册表（与 job_start/job_output/job_stop/job_list 共用同一实例）。</summary>
    public JobRegistry Jobs => _jobs;

    public TaskContextSession? TaskContext { get; init; }

    /// <summary>列出当前会话的全部后台任务快照。</summary>
    public IReadOnlyList<BackgroundJobInfo> ListJobs() =>
        [.. _jobs.List(SessionId).Select(ToProtocolJob)];

    /// <summary>按游标增量读取指定后台任务的输出与最新状态。</summary>
    public (BackgroundJobInfo Job, string OutputDelta) ReadJobOutput(string jobId, long cursor)
    {
        var snap = _jobs.Read(jobId, cursor);
        return (ToProtocolJob(snap), snap.Output ?? string.Empty);
    }

    /// <summary>停止指定运行中的后台任务并返回最新状态。</summary>
    public BackgroundJobInfo StopJob(string jobId) =>
        ToProtocolJob(_jobs.Stop(jobId));

    private static BackgroundJobInfo ToProtocolJob(JobSnapshot snapshot) => new(
        Id: snapshot.Id,
        Owner: snapshot.Owner,
        Command: snapshot.Command,
        State: snapshot.State switch
        {
            JobState.Running => BackgroundJobState.Running,
            JobState.Finished => BackgroundJobState.Finished,
            JobState.Rejected => BackgroundJobState.Rejected,
            _ => BackgroundJobState.Finished,
        },
        StartedAt: snapshot.StartedAt,
        ExitCode: snapshot.ExitCode,
        NextCursor: snapshot.NextCursor,
        TotalBytes: snapshot.TotalBytes,
        OmittedBytes: snapshot.OmittedBytes,
        Diagnostic: snapshot.Diagnostic);

    /// <summary>本会话持有的目标状态机（与 create_goal/update_goal/get_goal 共用同一实例）。</summary>
    public SessionGoal Goal => _goal;

    /// <summary>把当前 SDK <see cref="GoalSnapshot"/> 投影成 IPC 线上快照；无目标返回 null。</summary>
    public SessionGoalSnapshot? CurrentGoalSnapshot() => ToProtocolGoal(_goal.Current);

    /// <summary>把客户端目标条带的动作应用到 <see cref="SessionGoal"/> 并返回最新快照。</summary>
    public (SessionGoalSnapshot? Goal, string? Error) ApplyGoalCommand(UpdateGoalCommand command)
    {
        if (command.Action == GoalCommandAction.Create)
        {
            if (string.IsNullOrWhiteSpace(command.Objective))
                return (CurrentGoalSnapshot(), "创建目标时必须提供非空目标内容。");

            var created = _goal.Create(command.Objective.Trim(), command.MaxGoalRounds);
            return (ToProtocolGoal(created), null);
        }

        var current = _goal.Current;
        if (current is null)
            return (null, "当前会话没有激活的目标。");

        var sdkAction = command.Action switch
        {
            GoalCommandAction.Edit => GoalAction.Edit,
            GoalCommandAction.Pause => GoalAction.Pause,
            GoalCommandAction.Resume => GoalAction.Resume,
            GoalCommandAction.Complete => GoalAction.Complete,
            GoalCommandAction.Clear => GoalAction.Clear,
            _ => GoalAction.Edit,
        };

        var result = _goal.Update(new GoalUpdateRequest(
            current.Id,
            current.Revision,
            sdkAction,
            command.Objective,
            command.MaxGoalRounds,
            null,
            null));

        return result switch
        {
            GoalUpdateResult.Succeeded => (CurrentGoalSnapshot(), null),
            GoalUpdateResult.Cleared => (null, null),
            GoalUpdateResult.NotFound => (null, "目标不存在。"),
            GoalUpdateResult.VersionConflict => (CurrentGoalSnapshot(), "目标版本冲突，请重试。"),
            GoalUpdateResult.TooEarlyToBlock => (CurrentGoalSnapshot(), "当前轮次不足，暂不能标记阻塞。"),
            GoalUpdateResult.ReasonRequired => (CurrentGoalSnapshot(), "该操作需要提供原因。"),
            _ => (CurrentGoalSnapshot(), $"未知目标操作：{command.Action}"),
        };
    }

    private static SessionGoalSnapshot? ToProtocolGoal(GoalSnapshot? snapshot) =>
        snapshot is null
            ? null
            : new SessionGoalSnapshot(
                Id: snapshot.Id,
                Revision: snapshot.Revision,
                Objective: snapshot.Objective,
                Phase: snapshot.Phase switch
                {
                    GoalPhase.Active => GoalPhaseKind.Active,
                    GoalPhase.Paused => GoalPhaseKind.Paused,
                    GoalPhase.Blocked => GoalPhaseKind.Blocked,
                    GoalPhase.Complete => GoalPhaseKind.Complete,
                    _ => GoalPhaseKind.Active,
                },
                RoundsStarted: snapshot.RoundsStarted,
                MaxGoalRounds: snapshot.MaxGoalRounds,
                BlockedCode: snapshot.BlockedReason?.Code,
                BlockedMessage: snapshot.BlockedReason?.Message);

    public string SessionId { get; }

    public string Title { get; private set; }

    /// <summary>重命名会话并触发元数据落盘。</summary>
    public void Rename(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return;
        lock (_sync)
        {
            Title = title.Trim();
            UpdatedAt = DateTimeOffset.Now;
        }
        _onMetadataChanged?.Invoke(this);
    }

    public string Workspace { get; }

    public string? ModelName { get; }

    /// <summary>该会话创建时锁定的 Agent 预设 ID（对齐 DSH session agentPreset 绑定）。</summary>
    public string? AgentPresetId { get; }

    /// <summary>该会话创建时锁定的 Agent 预设显示名称（如「标准模式」「创造模式」）。</summary>
    public string? AgentPresetName { get; }

    public bool IsRunning => _currentTurn is not null;

    /// <summary>最近一次分配的序号。快照用它做增量基准。</summary>
    public long Sequence => Interlocked.Read(ref _lastSequence);

    public IReadOnlyList<TurnSnapshot> Turns
    {
        get { lock (_sync) return [.. _turns]; }
    }

    // The live JsonlAgentStore holds an exclusive lease. Snapshot its committed records
    // through the store, then let the SDK enforce tool-call pairing on this private copy.
    internal async Task CopyCommittedAsync(Stream destination, CancellationToken ct)
    {
        if (_store == null) throw new InvalidOperationException("会话没有持久化日志。");
        await using var writer = new StreamWriter(destination, new System.Text.UTF8Encoding(false), leaveOpen: true);
        await foreach (var record in _store.ReadCommittedAsync(ct))
        {
            var line = JsonSerializer.Serialize(new { record.Sequence, Kind = record.Kind.ToString(), record.Payload });
            await writer.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
        }
    }

    internal async Task<IReadOnlyList<StoreRecord>> SnapshotCommittedRecordsAsync(CancellationToken ct)
    {
        if (_store == null) return [];
        var list = new List<StoreRecord>();
        await foreach (var record in _store.ReadCommittedAsync(ct).ConfigureAwait(false))
            list.Add(record with { Payload = record.Payload.Clone() });
        return list;
    }

    // UI item IDs and event sequence numbers are not durable log offsets.
    // Match the ordered message stream, including repeated text, before allowing a cut.
    public async Task<MessageBoundary> ResolveBranchAsync(BranchMessageCommand command, CancellationToken ct)
    {
        var source = Snapshot();
        var store = _store ?? throw new InvalidOperationException("会话没有持久化日志。");
        if (source.IsRunning || source.Id != command.SessionId || string.IsNullOrWhiteSpace(command.ItemId))
            throw new InvalidOperationException("请在原会话结束本轮后重新选择消息。");
        var rows = source.Turns.SelectMany(turn => turn.Items.Select(item => (turn.Id, Item: item))).ToArray();
        var target = Array.FindIndex(rows, row => row.Id == command.TurnId && row.Item.Id == command.ItemId);
        if (target < 0 || rows[target].Item is not (UserMessageItem or AssistantMessageItem { IsStreaming: false }))
            throw new InvalidOperationException("分叉消息不存在或尚未完成。");

        long previous = 0;
        int cursor = 0;
        await foreach (var record in store.ReadCommittedAsync(ct))
        {
            if (record.Sequence != ++previous) break;
            if (record.Kind is not (StoreRecordKind.UserInput or StoreRecordKind.ModelResponse)) continue;
            var payload = record.Payload;
            var text = payload.ValueKind == JsonValueKind.String ? payload.GetString() :
                payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("text", out var value) &&
                value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            if (record.Kind == StoreRecordKind.ModelResponse && string.IsNullOrEmpty(text)) continue;
            while (cursor < target && rows[cursor].Item is not (UserMessageItem or AssistantMessageItem)) cursor++;
            bool matches = rows[cursor].Item switch
            {
                UserMessageItem user => record.Kind == StoreRecordKind.UserInput &&
                    (text == user.Text || text?.StartsWith(user.Text + "\n\n", StringComparison.Ordinal) == true),
                AssistantMessageItem assistant => record.Kind == StoreRecordKind.ModelResponse && text == assistant.Text,
                _ => false
            };
            if (!matches) break;
            if (cursor == target) return new(record.Sequence, target + 1);
            cursor++;
        }
        throw new InvalidOperationException("找不到与该消息一致的日志记录，请重新打开会话再试。");
    }

    public SessionSnapshot Snapshot()
    {
        lock (_sync)
        {
            return new SessionSnapshot(
                SessionId, Title, Workspace, Sequence, [.. _turns], IsRunning, ModelName, AgentPresetId, AgentPresetName);
        }
    }

    /// <summary>
    /// 返回该会话最近一次实测用量遥测；若为历史遗留会话（尚无落盘实测用量）但已有真实消息且已知模型上下文窗口，
    /// 则仅返回诚实的上下文估算值（不伪造实测 Token / 缓存命中 / tok/s）。
    /// </summary>
    public UsageReportedEvent? LatestUsageSnapshot()
    {
        lock (_sync)
        {
            if (_latestUsage is not null)
            {
                return _latestUsage with
                {
                    SessionId = SessionId,
                    TurnCount = Math.Max(_turns.Count, _latestUsage.TurnCount ?? 0),
                    StepCount = Math.Max(_cumulativeSteps, _latestUsage.StepCount ?? 0),
                };
            }

            if (_turns.Count == 0 || _contextWindowTokens <= 0)
                return null;

            long msgChars = 0;
            var assistantSteps = 0;
            foreach (var turn in _turns)
            {
                foreach (var item in turn.Items)
                {
                    switch (item)
                    {
                        case UserMessageItem u:
                            msgChars += u.Text.Length;
                            break;
                        case AssistantMessageItem a:
                            msgChars += a.Text.Length;
                            assistantSteps++;
                            break;
                        case ReasoningItem r:
                            msgChars += r.Text.Length;
                            break;
                        case ToolCallItem tc:
                            msgChars += (tc.ArgumentsJson?.Length ?? 0) + (tc.ResultText?.Length ?? 0);
                            break;
                    }
                }
            }

            if (msgChars <= 0) return null;
            var estMsgTokens = (int)Math.Max(1, Math.Ceiling(msgChars / 2.8));
            var ratio = Math.Clamp((double)estMsgTokens / _contextWindowTokens, 0, 1);
            return new UsageReportedEvent
            {
                Sequence = 0,
                SessionId = SessionId,
                MessageTokens = estMsgTokens,
                EstimatedContextTokens = estMsgTokens,
                ContextWindowTokens = _contextWindowTokens,
                WindowRatio = ratio,
                TurnCount = _turns.Count,
                StepCount = assistantSteps > 0 ? assistantSteps : _turns.Count,
            };
        }
    }

    /// <summary>返回按轮次排序的各轮实测 Token 用量明细（用于元数据落盘与 <see cref="SessionOpenedEvent.TurnUsages"/> 恢复）。</summary>
    public IReadOnlyList<TurnUsageInfo> TurnUsagesSnapshot()
    {
        lock (_sync)
        {
            if (_turnUsages.Count == 0) return [];
            var result = new List<TurnUsageInfo>(_turnUsages.Count);
            for (var i = 0; i < _turns.Count; i++)
            {
                var tid = _turns[i].Id;
                if (_turnUsages.TryGetValue(tid, out var tu))
                    result.Add(tu with { TurnIndex = i });
            }
            return result;
        }
    }

    public SessionSummary Summary() => new(
        SessionId,
        Title,
        Workspace,
        UpdatedAt,
        Turns.Sum(t => t.Items.Count),
        HasPendingApproval,
        AgentPresetId,
        AgentPresetName);

    public DateTimeOffset UpdatedAt { get; private set; } = DateTimeOffset.Now;

    public bool HasPendingApproval { get; set; }

    /// <summary>
    /// 跑一个回合。事件边产出边回调，调用方负责推给客户端。
    /// </summary>
    /// <remarks>
    /// <paramref name="emit"/> 收到的每个事件都带新的序号。
    /// 这里不做节流：文本增量本来就不多，过早优化会让"流式"变成"分段刷新"。
    /// </remarks>
    public async Task RunTurnAsync(
        string userInput,
        Func<ServerEvent, Task> emit,
        CancellationToken cancellationToken,
        string? userSkill = null,
        IReadOnlyList<string>? attachments = null)
    {
        var normalizedAttachments = attachments?
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Select(a => a.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var turnId = $"turn-{Guid.NewGuid():N}"[..13];
        var turn = new TurnSnapshot(turnId, DateTimeOffset.Now, TurnStatus.Running, []);

        lock (_sync)
        {
            _turns.Add(turn);
            if (string.IsNullOrWhiteSpace(Title) || string.Equals(Title, "新会话", StringComparison.Ordinal))
            {
                var trimmed = userInput.Trim();
                if (trimmed.Length > 0)
                    Title = trimmed.Length > 24 ? trimmed[..24] : trimmed;
            }
            UpdatedAt = DateTimeOffset.Now;
        }

        var previousScope = DecisionScope.Value;
        TurnCompletedEvent completion;
        _currentTurn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _currentAssistantItemId = null;
        _currentReasoningItemId = null;


        try
        {
            await emit(new TurnStartedEvent
            {
                Sequence = NextSequence(),
                SessionId = SessionId,
                TurnId = turnId,
            }).ConfigureAwait(false);

            var lastGoalFingerprint = GoalFingerprint();
            var lastJobsFingerprint = JobsFingerprint();
            if (_goal.Current?.Phase == GoalPhase.Active)
            {
                _goal.BeginRound();
                lastGoalFingerprint = await EmitGoalIfChangedAsync(lastGoalFingerprint, emit).ConfigureAwait(false);
            }

            // 用户输入作为第一条条目出现，先于任何模型输出。
            await AppendItemAsync(turnId, new UserMessageItem
            {
                At = DateTimeOffset.Now,
                Id = NextItemId(),
                Text = userInput,
                Attachments = normalizedAttachments is { Length: > 0 } ? normalizedAttachments : null,
            }, emit).ConfigureAwait(false);

            // 实验性插件「随对话更新的标题」：开启后每轮都按最新主题更新会话标题；未开启时仅首轮仍为默认标题时派生
            if (!string.IsNullOrWhiteSpace(userInput))
            {
                var dynamicTitles = BuiltInPluginsConfigStore.IsExperimentalEnabled("session-titles");
                if (dynamicTitles || string.Equals(Title, "新会话", StringComparison.Ordinal))
                {
                    var derived = SessionTitle.FromUserInput(userInput);
                    if (!string.IsNullOrWhiteSpace(derived)
                        && !string.Equals(derived, SessionTitle.Empty, StringComparison.Ordinal)
                        && !string.Equals(derived, Title, StringComparison.Ordinal))
                    {
                        Rename(derived);
                    }
                }
            }

            // 优先从持久化 store 重放完整历史（含严格配对的 tool_calls / tool_call_id）；
            // 无 store 的纯内存测试运行时回退到内存 turns 投影。
            var history = await BuildHistoryAsync(_currentTurn.Token).ConfigureAwait(false);

            var modelInput = userInput;
            if (normalizedAttachments is { Length: > 0 })
            {
                var attachmentContext = await BuildAttachmentContextAsync(
                    Workspace, normalizedAttachments, _currentTurn.Token).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(attachmentContext))
                    modelInput = $"{modelInput}\n\n{attachmentContext}";
            }

            if (userSkill is not null)
            {
                var definition = await SessionComposer.CreateSkillDiscovery(Workspace)
                    .LoadAsync(userSkill, _currentTurn.Token).ConfigureAwait(false);
                var available = definition is not null && definition.Metadata.UserInvocable;
                var error = available ? null : $"Skill「{userSkill}」不存在或不允许用户调用。";
                await AppendItemAsync(turnId, new ToolCallItem
                {
                    At = DateTimeOffset.Now,
                    Id = NextItemId(),
                    InvocationId = Guid.NewGuid().ToString("N"),
                    ToolName = "skill",
                    ArgumentsJson = JsonSerializer.Serialize(new { name = userSkill }),
                    Status = available ? ToolCallStatus.Succeeded : ToolCallStatus.Failed,
                    ResultText = available ? definition!.Content : null,
                    Diagnostic = error,
                }, emit).ConfigureAwait(false);
                if (error is not null) throw new InvalidOperationException(error);
                modelInput = $"{modelInput}\n\n以下为用户选定的 Skill 说明：\n{definition!.Content}";
            }

            var request = new AgentRunRequest(
                SessionId, turnId, history, modelInput);

            var outcome = AgentRunOutcome.Completed;
            string? diagnostic = null;
            var turnSw = System.Diagnostics.Stopwatch.StartNew();
            var stepSw = System.Diagnostics.Stopwatch.StartNew();
            long? firstTokenElapsedMs = null;
            var sawStepOutput = false;
            var turnInputTokens = 0;
            var turnOutputTokens = 0;
            var turnCacheReadTokens = 0;
            var turnCacheWriteTokens = 0;
            var sawTurnCacheRead = false;
            var sawTurnCacheWrite = false;
            var turnIndex = Math.Max(0, _turns.Count - 1);

            DecisionScope.Value = (SessionId, turnId);
            TaskContext?.BeginTurn(turnId, userInput, e => emit(e with { Sequence = NextSequence() }));
            await foreach (var evt in _runtime.RunAsync(request, _currentTurn.Token)
                               .ConfigureAwait(false))
            {
                // 投影逻辑在 EventProjection（纯映射），这里只做状态维护。
                // 换 agent 框架时只改 EventProjection，这段不动。
                switch (EventProjection.Map(evt))
                {
                    case EventProjection.Projection.TextDelta delta:
                        if (firstTokenElapsedMs is null)
                        {
                            firstTokenElapsedMs = stepSw.ElapsedMilliseconds;
                            _lastTtftMs = firstTokenElapsedMs;
                        }
                        sawStepOutput = true;
                        await AppendTextDeltaAsync(turnId, delta.Text, emit).ConfigureAwait(false);
                        break;

                    case EventProjection.Projection.ReasoningDelta reasoning:
                        if (firstTokenElapsedMs is null)
                        {
                            firstTokenElapsedMs = stepSw.ElapsedMilliseconds;
                            _lastTtftMs = firstTokenElapsedMs;
                        }
                        sawStepOutput = true;
                        await AppendReasoningDeltaAsync(turnId, reasoning.Text, emit).ConfigureAwait(false);
                        break;

                    case EventProjection.Projection.Added added:
                        // 工具调用 / 计划 / 系统提示等新条目进入时，先封口当前步的流式正文与思考，
                        // 避免下一步模型回复无换行续接到上一步旧条目里、或把正文留在工具块上方造成顺序错乱。
                        await SealCurrentStreamingItemsAsync(turnId, emit).ConfigureAwait(false);
                        await AppendItemAsync(turnId, added.Item, emit).ConfigureAwait(false);
                        break;

                    case EventProjection.Projection.ToolCompleted completed:
                        await SealCurrentStreamingItemsAsync(turnId, emit).ConfigureAwait(false);
                        if (completed.Result.ExecutionElapsed is { } execDur)
                            _totalToolMs += Math.Max(0, (long)execDur.TotalMilliseconds);
                        await UpdateToolCallAsync(turnId, completed.Result, emit).ConfigureAwait(false);
                        lastGoalFingerprint = await EmitGoalIfChangedAsync(lastGoalFingerprint, emit).ConfigureAwait(false);
                        lastJobsFingerprint = await EmitJobsIfChangedAsync(lastJobsFingerprint, emit).ConfigureAwait(false);
                        stepSw.Restart();
                        firstTokenElapsedMs = null;
                        sawStepOutput = false;
                        break;

                    case EventProjection.Projection.Usage usage:
                        var stepElapsedMs = Math.Max(1, stepSw.ElapsedMilliseconds);
                        _cumulativeSteps++;
                        _totalLlmMs += stepElapsedMs;
                        if (firstTokenElapsedMs is { } stepTtft)
                        {
                            _totalTtftMs += Math.Max(0, stepTtft);
                            _ttftSteps++;
                        }
                        var decodeMs = sawStepOutput && firstTokenElapsedMs is { } ttft
                            ? Math.Max(1, stepElapsedMs - ttft)
                            : stepElapsedMs;
                        if (usage.OutputTokens is > 0)
                            _totalDecodeMs += decodeMs;
                        _cumulativeInputTokens += usage.InputTokens ?? 0;
                        _cumulativeOutputTokens += usage.OutputTokens ?? 0;
                        _cumulativeCacheReadTokens += usage.CacheReadTokens ?? 0;
                        _cumulativeCacheWriteTokens += usage.CacheWriteTokens ?? 0;
                        turnInputTokens += usage.InputTokens ?? 0;
                        turnOutputTokens += usage.OutputTokens ?? 0;
                        if (usage.CacheReadTokens is { } cr)
                        {
                            turnCacheReadTokens += cr;
                            sawTurnCacheRead = true;
                        }
                        if (usage.CacheWriteTokens is { } cw)
                        {
                            turnCacheWriteTokens += cw;
                            sawTurnCacheWrite = true;
                        }
                        var turnTotal = turnInputTokens + turnOutputTokens;
                        if (turnTotal == 0 && usage.TotalTokens is > 0)
                            turnTotal = usage.TotalTokens.Value;
                        TurnUsageInfo? turnUsageInfo = turnTotal > 0
                            ? new TurnUsageInfo(
                                TurnId: turnId,
                                ModelName: ModelName,
                                InputTokens: turnInputTokens,
                                OutputTokens: turnOutputTokens,
                                CacheReadTokens: sawTurnCacheRead ? turnCacheReadTokens : null,
                                CacheWriteTokens: sawTurnCacheWrite && turnCacheWriteTokens > 0 ? turnCacheWriteTokens : null,
                                TotalTokens: turnTotal,
                                TurnIndex: turnIndex)
                            : null;
                        double? tps = _totalDecodeMs > 0 && _cumulativeOutputTokens > 0
                            ? _cumulativeOutputTokens / (_totalDecodeMs / 1000.0)
                            : null;
                        long? avgTtft = _ttftSteps > 0 ? _totalTtftMs / _ttftSteps : _lastTtftMs;
                        var usageEvent = new UsageReportedEvent
                        {
                            Sequence = NextSequence(),
                            SessionId = SessionId,
                            TurnId = turnId,
                            InputTokens = usage.InputTokens,
                            OutputTokens = usage.OutputTokens,
                            CacheReadTokens = usage.CacheReadTokens,
                            CacheWriteTokens = usage.CacheWriteTokens,
                            TotalTokens = usage.TotalTokens,
                            CumulativeInputTokens = _cumulativeInputTokens,
                            CumulativeOutputTokens = _cumulativeOutputTokens,
                            CumulativeCacheReadTokens = _cumulativeCacheReadTokens,
                            CumulativeCacheWriteTokens = _cumulativeCacheWriteTokens,
                            SystemPromptTokens = _lastContextUsage?.SystemPromptTokens,
                            ToolDefinitionTokens = _lastContextUsage?.ToolDefinitionTokens,
                            MessageTokens = _lastContextUsage?.MessageTokens,
                            EstimatedContextTokens = _lastContextUsage?.EstimatedTotalTokens,
                            VerifiedInputTokens = _lastContextUsage?.VerifiedInputTokens ?? usage.InputTokens,
                            ContextWindowTokens = _lastContextUsage?.ContextWindowTokens ?? (_contextWindowTokens > 0 ? _contextWindowTokens : null),
                            WindowRatio = _lastContextUsage?.WindowRatio,
                            TurnCount = _turns.Count,
                            StepCount = _cumulativeSteps,
                            OutputTokensPerSecond = tps,
                            TotalLlmMs = _totalLlmMs,
                            TotalToolMs = _totalToolMs,
                            LastTtftMs = _lastTtftMs,
                            AverageTtftMs = avgTtft,
                            TurnUsage = turnUsageInfo,
                        };
                        lock (_sync)
                        {
                            _latestUsage = usageEvent;
                            if (turnUsageInfo is not null)
                                _turnUsages[turnId] = turnUsageInfo;
                        }
                        await emit(usageEvent).ConfigureAwait(false);
                        stepSw.Restart();
                        firstTokenElapsedMs = null;
                        sawStepOutput = false;
                        break;

                    case EventProjection.Projection.ContextUsage ctxUsage:
                        _lastContextUsage = ctxUsage;
                        double? ctxTps = _totalDecodeMs > 0 && _cumulativeOutputTokens > 0
                            ? _cumulativeOutputTokens / (_totalDecodeMs / 1000.0)
                            : null;
                        long? ctxAvgTtft = _ttftSteps > 0 ? _totalTtftMs / _ttftSteps : _lastTtftMs;
                        var ctxUsageEvent = new UsageReportedEvent
                        {
                            Sequence = NextSequence(),
                            SessionId = SessionId,
                            TurnId = turnId,
                            CumulativeInputTokens = _cumulativeInputTokens,
                            CumulativeOutputTokens = _cumulativeOutputTokens,
                            CumulativeCacheReadTokens = _cumulativeCacheReadTokens,
                            CumulativeCacheWriteTokens = _cumulativeCacheWriteTokens,
                            SystemPromptTokens = ctxUsage.SystemPromptTokens,
                            ToolDefinitionTokens = ctxUsage.ToolDefinitionTokens,
                            MessageTokens = ctxUsage.MessageTokens,
                            EstimatedContextTokens = ctxUsage.EstimatedTotalTokens,
                            VerifiedInputTokens = ctxUsage.VerifiedInputTokens,
                            ContextWindowTokens = ctxUsage.ContextWindowTokens,
                            WindowRatio = ctxUsage.WindowRatio,
                            TurnCount = _turns.Count,
                            StepCount = _cumulativeSteps,
                            OutputTokensPerSecond = ctxTps,
                            TotalLlmMs = _totalLlmMs,
                            TotalToolMs = _totalToolMs,
                            LastTtftMs = _lastTtftMs,
                            AverageTtftMs = ctxAvgTtft,
                        };
                        lock (_sync) { _latestUsage = ctxUsageEvent; }
                        await emit(ctxUsageEvent).ConfigureAwait(false);
                        break;

                    case EventProjection.Projection.Signal signal:
                        outcome = signal.Outcome;
                        diagnostic = signal.Diagnostic;
                        break;

                    case EventProjection.Projection.Updated updated:
                        await emit(new ItemUpdatedEvent
                        {
                            Sequence = NextSequence(),
                            SessionId = SessionId,
                            Item = updated.Item,
                        }).ConfigureAwait(false);
                        break;

                    case EventProjection.Projection.Ignored:
                        break;
                }
            }

            var status = outcome switch
            {
                AgentRunOutcome.Completed => TurnStatus.Completed,
                AgentRunOutcome.Cancelled => TurnStatus.Cancelled,
                _ => TurnStatus.Failed,
            };

            var finalized = CompleteTurn(turnId, status);
            await EmitFinalizedItemsAsync(finalized, emit).ConfigureAwait(false);

            completion = new TurnCompletedEvent
            {
                Sequence = NextSequence(),
                SessionId = SessionId,
                TurnId = turnId,
                Status = status,
                Diagnostic = diagnostic,
            };
        }
        catch (OperationCanceledException)
        {
            var finalized = CompleteTurn(turnId, TurnStatus.Cancelled);
            await EmitFinalizedItemsAsync(finalized, emit).ConfigureAwait(false);
            completion = new TurnCompletedEvent
            {
                Sequence = NextSequence(),
                SessionId = SessionId,
                TurnId = turnId,
                Status = TurnStatus.Cancelled,
                Diagnostic = "已取消。",
            };
        }
        catch (Exception ex)
        {
            var finalized = CompleteTurn(turnId, TurnStatus.Failed);
            await EmitFinalizedItemsAsync(finalized, emit).ConfigureAwait(false);
            completion = new TurnCompletedEvent
            {
                Sequence = NextSequence(),
                SessionId = SessionId,
                TurnId = turnId,
                Status = TurnStatus.Failed,
                Diagnostic = $"{ex.GetType().Name}: {ex.Message}",
            };
        }
        finally
        {
            DecisionScope.Value = previousScope;
            TaskContext?.EndTurn();
            _currentTurn?.Dispose();
            _currentTurn = null;
            UpdatedAt = DateTimeOffset.Now;
            _onMetadataChanged?.Invoke(this);
        }
        // A listener may start the next queued turn as soon as it receives this event.
        await emit(completion).ConfigureAwait(false);
    }

    public void Cancel()
    {
        try
        {
            _currentTurn?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 回合已经结束，取消是空操作。
        }
    }

    public async ValueTask DisposeAsync()
    {
        _currentTurn?.Dispose();
        _jobs.Dispose();

        if (_owner is not null)
        {
            try
            {
                await _owner.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // 释放内核宿主时忽略已释放异常
            }
        }

        if (_store is IAsyncDisposable asyncStore)
        {
            try
            {
                await asyncStore.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // 忽略重复释放
            }
        }
        else if (_store is IDisposable syncStore)
        {
            try
            {
                syncStore.Dispose();
            }
            catch
            {
                // 忽略重复释放
            }
        }
    }

    private string JobsFingerprint()
    {
        var list = _jobs.List(SessionId);
        if (list.Count == 0) return string.Empty;
        return string.Join("|", list.Select(j => $"{j.Id}:{(int)j.State}:{j.ExitCode}:{j.TotalBytes}"));
    }

    private async Task<string> EmitJobsIfChangedAsync(string previous, Func<ServerEvent, Task> emit)
    {
        var current = JobsFingerprint();
        if (string.Equals(current, previous, StringComparison.Ordinal)) return previous;

        await emit(new JobsListedEvent
        {
            Sequence = NextSequence(),
            SessionId = SessionId,
            Jobs = ListJobs(),
        }).ConfigureAwait(false);
        return current;
    }

    private (string? Id, int Revision, int Rounds) GoalFingerprint() =>
        _goal.Current is { } g ? (g.Id, g.Revision, g.RoundsStarted) : (null, -1, -1);

    private async Task<(string? Id, int Revision, int Rounds)> EmitGoalIfChangedAsync(
        (string? Id, int Revision, int Rounds) previous,
        Func<ServerEvent, Task> emit)
    {
        var current = GoalFingerprint();
        if (current == previous) return previous;

        await emit(new GoalUpdatedEvent
        {
            Sequence = NextSequence(),
            SessionId = SessionId,
            Goal = CurrentGoalSnapshot(),
        }).ConfigureAwait(false);
        return current;
    }

    // ── 内部：条目维护 ───────────────────────────────────────

    private async Task SealCurrentStreamingItemsAsync(
        string turnId, Func<ServerEvent, Task> emit)
    {
        if (_currentReasoningItemId is { } reasoningId)
        {
            _currentReasoningItemId = null;
            var finalizedReasoning = UpdateItem<ReasoningItem>(
                turnId, reasoningId,
                existing => existing.IsStreaming ? existing with { IsStreaming = false } : existing);
            if (finalizedReasoning is not null)
            {
                await emit(new ItemUpdatedEvent
                {
                    Sequence = NextSequence(),
                    SessionId = SessionId,
                    Item = finalizedReasoning,
                }).ConfigureAwait(false);
            }
        }

        if (_currentAssistantItemId is { } assistantId)
        {
            _currentAssistantItemId = null;
            var finalizedAssistant = UpdateItem<AssistantMessageItem>(
                turnId, assistantId,
                existing => existing.IsStreaming ? existing with { IsStreaming = false } : existing);
            if (finalizedAssistant is not null)
            {
                await emit(new ItemUpdatedEvent
                {
                    Sequence = NextSequence(),
                    SessionId = SessionId,
                    Item = finalizedAssistant,
                }).ConfigureAwait(false);
            }
        }
    }

    private async Task AppendTextDeltaAsync(
        string turnId, string text, Func<ServerEvent, Task> emit)
    {
        // 本步正文开始流出时先封口本步的流式推理块
        if (_currentReasoningItemId is { } reasoningId)
        {
            _currentReasoningItemId = null;
            var finalizedReasoning = UpdateItem<ReasoningItem>(
                turnId, reasoningId,
                existing => existing.IsStreaming ? existing with { IsStreaming = false } : existing);
            if (finalizedReasoning is not null)
            {
                await emit(new ItemUpdatedEvent
                {
                    Sequence = NextSequence(),
                    SessionId = SessionId,
                    Item = finalizedReasoning,
                }).ConfigureAwait(false);
            }
        }

        if (_currentAssistantItemId is null)
        {
            var item = new AssistantMessageItem
            {
                At = DateTimeOffset.Now,
               Id = NextItemId(),
                Text = text,
                IsStreaming = true,
            };
            _currentAssistantItemId = item.Id;
            await AppendItemAsync(turnId, item, emit).ConfigureAwait(false);
            return;
        }

        var updated = UpdateItem<AssistantMessageItem>(
            turnId, _currentAssistantItemId,
            existing => existing with { Text = existing.Text + text });

        if (updated is not null)
        {
            await emit(new ItemUpdatedEvent
            {
                Sequence = NextSequence(),
                SessionId = SessionId,
                Item = updated,
            }).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 追加推理增量。
    /// </summary>
    /// <remarks>
    /// 与正文增量同构，但维护独立的条目 Id。
    /// <para>
    /// <b>推理条目标记 IsStreaming</b>：它随 provider 逐段到达，
    /// 不标的话界面上会显示成"已经写完了的一段引用"，
    /// 用户会误以为那是模型给出的结论。
    /// </para>
    /// </remarks>
    private async Task AppendReasoningDeltaAsync(
        string turnId, string text, Func<ServerEvent, Task> emit)
    {
        // 若上一条正文仍在流式态却收到了新一轮思考，说明已进入新一步，先封口旧正文
        if (_currentAssistantItemId is { } assistantId)
        {
            _currentAssistantItemId = null;
            var finalizedAssistant = UpdateItem<AssistantMessageItem>(
                turnId, assistantId,
                existing => existing.IsStreaming ? existing with { IsStreaming = false } : existing);
            if (finalizedAssistant is not null)
            {
                await emit(new ItemUpdatedEvent
                {
                    Sequence = NextSequence(),
                    SessionId = SessionId,
                    Item = finalizedAssistant,
                }).ConfigureAwait(false);
            }
        }

        if (_currentReasoningItemId is null)
        {
            var item = new ReasoningItem
            {
                At = DateTimeOffset.Now,
               Id = NextItemId(),
                Text = text,
                IsStreaming = true,
            };
            _currentReasoningItemId = item.Id;
            await AppendItemAsync(turnId, item, emit).ConfigureAwait(false);
            return;
        }

        var updated = UpdateItem<ReasoningItem>(
            turnId, _currentReasoningItemId,
            existing => existing with { Text = existing.Text + text });

        if (updated is not null)
        {
            await emit(new ItemUpdatedEvent
            {
                Sequence = NextSequence(),
                SessionId = SessionId,
                Item = updated,
            }).ConfigureAwait(false);
        }
    }

    private async Task UpdateToolCallAsync(
        string turnId, ToolDispatchResult result, Func<ServerEvent, Task> emit)
    {
        var itemId = EventProjection.ToolItemId(result.InvocationId);
        // 统一走 EventProjection.ApplyToolResult，保留 ApprovalElapsed / ExecutionElapsed 与全部终态语义
        var updated = UpdateItem<ToolCallItem>(
            turnId, itemId, existing => EventProjection.ApplyToolResult(existing, result));

        if (updated is not null)
        {
            await emit(new ItemUpdatedEvent
            {
                Sequence = NextSequence(),
                SessionId = SessionId,
                Item = updated,
            }).ConfigureAwait(false);
        }
    }

    private async Task AppendItemAsync(
        string turnId, ConversationItem item, Func<ServerEvent, Task> emit)
    {
        lock (_sync)
        {
            var index = _turns.FindIndex(t => t.Id == turnId);
            if (index >= 0)
            {
                _turns[index] = _turns[index] with
                {
                    Items = [.. _turns[index].Items, item],
                };
            }
            UpdatedAt = DateTimeOffset.Now;
        }

        await emit(new ItemAddedEvent
        {
            Sequence = NextSequence(),
            SessionId = SessionId,
            TurnId = turnId,
            Item = item,
        }).ConfigureAwait(false);
    }

    private T? UpdateItem<T>(string turnId, string itemId, Func<T, T> update)
        where T : ConversationItem
    {
        lock (_sync)
        {
            var turnIndex = _turns.FindIndex(t => t.Id == turnId);
            if (turnIndex < 0) return null;

            var items = _turns[turnIndex].Items;
            var itemIndex = items.ToList().FindIndex(i => i.Id == itemId);
            if (itemIndex < 0 || items[itemIndex] is not T existing) return null;

            var updated = update(existing);
            var newItems = items.ToList();
            newItems[itemIndex] = updated;
            _turns[turnIndex] = _turns[turnIndex] with { Items = newItems };
            UpdatedAt = DateTimeOffset.Now;
            return updated;
        }
    }

    private async Task EmitFinalizedItemsAsync(
        IReadOnlyList<ConversationItem> finalized,
        Func<ServerEvent, Task> emit)
    {
        foreach (var item in finalized)
        {
            await emit(new ItemUpdatedEvent
            {
                Sequence = NextSequence(),
                SessionId = SessionId,
                Item = item,
            }).ConfigureAwait(false);
        }
    }

    private IReadOnlyList<ConversationItem> CompleteTurn(string turnId, TurnStatus status)
    {
        var finalized = new List<ConversationItem>();
        lock (_sync)
        {
            var index = _turns.FindIndex(t => t.Id == turnId);
            if (index >= 0)
            {
                _turns[index] = _turns[index] with { Status = status };
            }

            // 流式结束：把 IsStreaming 关掉并同步推送给前端，UI 据此移除光标并挂载尾部操作栏。
            if (_turns.Count > 0)
            {
                var targetIndex = index >= 0 ? index : _turns.Count - 1;
                var items = _turns[targetIndex].Items.ToList();
                for (var i = 0; i < items.Count; i++)
                {
                    var updated = items[i] switch
                    {
                        AssistantMessageItem { IsStreaming: true } a => (ConversationItem)(a with { IsStreaming = false }),
                        ReasoningItem { IsStreaming: true } r => r with { IsStreaming = false },
                        _ => null,
                    };
                    if (updated is not null)
                    {
                        items[i] = updated;
                        finalized.Add(updated);
                    }
                }

                _turns[targetIndex] = _turns[targetIndex] with { Items = items };
            }
            UpdatedAt = DateTimeOffset.Now;
        }
        return finalized;
    }

    /// <summary>
    /// 手动触发一次上下文摘要压缩（对应 <c>/compact</c> 命令）：
    /// 复用 SDK <see cref="SlidingWindowCompactor"/>（<c>force: true</c>）与 <see cref="SummarizingCompactionTask"/>，
    /// 成功后记录检查点，后续回合发送给模型的历史自动应用压缩结果。
    /// </summary>
    public async Task<SessionCompactedEvent> CompactNowAsync(
        string requestId,
        string? instruction = null,
        CancellationToken cancellationToken = default)
    {
        if (IsRunning)
        {
            return new SessionCompactedEvent
            {
                Sequence = _nextSequence(),
                RequestId = requestId,
                SessionId = SessionId,
                Applied = false,
                Error = "当前回合正在运行中，请等待本轮结束后再执行 /compact。",
            };
        }

        if (_summarizer is null)
        {
            return new SessionCompactedEvent
            {
                Sequence = _nextSequence(),
                RequestId = requestId,
                SessionId = SessionId,
                Applied = false,
                Error = "当前未配置可用模型连接，无法生成上下文摘要。",
            };
        }

        var raw = await RawHistoryAsync(cancellationToken).ConfigureAwait(false);
        var history = ApplyManualCompaction(raw);
        if (history.Count < 4)
        {
            return new SessionCompactedEvent
            {
                Sequence = _nextSequence(),
                RequestId = requestId,
                SessionId = SessionId,
                Applied = false,
                Diagnostic = $"当前历史仅 {history.Count} 条消息，暂无需压缩。",
            };
        }

        var window = _contextWindowTokens > 0 ? _contextWindowTokens : 128_000;
        var reserve = _requestOutputReserve > 0 ? _requestOutputReserve : 4096;
        var preservedHead = 1;
        var preservedTail = Math.Min(4, Math.Max(2, history.Count / 3));
        var compactor = new SlidingWindowCompactor(
            preservedHead: preservedHead,
            preservedTail: preservedTail,
            triggerRatio: 0.75,
            retainRatio: 1d / Math.Max(2, window));
        var plan = compactor.Plan(new CompactionInput(history, window, reserve, 0), force: true);
        // Leave whole tool batches in the retained suffix. Never leave an orphan tool result.
        if (plan != null)
        {
            var last = Math.Min(plan.LastIndex, history.Count - preservedTail - 1);
            while (last >= preservedHead && history[last + 1].Role == AgentRole.Tool) last--;
            plan = plan with { FirstIndex = preservedHead, LastIndex = last, PreservedHeadCount = preservedHead };
        }
        if (plan is null || plan.LastIndex <= plan.FirstIndex)
        {
            return new SessionCompactedEvent
            {
                Sequence = _nextSequence(),
                RequestId = requestId,
                SessionId = SessionId,
                Applied = false,
                Diagnostic = "当前上下文结构无需压缩（保留首尾后无可折叠区间）。",
            };
        }

        Func<string, CancellationToken, ValueTask<string>> summarizeWithFocus = string.IsNullOrWhiteSpace(instruction)
            ? _summarizer
            : (transcript, ct) => _summarizer($"【用户指定压缩重点：{instruction.Trim()}】\n\n{transcript}", ct);

        static string RenderMessages(IReadOnlyList<AgentMessage> msgs)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var m in msgs)
            {
                sb.Append('[').Append(m.Role).Append("] ");
                sb.AppendLine(m.Content ?? string.Empty);
            }
            return sb.ToString();
        }

        var task = new SummarizingCompactionTask(plan, history, summarizeWithFocus, RenderMessages, maxAttempts: 2);
        var checkpoint = task.Checkpoint;
        while (!checkpoint.IsTerminal)
            checkpoint = await task.AdvanceAsync(cancellationToken).ConfigureAwait(false);

        if (checkpoint.Phase != CompactionPhase.Completed)
        {
            return new SessionCompactedEvent
            {
                Sequence = _nextSequence(),
                RequestId = requestId,
                SessionId = SessionId,
                Applied = false,
                EstimatedTokensBefore = plan.EstimatedTokensBefore,
                EstimatedTokensAfter = plan.EstimatedTokensBefore,
                Error = string.IsNullOrWhiteSpace(checkpoint.FailureReason)
                    ? "上下文摘要生成失败，已保留原历史。"
                    : checkpoint.FailureReason,
            };
        }

        var compacted = CompactionApply.TryApply(history, checkpoint);
        var removedCount = compacted is not null
            ? Math.Max(0, history.Count - compacted.Count)
            : Math.Max(0, plan.LastIndex - plan.FirstIndex + 1);
        if (compacted == null || string.IsNullOrWhiteSpace(checkpoint.Summary))
            throw new InvalidOperationException("无可用摘要，已保留原历史。");
        var lastIndex = checkpoint.LastIndex + raw.Count - history.Count;
        var saved = new ManualCompaction(lastIndex, checkpoint.Summary, HistoryFingerprint(raw, lastIndex));
        if (_compactionPath != null) saved.Save(_compactionPath);
        _manualCompaction = saved;

        var afterTokens = plan.EstimatedTokensAfter > 0
            ? plan.EstimatedTokensAfter
            : Math.Max(1, plan.EstimatedTokensBefore / 2);

        return new SessionCompactedEvent
        {
            Sequence = _nextSequence(),
            RequestId = requestId,
            SessionId = SessionId,
            Applied = true,
            RemovedMessages = removedCount,
            EstimatedTokensBefore = plan.EstimatedTokensBefore,
            EstimatedTokensAfter = afterTokens,
            Summary = checkpoint.Summary,
            Diagnostic = $"已手动压缩会话上下文：合并 {removedCount} 条历史消息，估算占用 {plan.EstimatedTokensBefore:N0} → {afterTokens:N0} tokens。",
        };
    }

    /// <summary>
    /// 从已发生的回合重建 SDK 需要的历史。
    /// </summary>
    /// <remarks>
    /// 只保留纯文本对话：工具调用不进入历史，因为 SDK 要求
    /// <c>tool_calls</c> 与 <c>tool_call_id</c> 严格配对，
    /// 而这里的投影是给"新一轮对话"用的，不是完整的会话重放。
    /// 完整恢复走 <c>JsonlAgentStore</c>，那是另一条路径（Phase 2）。
    /// </remarks>
    public async Task<IReadOnlyList<AgentMessage>> BuildHistoryAsync(CancellationToken cancellationToken)
    {
        var history = await RawHistoryAsync(cancellationToken).ConfigureAwait(false);
        return ApplyManualCompaction(history);
    }

    private static string HistoryFingerprint(IReadOnlyList<AgentMessage> history, int last) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(history.Take(last + 1))));

    private IReadOnlyList<AgentMessage> ApplyManualCompaction(IReadOnlyList<AgentMessage> history)
    {
        var saved = _manualCompaction;
        if (saved == null || saved.LastIndex < 2 || saved.LastIndex >= history.Count ||
            string.IsNullOrWhiteSpace(saved.Summary) || saved.PrefixHash != HistoryFingerprint(history, saved.LastIndex))
            return history;
        var checkpoint = new CompactionCheckpoint(CompactionPhase.Completed, 1, 1,
            saved.LastIndex, 1, saved.LastIndex, saved.Summary, null);
        return CompactionApply.TryApply(history, checkpoint) ?? history;
    }

    private async Task<IReadOnlyList<AgentMessage>> RawHistoryAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<AgentMessage> raw = [];
        if (_store is not null)
        {
            try
            {
                var recovered = await SessionRecovery.ReplayAsync(_store, cancellationToken)
                    .ConfigureAwait(false);
                if (recovered.HistoryForResume.Count > 0)
                    raw = recovered.HistoryForResume;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[framework] 重放持久化会话历史失败，回退至内存投影：{ex.Message}");
            }
        }

        if (raw.Count == 0)
            raw = BuildHistory();

        return raw;
    }

    /// <summary>
    /// 把用户显式附加的文件或 @ 引用的路径解析为模型可读的上下文块。
    /// 文本文件按单文件 64 KB / 总计 192 KB 上限读取，目录或二进制文件附带元信息供模型按需调工具查看。
    /// </summary>
    private static async Task<string> BuildAttachmentContextAsync(
        string workspace,
        IReadOnlyList<string> paths,
        CancellationToken cancellationToken)
    {
        const int maxPerFileBytes = 64 * 1024;
        const int maxTotalChars = 192 * 1024;

        var sb = new System.Text.StringBuilder();
        sb.AppendLine("以下为用户在本轮消息中附加或 @ 引用的上下文文件：");
        var totalChars = 0;

        foreach (var raw in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(raw)) continue;

            var resolved = Path.IsPathRooted(raw)
                ? Path.GetFullPath(raw)
                : Path.GetFullPath(Path.Combine(workspace, raw));

            if (Directory.Exists(resolved))
            {
                var entries = new DirectoryInfo(resolved)
                    .EnumerateFileSystemInfos()
                    .OrderBy(e => e is DirectoryInfo ? 0 : 1)
                    .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                    .Take(50)
                    .Select(e => e is DirectoryInfo ? $"{e.Name}/" : e.Name);
                sb.AppendLine($"[目录] {raw}");
                sb.AppendLine(string.Join(", ", entries));
                sb.AppendLine();
                continue;
            }

            if (!File.Exists(resolved))
            {
                sb.AppendLine($"[未找到文件] {raw}");
                sb.AppendLine();
                continue;
            }

            try
            {
                var info = new FileInfo(resolved);
                var toRead = (int)Math.Min(info.Length, maxPerFileBytes);
                var buffer = new byte[toRead];
                await using (var fs = File.OpenRead(resolved))
                {
                    var read = 0;
                    while (read < toRead)
                    {
                        var n = await fs.ReadAsync(buffer.AsMemory(read, toRead - read), cancellationToken)
                            .ConfigureAwait(false);
                        if (n <= 0) break;
                        read += n;
                    }
                    if (read < toRead) Array.Resize(ref buffer, read);
                }

                var probeLen = Math.Min(buffer.Length, 4096);
                var isBinary = Array.IndexOf(buffer, (byte)0, 0, probeLen) >= 0;
                if (isBinary)
                {
                    sb.AppendLine($"[二进制/媒体附件] {raw}（{info.Length} 字节，路径：{resolved}）");
                    sb.AppendLine();
                    continue;
                }

                var text = System.Text.Encoding.UTF8.GetString(buffer);
                var remaining = maxTotalChars - totalChars;
                if (remaining <= 0)
                {
                    sb.AppendLine($"[已达本轮附件总预算，请用 read_file 读取] {raw}（{info.Length} 字节）");
                    sb.AppendLine();
                    continue;
                }

                var truncated = info.Length > maxPerFileBytes || text.Length > remaining;
                if (text.Length > remaining)
                    text = text[..remaining];
                totalChars += text.Length;

                sb.AppendLine($"<attached_file path=\"{raw}\">");
                sb.AppendLine(text);
                if (truncated)
                    sb.AppendLine($"[内容已截断，完整大小 {info.Length} 字节，可用 read_file 继续读取]");
                sb.AppendLine("</attached_file>");
                sb.AppendLine();
            }
            catch (Exception ex)
            {
                sb.AppendLine($"[无法读取附件 {raw}：{ex.Message}]");
                sb.AppendLine();
            }
        }

        return sb.ToString().TrimEnd();
    }

    private IReadOnlyList<AgentMessage> BuildHistory()
    {
        var messages = new List<AgentMessage>();
        lock (_sync)
        {
            foreach (var turn in _turns)
            {
                foreach (var item in turn.Items)
                {
                    switch (item)
                    {
                        case UserMessageItem user:
                            messages.Add(new AgentMessage(AgentRole.User, user.Text));
                            break;
                        case AssistantMessageItem assistant when !string.IsNullOrEmpty(assistant.Text):
                            messages.Add(new AgentMessage(AgentRole.Assistant, assistant.Text));
                            break;
                    }
                }
            }
        }

        // 最后一条是本轮刚加入的用户输入，SDK 会自己加，避免重复。
        if (messages.Count > 0 && messages[^1].Role is AgentRole.User)
        {
            messages.RemoveAt(messages.Count - 1);
        }

        return messages;
    }

    private long NextSequence()
    {
        var value = _nextSequence();
        Interlocked.Exchange(ref _lastSequence, value);
        return value;
    }

    private static string NextItemId() => $"item-{Guid.NewGuid():N}"[..13];
}

public sealed record MessageBoundary(long Sequence, int ItemCount);
