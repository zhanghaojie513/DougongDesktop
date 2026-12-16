namespace DougongDesktop.Presentation;

public sealed record ConversationRow(string TurnId, ConversationItem Item);

public sealed class ConversationSession(string id)
{
    private readonly List<ConversationRow> _items = [];
    private readonly Dictionary<string, int> _itemIndices = new(StringComparer.Ordinal);
    private readonly List<ApprovalRequest> _approvals = [];
    private string? _turn;

    public string Id { get; } = id;
    public string Title { get; private set; } = "会话";
    public string Workspace { get; private set; } = "";
    public string? Model { get; private set; }
    public bool Running { get; internal set; }
    public string Draft { get; set; } = "";
    public string? Diagnostic { get; internal set; }
    public IReadOnlyList<ConversationRow> Items => _items;
    public IReadOnlyList<ApprovalRequest> Approvals => _approvals;
    public UserQuestionRequest? Question { get; internal set; }
    public PlanItem? Plan { get; private set; }
    public WorkspaceChangedEvent? Changes { get; internal set; }
    public WorkspaceFileDiff? Diff { get; internal set; }
    public UsageReportedEvent? Usage { get; internal set; }
    public SessionGoalSnapshot? Goal { get; internal set; }
    public TaskContextViewModel Context { get; } = new();

    internal void Load(SessionSnapshot snapshot)
    {
        var workspaceChanged = Workspace != snapshot.Workspace;
        if (workspaceChanged) Context.SetSession(Id, snapshot.Workspace);
        Title = snapshot.Title;
        Workspace = snapshot.Workspace;
        Model = snapshot.ModelName;
        Running = snapshot.IsRunning;
        _items.Clear();
        _itemIndices.Clear();
        Plan = null;
        foreach (var turn in snapshot.Turns)
            foreach (var item in turn.Items)
                Put(turn.Id, item);
        var activeTurn = snapshot.Turns.LastOrDefault(turn => turn.Status == TurnStatus.Running)?.Id;
        if (Running && activeTurn is not null && (workspaceChanged || _turn != activeTurn))
            Context.SetRunning(true, activeTurn);
        if (!Running && _turn is { } finished)
            Context.SetRunning(false, finished);
        _turn = activeTurn;
    }

    internal void Start(string turnId)
    {
        if (_turn == turnId) return;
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
        if (item is PlanItem plan) Plan = plan;
        if (item is ToolCallItem tool && tool.Status != ToolCallStatus.AwaitingApproval)
        {
            _approvals.RemoveAll(approval => approval.InvocationId == tool.InvocationId);
            if (Question?.InvocationId == tool.InvocationId && tool.Status is
                ToolCallStatus.Succeeded or ToolCallStatus.Failed or ToolCallStatus.Cancelled or ToolCallStatus.Rejected)
                Question = null;
        }
    }

    internal void Update(ConversationItem item)
    {
        if (_itemIndices.TryGetValue(item.Id, out var index)) Put(_items[index].TurnId, item);
    }

    internal void Complete(TurnCompletedEvent completed)
    {
        if (_turn != completed.TurnId) return;
        _turn = null;
        Running = false;
        Diagnostic = completed.Diagnostic ?? (completed.Status == TurnStatus.Cancelled ? "本轮已停止" : null);
        _approvals.RemoveAll(approval => approval.TurnId == completed.TurnId);
        if (Question?.TurnId == completed.TurnId) Question = null;
        Context.SetRunning(false, completed.TurnId);
    }

    internal void RemoveApproval(string requestId) => _approvals.RemoveAll(item => item.RequestId == requestId);

    internal void AddApproval(ApprovalRequest approval)
    {
        if (!_approvals.Any(item => item.RequestId == approval.RequestId)) _approvals.Add(approval);
    }
}
