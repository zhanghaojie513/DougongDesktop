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
    private int _cumulativeInputTokens;
    private int _cumulativeOutputTokens;
    private int _cumulativeCacheReadTokens;
    private EventProjection.Projection.ContextUsage? _lastContextUsage;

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
        Action<SessionRuntime>? onMetadataChanged = null)
    {
        SessionId = sessionId;
        Title = title;
        Workspace = workspace;
        ModelName = modelName;
        _runtime = runtime;
        _nextSequence = nextSequence;
        _goal = goal ?? new SessionGoal();
        _jobs = jobs ?? new JobRegistry(workspace);
        _store = store;
        _owner = owner;
        _onMetadataChanged = onMetadataChanged;

        if (initialTurns is { Count: > 0 })
            _turns.AddRange(initialTurns);

        if (initialUpdatedAt is { } ts)
            UpdatedAt = ts;
    }

    /// <summary>本会话持有的后台任务注册表（与 job_start/job_output/job_stop/job_list 共用同一实例）。</summary>
    public JobRegistry Jobs => _jobs;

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

    public bool IsRunning => _currentTurn is not null;

    /// <summary>最近一次分配的序号。快照用它做增量基准。</summary>
    public long Sequence => Interlocked.Read(ref _lastSequence);

    public IReadOnlyList<TurnSnapshot> Turns
    {
        get { lock (_sync) return [.. _turns]; }
    }

    public SessionSnapshot Snapshot()
    {
        lock (_sync)
        {
            return new SessionSnapshot(
                SessionId, Title, Workspace, Sequence, [.. _turns], IsRunning, ModelName);
        }
    }

    public SessionSummary Summary() => new(
        SessionId,
        Title,
        Workspace,
        UpdatedAt,
        Turns.Sum(t => t.Items.Count),
        HasPendingApproval);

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

            await foreach (var evt in _runtime.RunAsync(request, _currentTurn.Token)
                               .ConfigureAwait(false))
            {
                // 投影逻辑在 EventProjection（纯映射），这里只做状态维护。
                // 换 agent 框架时只改 EventProjection，这段不动。
                switch (EventProjection.Map(evt))
                {
                    case EventProjection.Projection.TextDelta delta:
                        await AppendTextDeltaAsync(turnId, delta.Text, emit).ConfigureAwait(false);
                        break;

                    case EventProjection.Projection.ReasoningDelta reasoning:
                        await AppendReasoningDeltaAsync(turnId, reasoning.Text, emit).ConfigureAwait(false);
                        break;

                    case EventProjection.Projection.Added added:
                        await AppendItemAsync(turnId, added.Item, emit).ConfigureAwait(false);
                        break;

                    case EventProjection.Projection.ToolCompleted completed:
                        await UpdateToolCallAsync(turnId, completed.Result, emit).ConfigureAwait(false);
                        lastGoalFingerprint = await EmitGoalIfChangedAsync(lastGoalFingerprint, emit).ConfigureAwait(false);
                        lastJobsFingerprint = await EmitJobsIfChangedAsync(lastJobsFingerprint, emit).ConfigureAwait(false);
                        break;

                    case EventProjection.Projection.Usage usage:
                        _cumulativeInputTokens += usage.InputTokens ?? 0;
                        _cumulativeOutputTokens += usage.OutputTokens ?? 0;
                        _cumulativeCacheReadTokens += usage.CacheReadTokens ?? 0;
                        await emit(new UsageReportedEvent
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
                            SystemPromptTokens = _lastContextUsage?.SystemPromptTokens,
                            ToolDefinitionTokens = _lastContextUsage?.ToolDefinitionTokens,
                            MessageTokens = _lastContextUsage?.MessageTokens,
                            EstimatedContextTokens = _lastContextUsage?.EstimatedTotalTokens,
                            VerifiedInputTokens = _lastContextUsage?.VerifiedInputTokens ?? usage.InputTokens,
                            ContextWindowTokens = _lastContextUsage?.ContextWindowTokens,
                            WindowRatio = _lastContextUsage?.WindowRatio,
                        }).ConfigureAwait(false);
                        break;

                    case EventProjection.Projection.ContextUsage ctxUsage:
                        _lastContextUsage = ctxUsage;
                        await emit(new UsageReportedEvent
                        {
                            Sequence = NextSequence(),
                            SessionId = SessionId,
                            TurnId = turnId,
                            CumulativeInputTokens = _cumulativeInputTokens,
                            CumulativeOutputTokens = _cumulativeOutputTokens,
                            CumulativeCacheReadTokens = _cumulativeCacheReadTokens,
                            SystemPromptTokens = ctxUsage.SystemPromptTokens,
                            ToolDefinitionTokens = ctxUsage.ToolDefinitionTokens,
                            MessageTokens = ctxUsage.MessageTokens,
                            EstimatedContextTokens = ctxUsage.EstimatedTotalTokens,
                            VerifiedInputTokens = ctxUsage.VerifiedInputTokens,
                            ContextWindowTokens = ctxUsage.ContextWindowTokens,
                            WindowRatio = ctxUsage.WindowRatio,
                        }).ConfigureAwait(false);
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

            CompleteTurn(turnId, status);

            await emit(new TurnCompletedEvent
            {
                Sequence = NextSequence(),
                SessionId = SessionId,
                TurnId = turnId,
                Status = status,
                Diagnostic = diagnostic,
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            CompleteTurn(turnId, TurnStatus.Cancelled);
            await emit(new TurnCompletedEvent
            {
                Sequence = NextSequence(),
                SessionId = SessionId,
                TurnId = turnId,
                Status = TurnStatus.Cancelled,
                Diagnostic = "已取消。",
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            CompleteTurn(turnId, TurnStatus.Failed);
            await emit(new TurnCompletedEvent
            {
                Sequence = NextSequence(),
                SessionId = SessionId,
                TurnId = turnId,
                Status = TurnStatus.Failed,
                Diagnostic = $"{ex.GetType().Name}: {ex.Message}",
            }).ConfigureAwait(false);
        }
        finally
        {
            _currentTurn?.Dispose();
            _currentTurn = null;
            UpdatedAt = DateTimeOffset.Now;
            _onMetadataChanged?.Invoke(this);
        }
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

    private async Task AppendTextDeltaAsync(
        string turnId, string text, Func<ServerEvent, Task> emit)
    {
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

    private void CompleteTurn(string turnId, TurnStatus status)
    {
        lock (_sync)
        {
            var index = _turns.FindIndex(t => t.Id == turnId);
            if (index >= 0)
            {
                _turns[index] = _turns[index] with { Status = status };
            }

            // 流式结束：把 IsStreaming 关掉，UI 据此移除光标。
            var items = _turns[index >= 0 ? index : _turns.Count - 1].Items.ToList();
            for (var i = 0; i < items.Count; i++)
            {
                items[i] = items[i] switch
                {
                    AssistantMessageItem a => a with { IsStreaming = false },
                    ReasoningItem r => r with { IsStreaming = false },
                    _ => items[i],
                };
            }

            if (index >= 0) _turns[index] = _turns[index] with { Items = items };
            UpdatedAt = DateTimeOffset.Now;
        }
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
    private async Task<IReadOnlyList<AgentMessage>> BuildHistoryAsync(CancellationToken cancellationToken)
    {
        if (_store is not null)
        {
            try
            {
                var recovered = await SessionRecovery.ReplayAsync(_store, cancellationToken)
                    .ConfigureAwait(false);
                if (recovered.HistoryForResume.Count > 0)
                    return recovered.HistoryForResume;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[framework] 重放持久化会话历史失败，回退至内存投影：{ex.Message}");
            }
        }

        return BuildHistory();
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
