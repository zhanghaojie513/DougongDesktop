namespace DougongDesktop.Presentation;

public sealed record ConversationRow(string TurnId, ConversationItem Item);

public sealed record ReadingPosition(string ItemId, float Top, int PrecedingRows);

public sealed partial class ConversationSession(string id)
{
    private readonly List<ConversationRow> _items = [];
    private readonly Dictionary<string, int> _itemIndices = new(StringComparer.Ordinal);
    private string? _turn;
    private readonly Dictionary<string, TurnStatus> _statuses = new();
    public TurnStatus? StatusFor(string turnId) => _statuses.TryGetValue(turnId, out var status) ? status : null;

    public string Id { get; } = id;
    public DougongDesktop.Ui.Core.TrajectorySessionStore Trajectory { get; } = new();
    public string? RevealItem { get; set; }
    public ReadingPosition? Reading { get; set; }
    public int IndexOf(string itemId) => _itemIndices.GetValueOrDefault(itemId, -1);
    public string Title { get; internal set; } = "会话";
    public string Workspace { get; private set; } = "";
    public string? AgentPreset { get; private set; }
    public string? Model { get; private set; }
    public bool Running { get; internal set; }
    internal string? ActiveTurn => _turn;
    public DateTimeOffset? TurnStartedAt { get; private set; }
    internal List<QueuedMessage> Queue { get; } = [];
    public IReadOnlyList<QueuedMessage> Queued => Queue;
    public bool Stopping { get; internal set; }
    public string? QueueError { get; internal set; }
    internal string? PriorityId { get; set; }
    internal QueuedMessage? Dispatching { get; set; }
    internal IReadOnlyList<string>? SubmittedAttachments { get; set; }
    internal string? SubmittedDraft { get; set; }
    public IReadOnlyList<string> DraftAttachments { get; internal set; } = [];
    public string? AttachmentNotice { get; internal set; }
    public string? CommandError { get; internal set; }
    public string Draft
    {
        get;
        set
        {
            if (field != value) CommandError = null;
            field = value;
        }
    } = "";
    public string? Diagnostic { get; internal set; }
    public IReadOnlyList<ConversationRow> Items => _items;
    public ConversationItem? LatestPlan { get; private set; }
    internal (string RequestId, string ItemId)? Approving { get; set; }
    public Dictionary<string, string> Reviews { get; } = new(StringComparer.Ordinal);
    public PlanItem? Plan { get; private set; }
    public bool DeliverablesDismissed { get; internal set; }
    public WorkspaceChangedEvent? Changes { get; internal set; }
    public WorkspaceFileDiff? Diff { get; internal set; }
    private readonly Dictionary<string, TurnUsageInfo> _turnUsage = [];
    public TurnUsageInfo? UsageFor(string turnId) => _turnUsage.GetValueOrDefault(turnId);

    internal void RestoreUsage(SessionOpenedEvent opened)
    {
        if (opened.TurnUsages != null) _turnUsage.Clear();
        Usage = opened.LatestUsage;
        if (Usage != null) ReportUsage(Usage);
        // Snapshot totals include all model calls, while the latest event can describe one step.
        foreach (var turn in opened.TurnUsages ?? []) _turnUsage[turn.TurnId] = turn;
    }

    internal void ReportUsage(UsageReportedEvent report)
    {
        Usage = report;
        if (report.TurnUsage is { } turn) _turnUsage[turn.TurnId] = turn;
        else if (report.TurnId is { Length: > 0 } id && (report.InputTokens > 0 ||
            report.OutputTokens > 0 || report.TotalTokens > 0))
            _turnUsage[id] = new(id, Model, report.InputTokens ?? 0, report.OutputTokens ?? 0,
                report.CacheReadTokens, report.CacheWriteTokens, report.TotalTokens);
    }

    public UsageReportedEvent? Usage { get; internal set; }
    public SessionGoalSnapshot? Goal { get; internal set; }
    public string? GoalError { get; internal set; }
    public Dictionary<string, MessageFeedback> Feedback { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, ReasoningTranslation> Translations { get; } = new(StringComparer.Ordinal);
    public string? VoiceNotice { get; internal set; }
    public SessionCompaction? Compaction { get; internal set; }
    public SessionTasks Tasks { get; } = new();
    public TaskContextViewModel Context { get; } = new();

    internal void ClearTranscript()
    {
        LatestPlan = null;
        Trajectory.Clear();
        _statuses.Clear();
        _items.Clear();
        _itemIndices.Clear();
    }

    internal void Load(SessionSnapshot snapshot)
    {
        var workspaceChanged = Workspace != snapshot.Workspace;
        if (workspaceChanged) Context.SetSession(Id, snapshot.Workspace);
        Title = snapshot.Title;
        Workspace = snapshot.Workspace;
        Model = snapshot.ModelName;
        AgentPreset = snapshot.AgentPresetName ?? snapshot.AgentPresetId;
        Running = snapshot.IsRunning;
        var members = workspaceChanged ? [] : Trajectory.Members.ToArray();
        ClearTranscript();
        Trajectory.LoadSnapshot(snapshot);
        Trajectory.RestoreMembers(members);
        Plan = null;
        foreach (var turn in snapshot.Turns)
        {
            _statuses[turn.Id] = turn.Status;
            foreach (var item in turn.Items)
                Put(turn.Id, item);
        }
        var active = Running ? snapshot.Turns.LastOrDefault(turn => turn.Status == TurnStatus.Running) : null;
        var activeTurn = active?.Id;
        TurnStartedAt = active?.StartedAt;
        if (Running && activeTurn is not null && (workspaceChanged || _turn != activeTurn))
            Context.SetRunning(true, activeTurn);
        if (!Running && _turn is { } finished)
            Context.SetRunning(false, finished);
        if (_turn != activeTurn || !Running)
        {
            Stopping = false;
            PriorityId = null;
        }
        RetainTurn(Running ? activeTurn : null);
        _turn = activeTurn;
    }

    internal void Start(string turnId, DateTimeOffset now)
    {
        if (_turn == turnId) return;
        if (Approving is { } approval)
        {
            Reviews[approval.ItemId] = "已批准";
            Approving = null;
        }
        Dispatching = null;
        SubmittedAttachments = null;
        SubmittedDraft = null;
        TurnStartedAt = now;
        Trajectory.OnTurnStarted(turnId, now);
        _statuses[turnId] = TurnStatus.Running;
        RetainTurn(turnId);
        _turn = turnId;
        Running = true;
        Diagnostic = null;
        Context.SetRunning(true, turnId);
    }

    internal void Put(string turnId, ConversationItem item)
    {
        if (_itemIndices.TryGetValue(item.Id, out var existing))
            _items[existing] = new(turnId, item);
        else
        {
            _itemIndices.Add(item.Id, _items.Count);
            _items.Add(new(turnId, item));
        }
        if (item is ReasoningItem reasoning && Translations.TryGetValue(item.Id, out var translation) &&
            translation.Source != reasoning.Text) Translations.Remove(item.Id);
        if (item is UserMessageItem && LatestPlan is { } previous && _itemIndices[item.Id] > _itemIndices[previous.Id])
            LatestPlan = null;
        if (item is PlanItem plan) Plan = plan;
        if (item is PlanItem || item is ToolCallItem toolPlan && toolPlan.ToolName.Equals("exit_plan_mode", StringComparison.OrdinalIgnoreCase))
        {
            if (LatestPlan?.Id == item.Id && ConversationWorkspace.ReviewText(LatestPlan) != ConversationWorkspace.ReviewText(item))
                Reviews.Remove(item.Id);
            if (LatestPlan == null || _itemIndices[item.Id] >= _itemIndices[LatestPlan.Id]) LatestPlan = item;
        }
        if (item is ToolCallItem tool && tool.Status != ToolCallStatus.AwaitingApproval)
        {
            _decisions.RemoveAll(d => d.InvocationId == tool.InvocationId && (d.Approval != null ||
                tool.Status is ToolCallStatus.Succeeded or ToolCallStatus.Failed or ToolCallStatus.Cancelled or ToolCallStatus.Rejected));
        }
    }

    internal void Update(ConversationItem item)
    {
        if (_itemIndices.TryGetValue(item.Id, out var index)) Put(_items[index].TurnId, item);
    }

    internal void Complete(TurnCompletedEvent completed, DateTimeOffset now)
    {
        Trajectory.OnTurnCompleted(completed.TurnId, completed.Status, now);
        _statuses[completed.TurnId] = completed.Status;
        // A terminal event can arrive without a final non-streaming ItemUpdated event.
        if (completed.Status != TurnStatus.Running)
        {
            for (int i = 0; i < _items.Count; ++i)
            {
                var row = _items[i];
                if (row.TurnId != completed.TurnId) continue;
                if (row.Item is AssistantMessageItem { IsStreaming: true } reply)
                    _items[i] = row with { Item = reply with { IsStreaming = false } };
                else if (row.Item is ReasoningItem { IsStreaming: true } reasoning)
                    _items[i] = row with { Item = reasoning with { IsStreaming = false } };
            }
        }
        if (_turn != completed.TurnId) return;
        _turn = null;
        TurnStartedAt = null;
        Running = false;
        Diagnostic = completed.Diagnostic ?? (completed.Status == TurnStatus.Cancelled ? "本轮已停止" : null);
        RetainTurn(null);
        Context.SetRunning(false, completed.TurnId);
    }
}
