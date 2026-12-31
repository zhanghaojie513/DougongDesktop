using DougongDesktop.Ui.Core;

namespace DougongDesktop.Presentation;

public sealed record ConversationDecision(string Id, string TurnId, string InvocationId, DateTimeOffset ExpiresAt,
    ApprovalRequest? Approval, UserQuestionRequest? Question)
{
    public UserQuestionDraft Draft { get; } = new();
    public string? Error { get; internal set; }
}

public sealed partial class ConversationSession
{
    private readonly List<ConversationDecision> _decisions = [];
    private readonly HashSet<string> _received = new(StringComparer.Ordinal);
    public ConversationDecision? Decision => _decisions.FirstOrDefault();
    public int DecisionCount => _decisions.Count;
    public string? DecisionNotice { get; private set; }

    internal void AddDecision(ConversationDecision decision)
    {
        if ((_turn != null && _turn != decision.TurnId) ||
            StatusFor(decision.TurnId) is not (null or TurnStatus.Running) || !_received.Add(decision.Id)) return;
        DecisionNotice = null;
        _decisions.Add(decision);
    }

    internal void RemoveDecision(string id) => _decisions.RemoveAll(d => d.Id == id);

    internal void RetainTurn(string? turn)
    {
        _decisions.RemoveAll(d => d.TurnId != turn);
        if (turn == null || turn != _turn)
        {
            _received.Clear();
            foreach (var decision in _decisions) _received.Add(decision.Id);
            DecisionNotice = null;
        }
    }

    internal bool ExpireDecisions(DateTimeOffset now)
    {
        if (_decisions.RemoveAll(d => d.ExpiresAt <= now) == 0) return false;
        DecisionNotice = "请求已过期，无法继续答复。";
        return true;
    }
}

public sealed partial class ConversationWorkspace
{
    public TimeProvider DecisionClock { get; init; } = TimeProvider.System;
    public bool NeedsResponse(SessionSummary summary) => summary.HasPendingApproval ||
        _sessions.TryGetValue(summary.Id, out var session) && session.Decision is { } request &&
        request.ExpiresAt > DecisionClock.GetUtcNow();

    public bool CanStop => Connected && Current is { Running: true, Stopping: false, ActiveTurn: not null };
    public bool CanRespond => Connected && !Opening && Current is { Stopping: false, Decision: { } decision } &&
        decision.ExpiresAt > DecisionClock.GetUtcNow() && !_pending.Values.Any(c => ResponseId(c) == decision.Id);

    private static string? ResponseId(ClientCommand command) => command switch
    {
        RespondApprovalCommand a => a.Response.RequestId,
        RespondUserQuestionCommand q => q.Response.RequestId,
        _ => null
    };

    public void CheckDeadlines()
    {
        if (Current?.ExpireDecisions(DecisionClock.GetUtcNow()) == true) Notify();
    }

    public void Approve(string requestId, ApprovalDecision decision)
    {
        if (!CanRespond || Current?.Decision is not { Approval: { } approval } pending ||
            approval.RequestId != requestId) return;
        pending.Error = null;
        string? reason = decision switch
        {
            ApprovalDecision.Deny => "用户拒绝",
            ApprovalDecision.DenyAndStop => "用户拒绝并要求停止",
            _ => null
        };
        Send(new RespondApprovalCommand { RequestId = Id(), Response = new(requestId, decision, reason) });
        Notify();
    }

    public void Answer(UserQuestionResponse response)
    {
        if (!CanRespond || Current?.Decision is not { Question: { } question } pending ||
            question.RequestId != response.RequestId) return;
        pending.Error = null;
        Send(new RespondUserQuestionCommand { RequestId = Id(), Response = response });
        Notify();
    }
}
